<#
.SYNOPSIS
    Shared, side-effect-free helper functions for SystemMonitor packaging validation.
    No main-body actions, no packaging, no password collection, no manifest edits.
    Import with: . "$PSScriptRoot\Shared-PackagingHelpers.ps1"
#>

Add-Type -AssemblyName System.IO.Compression -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue

# ============================================================
# MANIFEST COMPARISON (namespace-aware, DOM-based, Identity/@Version-only)
# ============================================================
function Compare-ManifestXml {
    <#
    .SYNOPSIS
        Compare two XML documents, ignoring ONLY Package/Identity/@Version.
    .PARAMETER Xml1
        First XmlDocument or XML string.
    .PARAMETER Xml2
        Second XmlDocument or XML string.
    .PARAMETER NormalizeVersion
        If true (default), replace Version attribute with placeholder before compare.
    .RETURNS
        $true if documents are equivalent except for Identity/@Version.
    #>
    param(
        [Parameter(Mandatory=$true)][Object]$Xml1,
        [Parameter(Mandatory=$true)][Object]$Xml2,
        [bool]$NormalizeVersion = $true
    )

    $doc1 = if ($Xml1 -is [System.Xml.XmlDocument]) { $Xml1 } else { $d = New-Object System.Xml.XmlDocument; $d.PreserveWhitespace = $true; $d.LoadXml($Xml1); $d }
    $doc2 = if ($Xml2 -is [System.Xml.XmlDocument]) { $Xml2 } else { $d = New-Object System.Xml.XmlDocument; $d.PreserveWhitespace = $true; $d.LoadXml($Xml2); $d }

    $ns = New-Object System.Xml.XmlNamespaceManager($doc1.NameTable)
    $ns.AddNamespace("f", "http://schemas.microsoft.com/appx/manifest/foundation/windows10")

    $id1 = $doc1.SelectSingleNode("/f:Package/f:Identity", $ns)
    $id2 = $doc2.SelectSingleNode("/f:Package/f:Identity", $ns)

    if (-not $id1 -or -not $id2) { return $false }

    # Compare non-Version attributes on Identity
    foreach ($attr in @("Name", "Publisher", "ProcessorArchitecture")) {
        if ($id1.GetAttribute($attr) -ne $id2.GetAttribute($attr)) { return $false }
    }

    if ($NormalizeVersion) {
        $clone1 = $doc1.Clone()
        $clone2 = $doc2.Clone()
        $ns1 = New-Object System.Xml.XmlNamespaceManager($clone1.NameTable)
        $ns1.AddNamespace("f", "http://schemas.microsoft.com/appx/manifest/foundation/windows10")
        $ns2 = New-Object System.Xml.XmlNamespaceManager($clone2.NameTable)
        $ns2.AddNamespace("f", "http://schemas.microsoft.com/appx/manifest/foundation/windows10")
        $clone1.SelectSingleNode("/f:Package/f:Identity", $ns1).SetAttribute("Version", "__NORMALIZED__")
        $clone2.SelectSingleNode("/f:Package/f:Identity", $ns2).SetAttribute("Version", "__NORMALIZED__")
        return $clone1.OuterXml -eq $clone2.OuterXml
    }
    else {
        return $doc1.OuterXml -eq $doc2.OuterXml
    }
}

