<#
.SYNOPSIS
    Installs (or reinstalls) the SystemMonitor test MSIX for the current user.

.DESCRIPTION
    The package path is derived from this script's own location, so the
    script works from any checkout location and on any machine.

    The package's identity and the widget's COM registration are unchanged:
    the script installs exactly the package that
    build/Create-TestMsix.ps1 produced.

.EXAMPLE
    ./build/install-msix.ps1
#>
[CmdletBinding()]
param(
    [string] $OutputFolder = "msix-output",
    [string] $PackageName = "com.test.systemmonitor",
    [switch] $AllowDowngrade
)

$ErrorActionPreference = 'Stop'

function Fail([string]$msg) { Write-Error $msg; exit 1 }

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $scriptDir "MsixInstallHelpers.ps1")
$outputDir = Join-Path $scriptDir $OutputFolder
$msixPath = Join-Path $outputDir "SystemMonitor.msix"

if (-not (Test-Path $msixPath)) {
    Fail "Package not found: $msixPath`nRun build/Create-TestMsix.ps1 first."
}

# --- Version + provenance guard (before touching the installed package) ----
# Read the candidate version from the MSIX manifest and the installed
# version from the package registration. Refuse a downgrade unless
# -AllowDowngrade is passed. Print both versions and the build stamp.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$msixVersion = $null
try {
    $zip = [IO.Compression.ZipFile]::OpenRead($msixPath)
    try {
        $entry = $zip.Entries | Where-Object { $_.FullName -eq "AppxManifest.xml" } | Select-Object -First 1
        if ($entry) {
            $reader = New-Object IO.StreamReader($entry.Open())
            try { $manifestText = $reader.ReadToEnd() } finally { $reader.Close() }
            $manifestXml = New-Object Xml.XmlDocument
            $manifestXml.LoadXml($manifestText)
            $ns = New-Object Xml.XmlNamespaceManager($manifestXml.NameTable)
            $ns.AddNamespace("f", "http://schemas.microsoft.com/appx/manifest/foundation/windows10")
            $identity = $manifestXml.SelectSingleNode("/f:Package/f:Identity", $ns)
            if ($identity) { $msixVersion = $identity.GetAttribute("Version") }
        }
    }
    finally { $zip.Dispose() }
}
catch {
    Fail "Cannot read version from $msixPath`: $($_.Exception.Message)"
}
if ([string]::IsNullOrWhiteSpace($msixVersion)) {
    Fail "Cannot determine version from $msixPath manifest."
}

# --- Signing-certificate trust guard (before touching the installed package) ---
try {
    $signingCertificate = Get-MsixSignerCertificate -PackagePath $msixPath
}
catch {
    Fail "Cannot verify package signer in $msixPath`: $($_.Exception.Message)"
}

$installedBefore = Get-AppxPackage -Name $PackageName -ErrorAction SilentlyContinue
$installedVersionText = if ($installedBefore) { $installedBefore.Version.ToString() } else { "(not installed)" }
Write-Host "Installed version: $installedVersionText"
Write-Host "Candidate version: $msixVersion"

$stampPath = Join-Path $outputDir "build-info.json"
if (Test-Path $stampPath) {
    Write-Host "Build stamp:"
    Get-Content -LiteralPath $stampPath | ForEach-Object { Write-Host "  $_" }
}
else {
    Write-Host "Build stamp: (no build-info.json next to the MSIX)"
}

if ($installedBefore -and -not $AllowDowngrade) {
    $candidate = [Version]$msixVersion
    $installed = [Version]$installedBefore.Version.ToString()
    if ($candidate -lt $installed) {
        Fail "Refusing downgrade from $installed to $candidate. Pass -AllowDowngrade to override."
    }
}

try {
    # The helper repeats the trust assertion immediately before removal so
    # the behavior is testable and the safety ordering stays encapsulated.
    # It is intentionally the first mutating AppX operation.
    Write-Host "Installing $msixPath ..."
    Invoke-MsixPackageReplacement -PackagePath $msixPath -PackageName $PackageName `
        -SigningCertificate $signingCertificate -InstallCertPath (Join-Path $scriptDir "install-cert.ps1") `
        -OutputFolder $OutputFolder
}
catch {
    Fail $_.Exception.Message
}

$installed = Get-AppxPackage -Name $PackageName -ErrorAction SilentlyContinue
if (-not $installed) { Fail "The package was not registered after installation." }

Write-Host "Installation complete: $($installed.PackageFullName)"
Write-Host "The widget can now be added from the Windows Widgets board."
