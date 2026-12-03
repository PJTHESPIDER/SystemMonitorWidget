<#
.SYNOPSIS
    Packaging-only procedure for SystemMonitor alpha candidate 0.1.0.0.
    Run in an interactive PowerShell session. No automation, no retry.
#>

# ============================================================
# CONSTANTS & INITIALIZATION (all paths resolved up front)
# ============================================================
$repoRoot           = "E:\Code\SystemMonitor"
$scriptDir          = Join-Path $repoRoot "build"
$manifestPath       = Join-Path $repoRoot "SystemMonitor\SystemMonitor\Package.appxmanifest"
$preservedMsix      = Join-Path $repoRoot "artifacts\preserved\SystemMonitor.v1.0.0.6.msix"
$preservedHash      = "405339470CA2B9F82AA1DDF7151814B39033E4DA7D68507579643E061411D992"
$outputDir          = Join-Path $scriptDir "msix-output-v0.1.0.0"
$msixPath           = Join-Path $outputDir "SystemMonitor.msix"
$pfxDir             = "C:\Users\payto\AppData\Local\SystemMonitor\certs\pfx-export"
$pfxPath            = Join-Path $pfxDir "SystemMonitor.pfx"
$certThumbprint     = "C78FF8061C1C124809996A6CFF2996B7DEF7E24F"
$expectedSignerSid  = "S-1-5-21-2972486053-1170172478-1838771517-1001"  # PJ-BLADE\payto
$systemSid          = "S-1-5-18"
$expectedIdentity   = @{
    Name                  = "com.test.systemmonitor"
    Publisher             = "CN=Developer"
    Version               = "0.1.0.0"
    ProcessorArchitecture = "x64"
}

$certPassword = $null
$originalManifestXml = $null
$tempExtractDir = $null
$zip = $null
$reader = $null
$packagingSuccess = $false
$verificationSuccess = $false
$originalError = $null

# ============================================================
# IMPORT SHARED HELPERS (side-effect-free definitions only)
# ============================================================
. "$PSScriptRoot\Shared-PackagingHelpers.ps1"

# ============================================================
# WRAPPER-SPECIFIC HELPERS (thin adapters over shared functions)
# ============================================================
function Assert-Condition($condition, $message) {
    if (-not $condition) {
        throw "ASSERTION FAILED: $message"
    }
}