function New-ValidManifest {
    param([string]$Version = "1.0.0.0")
    $xml = New-Object System.Xml.XmlDocument
    $xml.PreserveWhitespace = $true
    $xml.LoadXml(@"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10">
  <Identity Name="com.test.systemmonitor" Publisher="CN=Developer" Version="$Version" ProcessorArchitecture="x64" />
  <Properties>
    <DisplayName>System Monitor</DisplayName>
  </Properties>
  <Applications>
    <Application Id="App" Executable="SystemMonitor.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="System Monitor" Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png" Description="System Monitor" BackgroundColor="transparent">
        <uap:DefaultTile Wide310x150Logo="Assets\Wide310x150Logo.png" />
      </uap:VisualElements>
      <Extensions>
        <uap:Extension Category="windows.appExtension">
          <uap:AppExtension Name="com.microsoft.windows.widgets" Id="Widget" PublicFolder="Widgets" DisplayName="System Monitor Widget">
            <uap:AppExtension.Properties>
              <Widget xmlns="http://schemas.microsoft.com/appx/manifest/widget/windows10" />
            </uap:AppExtension.Properties>
          </uap:AppExtension>
        </uap:Extension>
      </Extensions>
    </Application>
  </Applications>
</Package>
"@)
    return $xml
}

# ============================================================
# ACL POLICY EVALUATION (injective acquisition/identity resolution)
# ============================================================
function Evaluate-PfxDirPolicy {
    <#
    .SYNOPSIS
        Evaluate PFX directory ACL policy. Accepts pre-resolved ACL and owner SID
        to enable testing without real filesystem/identity resolution.
    .PARAMETER Acl
        FileSystemAccessRule collection or compatible mock with AreAccessRulesProtected, Owner, Access properties.
    .PARAMETER ExpectedUserSid
        Expected owner SID (string).
    .PARAMETER OwnerSid
        Resolved owner SID (string). REQUIRED. Must be provided by caller.
        ACL.Owner may contain an account name; this is the authoritative SID for comparison.
    .PARAMETER SystemSid
        SYSTEM SID (default S-1-5-18).
    .PARAMETER IdentityResolutionFailure
        If $true, simulate NTAccount.Translate failure before policy evaluation.
    .RETURNS
        "OK" or error message string.
    #>
    param(
        [Parameter(Mandatory=$true)][Object]$Acl,
        [Parameter(Mandatory=$true)][string]$ExpectedUserSid,
        [Parameter(Mandatory=$true)][string]$OwnerSid,
        [string]$SystemSid = "S-1-5-18",
        [bool]$IdentityResolutionFailure = $false
    )

    if ($IdentityResolutionFailure) {
        return "Identity resolution failed: NTAccount.Translate threw exception"
    }

    if (-not $Acl.AreAccessRulesProtected) { return "Inheritance enabled" }
    if ([string]::IsNullOrWhiteSpace($OwnerSid)) { return "OwnerSid not provided or empty" }
    if ($OwnerSid -ne $ExpectedUserSid) { return "Wrong owner: $OwnerSid" }

    $explicit = $Acl.Access | Where-Object { -not $_.IsInherited }
    if ($explicit.Count -ne 2) { return "Expected 2 explicit ACEs, got $($explicit.Count)" }

    $hasSystem = $false
    $hasUser = $false
    foreach ($ace in $explicit) {
        # Normalize IdentityReference to SID
        $aceSid = $null
        if ($ace.IdentityReference -is [System.Security.Principal.SecurityIdentifier]) {
            $aceSid = $ace.IdentityReference.Value
        }
        elseif ($ace.IdentityReference -is [System.Security.Principal.NTAccount]) {
            try {
                $aceSid = $ace.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value
            }
            catch {
                return "Identity resolution failed for ACE: $($ace.IdentityReference.Value) - $($_.Exception.Message)"
            }
        }
        elseif ($null -eq $ace.IdentityReference) {
            return "Identity resolution failed for ACE: <null IdentityReference>"
        }
        else {
            return "Identity resolution failed for ACE: unsupported type $($ace.IdentityReference.GetType().FullName)"
        }

        if ($aceSid -eq $SystemSid -and $ace.FileSystemRights -eq "FullControl" -and $ace.AccessControlType -eq "Allow") {
            $hasSystem = $true
        }
        elseif ($aceSid -eq $ExpectedUserSid -and $ace.FileSystemRights -eq "FullControl" -and $ace.AccessControlType -eq "Allow") {
            $hasUser = $true
        }
        else {
            return "Unexpected ACE: $aceSid - $($ace.FileSystemRights) - $($ace.AccessControlType)"
        }
    }
    if (-not $hasSystem) { return "Missing SYSTEM FullControl Allow" }
    if (-not $hasUser) { return "Missing user FullControl Allow" }
    return "OK"
}

function New-MockAcl {
    param(
        [string]$OwnerSid,
        [Object[]]$Aces  # @{ Sid, Rights, Type, Inherited }
    )
    [PSCustomObject]@{
        AreAccessRulesProtected = $true
        Owner = $OwnerSid
        Access = $Aces | ForEach-Object {
            [PSCustomObject]@{
                # Use a real SecurityIdentifier so the mock is compatible
                # with Evaluate-PfxDirPolicy's identity normalization,
                # which accepts SecurityIdentifier or NTAccount only.
                IdentityReference = [System.Security.Principal.SecurityIdentifier]::new($_.Sid)
                FileSystemRights = $_.Rights
                AccessControlType = $_.Type
                IsInherited = $_.Inherited
            }
        }
    }
}

# ============================================================
# PFX EXPORT PATH VALIDATION
# ============================================================
function Resolve-PfxExportPath {
    <#
    .SYNOPSIS
        Validate and resolve the PFX export destination. Pure: no filesystem
        mutation, no directory creation, no ACL changes. Returns the resolved
        absolute path, or throws with the same message the packaging script
        would report. Callers must run this BEFORE any destructive cleanup.
    .PARAMETER PfxExportPath
        The requested destination, or null/empty to use the default.
    .PARAMETER ScriptDir
        The build directory (parent of publish-temp / package-root).
    .PARAMETER OutputFolder
        The candidate output folder name (relative to ScriptDir).
    .RETURNS
        The resolved absolute PFX path.
    #>
    param(
        [string]$PfxExportPath,
        [Parameter(Mandatory=$true)][string]$ScriptDir,
        [Parameter(Mandatory=$true)][string]$OutputFolder
    )

    $msixOutDir = Join-Path $ScriptDir $OutputFolder

    if ([string]::IsNullOrWhiteSpace($PfxExportPath)) {
        # Default behavior: PFX goes inside the candidate output directory.
        return (Join-Path $msixOutDir "testcert.pfx")
    }

    $resolvedPfxPath = [System.IO.Path]::GetFullPath($PfxExportPath)

    # Parent directory must exist.
    $pfxParent = Split-Path -Parent $resolvedPfxPath
    if (-not (Test-Path $pfxParent -PathType Container)) {
        throw "PfxExportPath parent directory does not exist: $pfxParent. The script does not create directories or alter ACLs."
    }

    # File must not already exist.
    if (Test-Path $resolvedPfxPath -PathType Leaf) {
        throw "PfxExportPath file already exists: $resolvedPfxPath. The script refuses to overwrite."
    }

    # Must not be under publish-temp, package-root, or candidate OutputFolder.
    $publishDir = Join-Path $ScriptDir "publish-temp"
    $packageRoot = Join-Path $ScriptDir "package-root"

    $forbiddenRoots = @(
        [System.IO.Path]::GetFullPath($publishDir).TrimEnd('\'),
        [System.IO.Path]::GetFullPath($packageRoot).TrimEnd('\'),
        [System.IO.Path]::GetFullPath($msixOutDir).TrimEnd('\')
    )

    foreach ($root in $forbiddenRoots) {
        if ($resolvedPfxPath.StartsWith($root + '\', [System.StringComparison]::OrdinalIgnoreCase) -or $resolvedPfxPath -eq $root) {
            throw "PfxExportPath '$resolvedPfxPath' is inside a directory that is deleted/recreated each run ($root). Choose a path outside publish-temp, package-root, and the OutputFolder."
        }
    }

    return $resolvedPfxPath
}

# ============================================================
# ANCESTOR REPARSE-POINT REJECTION# ============================================================
function Check-AncestorRedirection {
    <#
    .SYNOPSIS
        Walk from start path to root, throw if any ancestor is a reparse point.
    .PARAMETER StartPath
        Directory path to start from.
    .PARAMETER InjectReparsePointAt
        Optional path string to simulate a reparse point for testing.
        If provided, that path will be treated as a reparse point regardless of actual filesystem.
    .RETURNS
        $true if no reparse points found.
    .EXCEPTION
        Throws if reparse point detected.
    #>
    param(
        [Parameter(Mandatory=$true)][string]$StartPath,
        [string]$InjectReparsePointAt
    )

    $current = $StartPath
    while ($current -and $current.Length -gt 3) {
        # Check injected reparse point first (for testing)
        if ($InjectReparsePointAt -and $current -eq $InjectReparsePointAt) {
            throw "Injected reparse point at '$current': Junction -> $InjectReparsePointAt"
        }

        # Fail closed: if an ancestor cannot be inspected, the policy
        # cannot be established, so the path is rejected rather than
        # silently accepted.
        try {
            $item = Get-Item $current -Force -ErrorAction Stop
        }
        catch {
            throw "Ancestor inspection failed at '$current': $($_.Exception.Message)"
        }
        if ($item -and $item.LinkType) {
            throw "Reparse point at '$current': $($item.LinkType) -> $($item.Target)"
        }
        $parent = Split-Path -Parent $current
        if ($parent -eq $current) { break }
        $current = $parent
    }
    return $true
}

# ============================================================
# REQUIRED ZIP ENTRY HANDLING
# ============================================================
function Test-MsixRequiredEntries {
    <#
    .SYNOPSIS
        Verify MSIX contains required entries: AppxManifest.xml and SystemMonitor.dll
    .PARAMETER MsixPath
        Path to MSIX file.
    .RETURNS
        $true if both entries exist.
    .EXCEPTION
        Throws if entry missing.
    #>
    param([Parameter(Mandatory=$true)][string]$MsixPath)

    $zip = [System.IO.Compression.ZipFile]::OpenRead($MsixPath)
    try {
        $manifestEntry = $zip.GetEntry("AppxManifest.xml")
        if (-not $manifestEntry) { throw "AppxManifest.xml not found in MSIX" }
        $dllEntry = $zip.GetEntry("SystemMonitor.dll")
        if (-not $dllEntry) { throw "SystemMonitor.dll not found in MSIX" }
        return $true
    }
    finally {
        $zip.Dispose()
    }
}

# ============================================================
# INVOCATION RESULT HANDLING (shared by wrapper and fixtures)
# ============================================================
function Invoke-AndCheckExitCode {
    <#
    .SYNOPSIS
        Invoke a script/command and check $LASTEXITCODE.
        Mirrors Package-Alpha.ps1 control flow: try/catch around & $scriptPath, then check $LASTEXITCODE.
    .PARAMETER ScriptBlock
        ScriptBlock to invoke (e.g., { & $scriptPath }).
    .RETURNS
        Hashtable: @{ Success, ExitCode, Error }
    #>
    param([Parameter(Mandatory=$true)][ScriptBlock]$ScriptBlock)

    $exitCode = 0
    try {
        # Reset the exit code so a stale value from a previous native
        # command cannot be mistaken for this script's result.
        $global:LASTEXITCODE = 0
        # Discard the invoked script's success-stream output so it cannot
        # mix with the structured result hashtable returned to the caller.
        # Write-Host / information-stream output is preserved.
        & $ScriptBlock | Out-Null
        $exitCode = $LASTEXITCODE
        if ($exitCode -ne 0) { throw "Exit code $exitCode" }
        return @{ Success=$true; ExitCode=$exitCode; Error=$null }
    }
    catch {
        return @{ Success=$false; ExitCode=$exitCode; Error=$_.Exception.Message }
    }
}

# ============================================================
# FAILURE STATE REPORTING
# ============================================================
function Format-FailureStateReport {
    <#
    .SYNOPSIS
        Format a failure state report matching Package-Alpha.ps1 Report-FailureState.
    .PARAMETER ErrorRecord
        The caught error record (ErrorRecord or Exception).
    .PARAMETER PackagingSuccess
        Boolean.
    .PARAMETER VerificationSuccess
        Boolean.
    .PARAMETER ManifestPath
        Path to manifest for version reading.
    .PARAMETER MsixPath
        Path to candidate MSIX.
    .PARAMETER PfxPath
        Path to PFX.
    .PARAMETER PreservedMsixPath
        Path to preserved MSIX.
    .PARAMETER PreservedHash
        Expected preserved hash.
    .PARAMETER TempExtractDir
        Temp extraction directory path.
    .RETURNS
        Formatted report string.
    #>
    param(
        $ErrorRecord,
        [bool]$PackagingSuccess,
        [bool]$VerificationSuccess,
        [string]$ManifestPath,
        [string]$MsixPath,
        [string]$PfxPath,
        [string]$PreservedMsixPath,
        [string]$PreservedHash,
        [string]$TempExtractDir
    )

    # Handle both ErrorRecord (has .Exception) and Exception (is the exception)
    if ($ErrorRecord -is [System.Management.Automation.ErrorRecord]) {
        $errMsg = $ErrorRecord.Exception.Message
    }
    elseif ($ErrorRecord -is [System.Exception]) {
        $errMsg = $ErrorRecord.Message
    }
    else {
        $errMsg = "Unknown error"
    }

    $manifestVersion = try { ([xml](Get-Content $ManifestPath -Raw -ErrorAction SilentlyContinue)).Package.Identity.Version } catch { 'unreadable' }
    $msixExists = Test-Path $MsixPath -PathType Leaf -ErrorAction SilentlyContinue
    $pfxExists = Test-Path $PfxPath -PathType Leaf -ErrorAction SilentlyContinue
    $preservedHashNow = try { (Get-FileHash $PreservedMsixPath -Algorithm SHA256 -ErrorAction SilentlyContinue).Hash.ToUpper() } catch { 'unreadable' }
    $tempStatus = if ($TempExtractDir -and (Test-Path $TempExtractDir -ErrorAction SilentlyContinue)) { 'exists' } else { 'cleaned or not created' }

    @"
=== FAILURE STATE REPORT ===
Error: $errMsg
Manifest version: $manifestVersion
Candidate MSIX exists: $msixExists
PFX exists: $pfxExists
Preserved artifact hash: $preservedHashNow
Packaging step success: $PackagingSuccess
Verification step success: $VerificationSuccess
Temp extract dir: $TempExtractDir $tempStatus
"@
}

function Get-FileHashSafe {
    param([string]$Path)
    if (Test-Path $Path -PathType Leaf) {
        return (Get-FileHash $Path -Algorithm SHA256).Hash.ToUpper()
    }
    return $null
}

# Export-ModuleMember removed - this file is dot-sourced, not imported as a module.
# Functions are available in caller's scope after: . "$PSScriptRoot\Shared-PackagingHelpers.ps1"