function Report-FailureState($errorRecord) {
    $report = Format-FailureStateReport `
        -ErrorRecord $errorRecord `
        -PackagingSuccess $packagingSuccess `
        -VerificationSuccess $verificationSuccess `
        -ManifestPath $manifestPath `
        -MsixPath $msixPath `
        -PfxPath $pfxPath `
        -PreservedMsixPath $preservedMsix `
        -PreservedHash $preservedHash `
        -TempExtractDir $tempExtractDir
    Write-Host $report
}

function Dispose-Resources {
    # Dispose ZIP reader
    if ($reader) { try { $reader.Close() } catch { } $reader = $null }
    # Dispose ZIP archive
    if ($zip) { try { $zip.Dispose() } catch { } $zip = $null }
    # Cleanup temp extraction directory - separate from verification success
    if ($tempExtractDir -and (Test-Path $tempExtractDir -ErrorAction SilentlyContinue)) {
        try {
            Remove-Item -Recurse -Force $tempExtractDir -ErrorAction Stop
            Write-Host "Temp extraction directory cleaned: $tempExtractDir"
        }
        catch {
            Write-Warning "Failed to clean temp extraction directory '$tempExtractDir': $($_.Exception.Message)"
        }
    }
    # Dispose caller-owned SecureString
    if ($certPassword) { try { $certPassword.Dispose() } catch { } $certPassword = $null }
}

function Check-PfxDirectoryPolicy {
    # Acquire real ACL and resolve owner SID (production path)
    $acl = Get-Acl $pfxDir
    $ownerSid = (New-Object System.Security.Principal.NTAccount($acl.Owner)).Translate([System.Security.Principal.SecurityIdentifier]).Value

    # Delegate policy evaluation to shared function (injects acquired ACL + owner SID)
    $result = Evaluate-PfxDirPolicy -Acl $acl -ExpectedUserSid $expectedSignerSid -OwnerSid $ownerSid -SystemSid $systemSid -IdentityResolutionFailure $false
    if ($result -ne "OK") { throw "PFX directory policy violation: $result" }

    # No reparse point on PFX directory itself (shared function checks ancestors, not self)
    $item = Get-Item $pfxDir -Force
    if ($item.LinkType) {
        throw "PFX directory is a reparse point: $($item.LinkType) -> $($item.Target)"
    }
}

# ============================================================
# MAIN PROCEDURE
# ============================================================
try {
    # --------------------------------------------------------
    # 0. ENV VAR GUARD
    # --------------------------------------------------------
    if ($env:SYSTEMMONITOR_CERT_PASSWORD -and $env:SYSTEMMONITOR_CERT_PASSWORD.Length -gt 0) {
        throw "SYSTEMMONITOR_CERT_PASSWORD is set. Unset it or use that path explicitly. This procedure requires -CertPassword parameter path."
    }

    # --------------------------------------------------------
    # 1. PREFLIGHT CHECKS
    # --------------------------------------------------------
    Write-Host "Running preflight checks..."

    # 1a. Preserved artifact hash
    if (-not (Test-Path $preservedMsix -PathType Leaf)) { throw "Preserved artifact missing: $preservedMsix" }
    $ph = Get-FileHashSafe $preservedMsix
    if ($ph -ne $preservedHash) { throw "Preserved artifact hash mismatch: $ph" }

    # 1b. Candidate output dir absent
    if (Test-Path $outputDir) { throw "Candidate output directory already exists: $outputDir" }

    # 1c. PFX file absent
    if (Test-Path $pfxPath -PathType Leaf) { throw "PFX file already exists: $pfxPath" }

    # 1d. PFX directory ACL/owner/redirection (SID-based)
    if (-not (Test-Path $pfxDir -PathType Container)) { throw "PFX parent directory missing: $pfxDir" }
    Check-PfxDirectoryPolicy
    Check-AncestorRedirection -StartPath $pfxDir

    # 1e. Resolved input paths exist
    @(
        (Join-Path $repoRoot "SystemMonitor\SystemMonitor.csproj"),
        $manifestPath,
        (Join-Path $repoRoot "WidgetsManifest.xml"),
        (Join-Path $repoRoot "SystemMonitor\Assets")
    ) | ForEach-Object {
        if (-not (Test-Path $_)) { throw "Missing input: $_" }
    }

    # 1f. Explicit signer eligibility
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$certThumbprint" -ErrorAction SilentlyContinue
    if (-not $cert) { throw "Certificate not found in CurrentUser\My: $certThumbprint" }
    if (-not $cert.HasPrivateKey) { throw "Certificate has no private key." }
    if ($cert.NotAfter -lt (Get-Date)) { throw "Certificate expired: $($cert.NotAfter)" }
    if ($cert.Subject -ne "CN=Developer") { throw "Certificate subject mismatch: $($cert.Subject)" }

    Write-Host "All preflight checks passed."

    # --------------------------------------------------------
    # 2. COLLECT SECURESTRING (masked input only)
    # --------------------------------------------------------
    # NOTE: Read-Host -AsSecureString prevents console echo, transcript capture,
    # and parameter serialization. HOWEVER, the packaging script converts the
    # SecureString to plain text for `signtool /p`, so the password appears in
    # the signtool child-process command line. This is inherent to signtool.exe
    # requiring `/p <plaintext>`. No mitigation in current script.
    $certPassword = Read-Host "PFX export password" -AsSecureString
    if (-not $certPassword -or $certPassword.Length -eq 0) { throw "Empty password." }

    # --------------------------------------------------------
    # 3. MANIFEST VERSION CHANGE (assert start, verify whole-manifest diff)
    # --------------------------------------------------------
    $xml = [xml](Get-Content $manifestPath -Raw)
    if ($xml.Package.Identity.Version -ne "1.0.0.6") {
        throw "Manifest version is not 1.0.0.6 (current: $($xml.Package.Identity.Version)). Aborting."
    }
    $originalManifestXml = $xml.OuterXml

    $xml.Package.Identity.Version = "0.1.0.0"
    $xml.Save($manifestPath)

    # Verify diff is ONLY the Version attribute via whole-manifest comparison
    $newXml = [xml](Get-Content $manifestPath -Raw)
    if ($newXml.Package.Identity.Version -ne "0.1.0.0") { throw "Manifest version not updated to 0.1.0.0" }
    if (-not (Compare-ManifestXml $originalManifestXml $newXml)) {
        throw "Manifest differs beyond the intended Identity/@Version change."
    }

    Write-Host "Manifest version changed: 1.0.0.6 -> 0.1.0.0 (only Version attribute modified)."

    # --------------------------------------------------------
    # 4. PACKAGING EXECUTION
    # --------------------------------------------------------
    Write-Host "Starting packaging..."
    $scriptPath = Join-Path $scriptDir "Create-TestMsix.ps1"

    $invokeResult = Invoke-AndCheckExitCode -ScriptBlock {
        & $scriptPath `
          -ProjectRelativePath "SystemMonitor\SystemMonitor.csproj" `
          -PackageManifestPath "SystemMonitor\SystemMonitor\Package.appxmanifest" `
          -WidgetsManifestPath "WidgetsManifest.xml" `
          -AssetsRelativePath "SystemMonitor\Assets" `
          -OutputFolder "msix-output-v0.1.0.0" `
          -PublisherCN "Developer" `
          -IdentityName "com.test.systemmonitor" `
          -Runtime "win-x64" `
          -CertificateThumbprint $certThumbprint `
          -PfxExportPath $pfxPath `
          -CertPassword $certPassword
    }

    if (-not $invokeResult.Success) {
        throw "Packaging script failed: $($invokeResult.Error)"
    }

    # MSIX existence (necessary but not sufficient per script's undocumented exit contract)
    if (-not (Test-Path $msixPath -PathType Leaf)) { throw "MSIX not created despite exit code 0" }

    $packagingSuccess = $true

    # --------------------------------------------------------
    # 5. POST-PACKAGE VERIFICATION (assertions)
    # --------------------------------------------------------
    Write-Host "Verifying packaged artifact..."

    # 5a. Signature status & signer thumbprint
    $sig = Get-AuthenticodeSignature $msixPath
    Assert-Condition ($sig.Status -eq [System.Management.Automation.SignatureStatus]::Valid) `
        "Signature status not Valid: $($sig.Status)"
    Assert-Condition ($sig.SignerCertificate.Thumbprint -eq $certThumbprint) `
        "Signer thumbprint mismatch: $($sig.SignerCertificate.Thumbprint)"
    Write-Host "Signature: $($sig.Status) — $($sig.StatusMessage)"
    Write-Host "Signer: $($sig.SignerCertificate.Thumbprint)"

    # 5b. Packaged identity (read AppxManifest.xml from MSIX)
    $zip = [System.IO.Compression.ZipFile]::OpenRead($msixPath)
    $manifestEntry = $zip.GetEntry("AppxManifest.xml")
    if (-not $manifestEntry) { throw "AppxManifest.xml not found in MSIX" }
    $reader = New-Object System.IO.StreamReader($manifestEntry.Open())
    $pkgXml = [xml]$reader.ReadToEnd()
    $reader.Close(); $reader = $null
    $zip.Dispose(); $zip = $null

    $id = $pkgXml.Package.Identity
    Assert-Condition ($id.Name -eq $expectedIdentity.Name) "Identity Name: $($id.Name)"
    Assert-Condition ($id.Publisher -eq $expectedIdentity.Publisher) "Identity Publisher: $($id.Publisher)"
    Assert-Condition ($id.Version -eq $expectedIdentity.Version) "Identity Version: $($id.Version)"
    Assert-Condition ($id.ProcessorArchitecture -eq $expectedIdentity.ProcessorArchitecture) "Identity Arch: $($id.ProcessorArchitecture)"
    Write-Host "Packaged identity verified: $($id.Name) / $($id.Publisher) / $($id.Version) / $($id.ProcessorArchitecture)"

    # 5c. Preserved artifact unchanged
    $preservedHashNow = Get-FileHashSafe $preservedMsix
    Assert-Condition ($preservedHashNow -eq $preservedHash) "Preserved artifact corrupted: $preservedHashNow"

    # 5d. Record MSIX hash
    $msixHash = Get-FileHashSafe $msixPath
    Write-Host "MSIX SHA-256: $msixHash"

    # 5e. SystemMonitor.dll hash (temp extraction with GUID-scoped dir, cleanup reported)
    $tempExtractDir = Join-Path $env:TEMP "SystemMonitor_candidate_$(New-Guid)"
    New-Item -ItemType Directory -Path $tempExtractDir | Out-Null

    $zip = [System.IO.Compression.ZipFile]::OpenRead($msixPath)
    $dllEntry = $zip.GetEntry("SystemMonitor.dll")
    if (-not $dllEntry) { throw "SystemMonitor.dll not found in MSIX" }
    $dllPath = Join-Path $tempExtractDir "SystemMonitor.dll"
    $dllEntry.ExtractToFile($dllPath)
    $zip.Dispose(); $zip = $null

    $dllHash = Get-FileHashSafe $dllPath
    Write-Host "SystemMonitor.dll SHA-256: $dllHash"
    $asm = [System.Reflection.AssemblyName]::GetAssemblyName($dllPath)
    Write-Host "Assembly Version: $($asm.Version)"

    $verificationSuccess = $true

    Write-Host ""
    Write-Host "=== PACKAGING & VERIFICATION COMPLETE ==="
    Write-Host "Candidate: $msixPath"
    Write-Host "PFX retained at $pfxPath (separate deletion approval required)"
    Write-Host "Preserved artifact verified unchanged."
    Write-Host ""
    Write-Host "AWAITING INSTALLATION GATE APPROVAL — NO FURTHER ACTIONS AUTHORIZED"
}
catch {
    $originalError = $_
    Report-FailureState $originalError
    exit 1
}
finally {
    Dispose-Resources
}