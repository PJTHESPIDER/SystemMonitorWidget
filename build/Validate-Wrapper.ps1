<#
.SYNOPSIS
    Validation fixtures for Package-Alpha.ps1 wrapper logic using shared helpers.
    No real packaging, certificate operations, or filesystem changes outside temp.
#>

# ============================================================
# IMPORT SHARED HELPERS (side-effect-free definitions only)
# ============================================================
. "$PSScriptRoot\Shared-PackagingHelpers.ps1"

# ============================================================
# TEST FIXTURES
# ============================================================
$testRoot = Join-Path $env:TEMP "PackageAlphaTest_$(New-Guid)"
New-Item -ItemType Directory -Path $testRoot | Out-Null

$script:passed = 0
$script:failed = 0

function Assert-Test($condition, $message) {
    if ($condition) {
        Write-Host "  PASS: $message"
        $script:passed++
    }
    else {
        Write-Host "  FAIL: $message"
        $script:failed++
    }
}

# ============================================================
# TEST 1: Manifest Comparison (shared Compare-ManifestXml + New-ValidManifest)
# ============================================================
Write-Host "=== TEST 1: Manifest Comparison (shared) ==="

$xml1 = New-ValidManifest "1.0.0.6"
$xml2 = New-ValidManifest "0.1.0.0"

Assert-Test (Compare-ManifestXml $xml1 $xml2) "Version-only change accepted (shared Compare-ManifestXml)"

# Change Publisher -> should reject
$xml3 = New-ValidManifest "1.0.0.6"
$ns = New-Object System.Xml.XmlNamespaceManager($xml3.NameTable)
$ns.AddNamespace("f", "http://schemas.microsoft.com/appx/manifest/foundation/windows10")
$xml3.SelectSingleNode("/f:Package/f:Identity", $ns).SetAttribute("Publisher", "CN=Other")
Assert-Test (-not (Compare-ManifestXml $xml1 $xml3)) "Publisher change rejected (shared)"

# Change Architecture -> should reject
$xml4 = New-ValidManifest "1.0.0.6"
$xml4.SelectSingleNode("/f:Package/f:Identity", $ns).SetAttribute("ProcessorArchitecture", "x86")
Assert-Test (-not (Compare-ManifestXml $xml1 $xml4)) "Architecture change rejected (shared)"

# Change Name -> should reject
$xml5 = New-ValidManifest "1.0.0.6"
$xml5.SelectSingleNode("/f:Package/f:Identity", $ns).SetAttribute("Name", "com.test.other")
Assert-Test (-not (Compare-ManifestXml $xml1 $xml5)) "Name change rejected (shared)"

# Add extra Version attribute elsewhere -> should reject
$xml6 = New-ValidManifest "1.0.0.6"
$prop = $xml6.CreateElement("Properties", "http://schemas.microsoft.com/appx/manifest/foundation/windows10")
$prop.SetAttribute("Version", "9.9.9.9")
$xml6.DocumentElement.AppendChild($prop)
Assert-Test (-not (Compare-ManifestXml $xml1 $xml6)) "Extra Version attribute elsewhere rejected (shared)"

# ============================================================
# TEST 2: ACL Policy Evaluation (shared Evaluate-PfxDirPolicy)
# Uses real NTAccount and SecurityIdentifier objects to match production.
# ============================================================
Write-Host ""
Write-Host "=== TEST 2: ACL Policy Evaluation (shared, real identity objects) ==="

$currentUser = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$userSid = $currentUser.User.Value
$systemSid = "S-1-5-18"

# Helper to create production-shaped ACL mock with real NTAccount/SecurityIdentifier objects
function New-RealisticAcl {
    param(
        [string]$OwnerAccountName,      # e.g., "PJ-BLADE\payto" or "NT AUTHORITY\SYSTEM"
        [Object[]]$AceSpecs             # @{ Principal, Rights, Type, Inherited }
    )
    # Principal can be NTAccount, SecurityIdentifier, or string (account name)
    $aces = $AceSpecs | ForEach-Object {
        $principal = $_.Principal
        if ($principal -is [string]) {
            $principal = New-Object System.Security.Principal.NTAccount($principal)
        }
        $ace = [PSCustomObject]@{
            IdentityReference = $principal
            FileSystemRights = $_.Rights
            AccessControlType = $_.Type
            IsInherited = $_.Inherited
            InheritanceFlags = if ($_.Inherited) { "ContainerInherit, ObjectInherit" } else { "ContainerInherit, ObjectInherit" }
            PropagationFlags = "None"
        }
        $ace
    }
    [PSCustomObject]@{
        AreAccessRulesProtected = $true
        Owner = New-Object System.Security.Principal.NTAccount($OwnerAccountName)
        Access = $aces
    }
}

# Valid ACL: NTAccount SYSTEM + NTAccount expected user (production-shaped)
$validAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)
Assert-Test ((Evaluate-PfxDirPolicy -Acl $validAcl -ExpectedUserSid $userSid -OwnerSid $userSid) -eq "OK") "Valid NTAccount ACL accepted"

# Valid ACL: SecurityIdentifier SYSTEM + SecurityIdentifier expected user
$validAclSid = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = [System.Security.Principal.SecurityIdentifier]::new("S-1-5-18"); Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = [System.Security.Principal.SecurityIdentifier]::new($userSid); Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)
Assert-Test ((Evaluate-PfxDirPolicy -Acl $validAclSid -ExpectedUserSid $userSid -OwnerSid $userSid) -eq "OK") "Valid SecurityIdentifier ACL accepted"

# Wrong owner: OwnerSid mismatches
$wrongOwnerAcl = New-RealisticAcl "PJ-BLADE\other" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)
Assert-Test ((Evaluate-PfxDirPolicy -Acl $wrongOwnerAcl -ExpectedUserSid $userSid -OwnerSid $systemSid) -like "Wrong owner*") "Wrong OwnerSid rejected"

# Extra principal (resolvable but unexpected) - policy requires exactly 2 ACEs, so count check triggers first
$extraAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "BUILTIN\Administrators"; Rights = "Read"; Type = "Allow"; Inherited = $false }
)
Assert-Test ((Evaluate-PfxDirPolicy -Acl $extraAcl -ExpectedUserSid $userSid -OwnerSid $userSid) -like "Expected 2 explicit ACEs*") "Extra resolvable principal rejected (count check)"

# Deny entry
$denyAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Deny"; Inherited = $false }
)
Assert-Test ((Evaluate-PfxDirPolicy -Acl $denyAcl -ExpectedUserSid $userSid -OwnerSid $userSid) -like "Unexpected ACE*") "Deny entry rejected"

# Missing required rights (Read instead of FullControl)
$readOnlyAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "Read"; Type = "Allow"; Inherited = $false }
)
Assert-Test ((Evaluate-PfxDirPolicy -Acl $readOnlyAcl -ExpectedUserSid $userSid -OwnerSid $userSid) -like "Unexpected ACE*") "Missing FullControl rejected"

# Inheritance enabled
$inheritAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $true },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $true }
)
$inheritAcl.AreAccessRulesProtected = $false
Assert-Test ((Evaluate-PfxDirPolicy -Acl $inheritAcl -ExpectedUserSid $userSid -OwnerSid $userSid) -eq "Inheritance enabled") "Inheritance enabled rejected"

# ============================================================
# TEST 2b: Identity-Resolution Failure (through SHARED policy path)
# ============================================================
Write-Host ""
Write-Host "=== TEST 2b: Identity-Resolution Failure (shared policy path) ==="

$validAclForResolution = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)

# Test through the ACTUAL shared Evaluate-PfxDirPolicy with IdentityResolutionFailure=$true
# OwnerSid provided but ignored when IdentityResolutionFailure=$true
$result = Evaluate-PfxDirPolicy -Acl $validAclForResolution -ExpectedUserSid $userSid -OwnerSid $userSid -IdentityResolutionFailure $true
Assert-Test ($result -eq "Identity resolution failed: NTAccount.Translate threw exception") "Identity-resolution failure via shared policy path"

# Unresolvable NTAccount (fake account that doesn't exist)
$unresolvableAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "NONEXISTENT\FakeAccount"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)
$result = Evaluate-PfxDirPolicy -Acl $unresolvableAcl -ExpectedUserSid $userSid -OwnerSid $userSid
Assert-Test ($result -like "Identity resolution failed for ACE*") "Unresolvable NTAccount rejected"

# Null/unsupported identity representation
$nullIdentityAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)
# Replace one IdentityReference with null
$nullIdentityAcl.Access[1].IdentityReference = $null
$result = Evaluate-PfxDirPolicy -Acl $nullIdentityAcl -ExpectedUserSid $userSid -OwnerSid $userSid
Assert-Test ($result -like "Identity resolution failed for ACE*<null*") "Null IdentityReference rejected"

# Unsupported type (PSCustomObject instead of NTAccount/SecurityIdentifier)
$unsupportedAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)
$unsupportedAcl.Access[1].IdentityReference = [PSCustomObject]@{ Value = "S-1-5-999" }
$result = Evaluate-PfxDirPolicy -Acl $unsupportedAcl -ExpectedUserSid $userSid -OwnerSid $userSid
Assert-Test ($result -like "Identity resolution failed for ACE*unsupported*") "Unsupported identity type rejected"

# Missing required SYSTEM entry
$missingSystemAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)
$result = Evaluate-PfxDirPolicy -Acl $missingSystemAcl -ExpectedUserSid $userSid -OwnerSid $userSid
Assert-Test ($result -like "Expected 2 explicit ACEs*") "Missing SYSTEM entry rejected (count mismatch)"

# Missing required user entry
$missingUserAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)
$result = Evaluate-PfxDirPolicy -Acl $missingUserAcl -ExpectedUserSid $userSid -OwnerSid $userSid
Assert-Test ($result -like "Expected 2 explicit ACEs*") "Missing user entry rejected (count mismatch)"

# Valid pair + additional unexpected ACE AFTER both required entries - count check triggers first
$validPlusExtraAcl = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "BUILTIN\Users"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)
$result = Evaluate-PfxDirPolicy -Acl $validPlusExtraAcl -ExpectedUserSid $userSid -OwnerSid $userSid
Assert-Test ($result -like "Expected 2 explicit ACEs*") "Extra ACE after required pair rejected (count check)"

# ============================================================
# TEST 2c: Missing/Empty OwnerSid Rejection
# ============================================================
Write-Host ""
Write-Host "=== TEST 2c: Missing/Empty OwnerSid Rejection ==="

$aclForMissingOwner = New-RealisticAcl "PJ-BLADE\payto" @(
    @{ Principal = "NT AUTHORITY\SYSTEM"; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Principal = "PJ-BLADE\payto"; Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)

# Empty OwnerSid - PowerShell parameter binding rejects before function runs
try {
    $result = Evaluate-PfxDirPolicy -Acl $aclForMissingOwner -ExpectedUserSid $userSid -OwnerSid ""
    Assert-Test $false "Should have thrown parameter binding error"
}
catch {
    Assert-Test $true "Empty OwnerSid throws parameter binding error (not OK)"
}

# Whitespace OwnerSid - passes binding, caught by function validation
$result = Evaluate-PfxDirPolicy -Acl $aclForMissingOwner -ExpectedUserSid $userSid -OwnerSid "   "
Assert-Test ($result -like "OwnerSid not provided*") "Whitespace OwnerSid rejected by function validation"

# Missing OwnerSid entirely - PowerShell mandatory parameter enforcement.
# Calling the function without a mandatory parameter prompts interactively
# in a console session, which would hang this script. The contract is
# therefore asserted statically: the parameter must be declared mandatory.
$sharedSource = Get-Content (Join-Path $PSScriptRoot "Shared-PackagingHelpers.ps1") -Raw
$mandatoryOwnerSid = $sharedSource -match '\[Parameter\(Mandatory=\$true\)\]\[string\]\$OwnerSid'
Assert-Test $mandatoryOwnerSid "OwnerSid parameter is declared mandatory (missing value cannot be accepted)"

# ============================================================
# TEST 2d: New-MockAcl compatibility with Evaluate-PfxDirPolicy
# ============================================================
Write-Host ""
Write-Host "=== TEST 2d: New-MockAcl compatibility (shared) ==="

# New-MockAcl must produce a fixture whose IdentityReference values are real
# SecurityIdentifier objects, so Evaluate-PfxDirPolicy accepts it rather than
# rejecting it as an unsupported identity type.
$mockAcl = New-MockAcl -OwnerSid $userSid -Aces @(
    @{ Sid = $systemSid; Rights = "FullControl"; Type = "Allow"; Inherited = $false },
    @{ Sid = $userSid;   Rights = "FullControl"; Type = "Allow"; Inherited = $false }
)

$mockIdentityTypes = $mockAcl.Access | ForEach-Object { $_.IdentityReference.GetType().Name }
Assert-Test (($mockIdentityTypes | Where-Object { $_ -ne "SecurityIdentifier" }).Count -eq 0) "New-MockAcl emits SecurityIdentifier identities"

$mockResult = Evaluate-PfxDirPolicy -Acl $mockAcl -ExpectedUserSid $userSid -OwnerSid $userSid
Assert-Test ($mockResult -eq "OK") "New-MockAcl fixture accepted by Evaluate-PfxDirPolicy (OK)"

# ============================================================
# TEST 3: Ancestor Redirection (shared Check-AncestorRedirection)
# ============================================================
Write-Host ""
Write-Host "=== TEST 3: Ancestor Redirection (shared) ==="

# No reparse points in test tree
Assert-Test (Check-AncestorRedirection -StartPath $testRoot) "No reparse points accepted (shared Check-AncestorRedirection)"

# Test junction detection via injection (no admin required)
$junctionTarget = Join-Path $testRoot "junction-target"
New-Item -ItemType Directory -Path $junctionTarget | Out-Null
$junctionLink = Join-Path $testRoot "junction-link"

# Test injection path
try {
    Check-AncestorRedirection -StartPath $junctionLink -InjectReparsePointAt $junctionLink
    Assert-Test $false "Injected reparse point should have been detected"
}
catch {
    Assert-Test $true "Injected reparse point detected and rejected (shared Check-AncestorRedirection + injection)"
}

# Real junction creation (if available)
$junctionCreated = $false
try {
    cmd /c "mklink /J `"$junctionLink`" `"$junctionTarget`"" 2>$null | Out-Null
    if (Test-Path $junctionLink) { $junctionCreated = $true }
}
catch { }

if ($junctionCreated) {
    try {
        Check-AncestorRedirection -StartPath $junctionLink
        Assert-Test $false "Real reparse point should have been detected"
    }
    catch {
        Assert-Test $true "Real reparse point detected and rejected"
    }
}
else {
    Write-Host "  SKIP: Real junction creation not available (requires admin)"
}

# Ancestor inspection failure must reject (fail-closed), not silently succeed.
# A non-existent start path makes Get-Item throw; the helper must surface that
# as a rejection rather than returning $true.
$missingAncestorPath = Join-Path $testRoot "does-not-exist-$(New-Guid)"
try {
    Check-AncestorRedirection -StartPath $missingAncestorPath
    Assert-Test $false "Ancestor inspection failure should reject, not succeed"
}
catch {
    Assert-Test ($_.Exception.Message -like "Ancestor inspection failed*") "Ancestor inspection failure rejects (fail-closed)"
}

# ============================================================
# TEST 3b: Real PFX Directory Ancestor Inspection (shared)
# ============================================================
Write-Host ""
Write-Host "=== TEST 3b: Real PFX Directory Ancestor Inspection (shared) ==="

$pfxDirReal = "C:\Users\payto\AppData\Local\SystemMonitor\certs\pfx-export"
if (Test-Path $pfxDirReal -PathType Container) {
    try {
        Check-AncestorRedirection -StartPath $pfxDirReal
        Assert-Test $true "Real PFX directory ancestor chain: no reparse points detected (shared)"
        $current = $pfxDirReal
        while ($current -and $current.Length -gt 3) {
            $item = Get-Item $current -Force -ErrorAction SilentlyContinue
            if ($item) {
                $linkInfo = if ($item.LinkType) { " [REPARSE: $($item.LinkType) -> $($item.Target)]" } else { "" }
                Write-Host "  $($item.FullName)$linkInfo"
            }
            $parent = Split-Path -Parent $current
            if ($parent -eq $current) { break }
            $current = $parent
        }
    }
    catch {
        Assert-Test $false "Real PFX directory ancestor chain: $($_.Exception.Message)"
    }
}
else {
    Write-Host "  SKIP: Real PFX directory not found at $pfxDirReal"
}

# ============================================================
# TEST 4: ZIP Entry Handling (shared Test-MsixRequiredEntries)
# ============================================================
Write-Host ""
Write-Host "=== TEST 4: ZIP Entry Handling (shared) ==="

function New-TestMsix($includeManifest, $includeDll) {
    $zipPath = Join-Path $testRoot "test_$(New-Guid).msix"
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    if ($includeManifest) {
        $entry = $zip.CreateEntry("AppxManifest.xml")
        $writer = New-Object System.IO.StreamWriter($entry.Open())
        $writer.Write((New-ValidManifest "0.1.0.0").OuterXml)
        $writer.Close()
    }
    if ($includeDll) {
        $entry = $zip.CreateEntry("SystemMonitor.dll")
        $writer = New-Object System.IO.StreamWriter($entry.Open())
        $writer.Write("dummy")
        $writer.Close()
    }
    $zip.Dispose()
    return $zipPath
}

# Missing manifest
$zipNoManifest = New-TestMsix $false $true
try { Test-MsixRequiredEntries $zipNoManifest; Assert-Test $false "Should have thrown" } catch { Assert-Test $true "Missing manifest throws (shared Test-MsixRequiredEntries)" }

# Missing DLL
$zipNoDll = New-TestMsix $true $false
try { Test-MsixRequiredEntries $zipNoDll; Assert-Test $false "Should have thrown" } catch { Assert-Test $true "Missing DLL throws (shared)" }

# Both present
$zipBoth = New-TestMsix $true $true
try { Test-MsixRequiredEntries $zipBoth; Assert-Test $true "Both entries accepted (shared)" } catch { Assert-Test $false "Should not throw: $($_.Exception.Message)" }

# ============================================================
# TEST 5: Invocation/Failure Propagation (shared Invoke-AndCheckExitCode)
# ============================================================
Write-Host ""
Write-Host "=== TEST 5: Invocation/Failure Propagation (shared) ==="

# Create stand-in scripts
$successScript = Join-Path $testRoot "success.ps1"
"exit 0" | Set-Content $successScript

$throwScript = Join-Path $testRoot "throw.ps1"
"throw 'Script error'" | Set-Content $throwScript

$nonTermScript = Join-Path $testRoot "nonterm.ps1"
"Write-Error 'Non-terminating error'; exit 0" | Set-Content $nonTermScript

$nonzeroScript = Join-Path $testRoot "nonzero.ps1"
"exit 42" | Set-Content $nonzeroScript

$staleExitScript = Join-Path $testRoot "staleexit.ps1"
@'
$global:LASTEXITCODE = 99; exit 0
'@ | Set-Content $staleExitScript

# Use shared Invoke-AndCheckExitCode
function Invoke-WrapperStyle($scriptPath) {
    return Invoke-AndCheckExitCode -ScriptBlock { & $scriptPath }
}

# Success
$result = Invoke-WrapperStyle $successScript
Assert-Test ($result.Success -and $result.ExitCode -eq 0) "Successful script -> success (shared Invoke-AndCheckExitCode)"

# Throw
$result = Invoke-WrapperStyle $throwScript
Assert-Test (-not $result.Success -and $result.Error -like "*Script error*") "Throw -> failure with error (shared)"

# Non-terminating error (Write-Error with exit 0)
$result = Invoke-WrapperStyle $nonTermScript
Assert-Test ($result.Success -and $result.ExitCode -eq 0) "Non-terminating error + exit 0 -> success (shared, checks exit code only)"

# Non-zero exit
$result = Invoke-WrapperStyle $nonzeroScript
Assert-Test (-not $result.Success -and $result.ExitCode -eq 42) "Non-zero exit -> failure (shared)"

# Stale LASTEXITCODE (script exits 0 overwrites prior value)
$result = Invoke-WrapperStyle $staleExitScript
Assert-Test ($result.Success -and $result.ExitCode -eq 0) "Stale LASTEXITCODE overwritten by script exit 0 -> success (shared)"

# Ordinary success-stream output must not mix with the structured result.
# The script writes to the success stream; the caller must still receive
# exactly one hashtable, not an array of output + hashtable.
$noisyScript = Join-Path $testRoot "noisy.ps1"
@'
Write-Output "line one"
Write-Output "line two"
exit 0
'@ | Set-Content $noisyScript

$result = Invoke-WrapperStyle $noisyScript
Assert-Test ($result -is [hashtable]) "Script output does not mix with result (result is a single hashtable)"
Assert-Test ($result.Success -and $result.ExitCode -eq 0) "Script output does not contaminate exit code (Success=True, ExitCode=0)"

# A stale LASTEXITCODE set before invocation must not leak into the result
# when the invoked script produces no native exit code of its own.
$global:LASTEXITCODE = 77
$noExitScript = Join-Path $testRoot "noexit.ps1"
"Write-Output 'no native exit'" | Set-Content $noExitScript
$result = Invoke-WrapperStyle $noExitScript
Assert-Test ($result.Success -and $result.ExitCode -eq 0) "Pre-existing LASTEXITCODE does not contaminate result (reset to 0)"

# ============================================================
# TEST 5b: Package-Alpha.ps1 Control Flow Validation (shared Invoke-AndCheckExitCode)
# ============================================================
Write-Host ""
Write-Host "=== TEST 5b: Control Flow Validation (shared Invoke-AndCheckExitCode) ==="

function Test-PackagingControlFlow() {
    $results = @()

    # Test 1: Explicit nonzero exit (exit 1)
    $script1 = Join-Path $testRoot "ctrlflow1.ps1"
    @'
try {
    exit 1
}
catch {
    Write-Host "Caught: $($_.Exception.Message)"
    exit 1
}
finally {
    Write-Host "Finally ran"
}
'@ | Set-Content $script1

    $result = Invoke-AndCheckExitCode -ScriptBlock { & $script1 }
    $results += "Explicit exit 1: Success=$($result.Success), ExitCode=$($result.ExitCode), Error=$($result.Error)"

    # Test 2: Terminating exception (throw)
    $script2 = Join-Path $testRoot "ctrlflow2.ps1"
    @'
try {
    throw "Terminating error"
}
catch {
    Write-Host "Caught: $($_.Exception.Message)"
    exit 1
}
finally {
    Write-Host "Finally ran"
}
'@ | Set-Content $script2

    $result = Invoke-AndCheckExitCode -ScriptBlock { & $script2 }
    $results += "Throw: Success=$($result.Success), ExitCode=$($result.ExitCode), Error=$($result.Error)"

    # Test 3: Normal completion with stale LASTEXITCODE
    $script3 = Join-Path $testRoot "ctrlflow3.ps1"
    @'
$global:LASTEXITCODE = 99
# Normal completion, no explicit exit
Write-Host "Script completed normally"
'@ | Set-Content $script3

    $result = Invoke-AndCheckExitCode -ScriptBlock { & $script3 }
    $results += "Normal completion (stale LASTEXITCODE=99): Success=$($result.Success), ExitCode=$($result.ExitCode), Error=$($result.Error)"

    # Test 4: Successful native exit 0 followed by assignments/Write-Host and normal completion
    $script4 = Join-Path $testRoot "ctrlflow4.ps1"
    @'
exit 0
$global:LASTEXITCODE = 99  # Assignment AFTER successful exit
Write-Host "Post-exit assignment and Write-Host"
'@ | Set-Content $script4

    $result = Invoke-AndCheckExitCode -ScriptBlock { & $script4 }
    $results += "Exit 0 + post-assignments: Success=$($result.Success), ExitCode=$($result.ExitCode), Error=$($result.Error)"

    # Test 5: Explicit exit 0 after stale LASTEXITCODE
    $script5 = Join-Path $testRoot "ctrlflow5.ps1"
    @'
$global:LASTEXITCODE = 99
exit 0
'@ | Set-Content $script5

    $result = Invoke-AndCheckExitCode -ScriptBlock { & $script5 }
    $results += "Explicit exit 0 (stale LASTEXITCODE=99): Success=$($result.Success), ExitCode=$($result.ExitCode), Error=$($result.Error)"

    return $results
}

$ctrlResults = Test-PackagingControlFlow
$ctrlResults | ForEach-Object { Write-Host "  $_" }

Assert-Test ($ctrlResults[0] -match "Success=False") "Explicit exit 1 -> failure"
Assert-Test ($ctrlResults[1] -match "Success=False") "Throw -> failure"
Assert-Test ($ctrlResults[2] -match "Success=False") "Normal completion (stale) -> failure (retains stale LASTEXITCODE)"
Assert-Test ($ctrlResults[3] -match "Success=True") "Exit 0 + post-assignments -> success (exit code 0 observed)"
Assert-Test ($ctrlResults[4] -match "Success=True") "Explicit exit 0 (stale) -> success (overwrites stale)"

# ============================================================
# TEST 6: Failure Reporting (shared Format-FailureStateReport)
# ============================================================
Write-Host ""
Write-Host "=== TEST 6: Failure Reporting (shared) ==="

$report = Format-FailureStateReport `
    -ErrorRecord ([Exception]::new("Original packaging error")) `
    -PackagingSuccess $false `
    -VerificationSuccess $false `
    -ManifestPath "test" `
    -MsixPath "test" `
    -PfxPath "test" `
    -PreservedMsixPath "test" `
    -PreservedHash "hash" `
    -TempExtractDir "test-path"

Assert-Test ($report -match "Original packaging error") "Original error preserved (shared Format-FailureStateReport)"
Assert-Test ($report -match "Packaging step success: False") "Packaging status reported (shared)"
Assert-Test ($report -match "Verification step success: False") "Verification status reported (shared)"

# Package-Alpha.ps1 is an excluded, uncommitted wrapper. When it is absent
# (for example in a clean checkout of the committed validation set), the
# wrapper-specific assertions are skipped rather than failed, so this
# script remains self-contained.
$wrapperPath = Join-Path $PSScriptRoot "Package-Alpha.ps1"
$wrapperPresent = Test-Path $wrapperPath -PathType Leaf

# ============================================================
# TEST 7: SecureString Description (static check against wrapper comment)
# ============================================================
Write-Host ""
Write-Host "=== TEST 7: SecureString Description ==="

if ($wrapperPresent) {
    $content = Get-Content $wrapperPath -Raw
    $descMatch = $content -match 'Read-Host -AsSecureString prevents console echo'
    $plaintextMatch = $content -match 'plain text for.*signtool'
    $noMitigationMatch = $content -match 'No mitigation in current script'

    Assert-Test $descMatch "Describes masked input (wrapper comment)"
    Assert-Test $plaintextMatch "Describes plaintext signtool (wrapper comment)"
    Assert-Test $noMitigationMatch "Describes no mitigation (wrapper comment)"
}
else {
    Write-Host "  SKIP: Package-Alpha.ps1 not present (excluded wrapper) - SecureString description checks skipped"
}

# ============================================================
# TEST 8: Parser Check on Wrapper Script
# ============================================================
Write-Host ""
Write-Host "=== TEST 8: PowerShell Parser Check ==="

if ($wrapperPresent) {
    try {
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($content, [ref]$null, [ref]$null)
        if ($ast.Errors.Count -gt 0) {
            Assert-Test $false "Parser errors: $($ast.Errors.Count)"
            $ast.Errors | ForEach-Object { Write-Host "  Line $($_.Extent.StartLineNumber): $($_.Message)" }
        }
        else {
            Assert-Test $true "Parser: no errors"
        }
    }
    catch {
        Assert-Test $false "Parser exception: $($_.Exception.Message)"
    }
}
else {
    Write-Host "  SKIP: Package-Alpha.ps1 not present (excluded wrapper) - parser check skipped"
}

# Check key patterns (shared function usage)
if ($wrapperPresent) {
    Assert-Test ($content -match '\$msixPath') "msixPath referenced"
    Assert-Test ($content -match '\$originalManifestXml = \$xml\.OuterXml') "originalManifestXml captured"
    Assert-Test ($content -match 'Compare-ManifestXml \$originalManifestXml') "shared Compare-ManifestXml used"
    Assert-Test ($content -match 'Evaluate-PfxDirPolicy') "shared Evaluate-PfxDirPolicy used"
    Assert-Test ($content -match 'Check-AncestorRedirection') "shared Check-AncestorRedirection used"
    Assert-Test ($content -match 'Format-FailureStateReport') "shared Format-FailureStateReport used"
    Assert-Test ($content -match 'Dispose-Resources') "Cleanup function defined"
}
else {
    Write-Host "  SKIP: Package-Alpha.ps1 not present (excluded wrapper) - key pattern checks skipped"
}

# ============================================================
# TEST 9: PfxExportPath validation (shared Resolve-PfxExportPath)
# ============================================================
Write-Host ""
Write-Host "=== TEST 9: PfxExportPath validation (shared) ==="

# Non-destructive boundary: a throwaway build dir under TEMP. No MSIX is
# built, no key is exported, and no cleanup root is deleted.
$pfxTestBuildDir = Join-Path $testRoot "pfx-build"
New-Item -ItemType Directory -Path $pfxTestBuildDir | Out-Null
$pfxTestOutputFolder = "msix-output-test"
$pfxTestOutDir = Join-Path $pfxTestBuildDir $pfxTestOutputFolder
New-Item -ItemType Directory -Path $pfxTestOutDir | Out-Null
$pfxTestExternalDir = Join-Path $testRoot "pfx-external"
New-Item -ItemType Directory -Path $pfxTestExternalDir | Out-Null

# 9a. Existing destination rejected.
$existingPfx = Join-Path $pfxTestExternalDir "already-there.pfx"
Set-Content -Path $existingPfx -Value "placeholder"
try {
    Resolve-PfxExportPath -PfxExportPath $existingPfx -ScriptDir $pfxTestBuildDir -OutputFolder $pfxTestOutputFolder | Out-Null
    Assert-Test $false "Existing destination should be rejected"
}
catch {
    Assert-Test ($_.Exception.Message -like "PfxExportPath file already exists*") "Existing destination rejected"
}

# 9b. Missing parent rejected.
$missingParentPfx = Join-Path (Join-Path $pfxTestExternalDir "no-such-dir") "x.pfx"
try {
    Resolve-PfxExportPath -PfxExportPath $missingParentPfx -ScriptDir $pfxTestBuildDir -OutputFolder $pfxTestOutputFolder | Out-Null
    Assert-Test $false "Missing parent should be rejected"
}
catch {
    Assert-Test ($_.Exception.Message -like "PfxExportPath parent directory does not exist*") "Missing parent rejected"
}

# 9c. Destination under a cleanup root rejected (before any cleanup runs).
$underOutputPfx = Join-Path $pfxTestOutDir "inside.pfx"
try {
    Resolve-PfxExportPath -PfxExportPath $underOutputPfx -ScriptDir $pfxTestBuildDir -OutputFolder $pfxTestOutputFolder | Out-Null
    Assert-Test $false "Destination under OutputFolder should be rejected"
}
catch {
    Assert-Test ($_.Exception.Message -like "*is inside a directory that is deleted/recreated each run*") "Destination under cleanup root rejected"
}

# 9d. Valid external destination accepted.
$validExternalPfx = Join-Path $pfxTestExternalDir "ok.pfx"
try {
    $resolved = Resolve-PfxExportPath -PfxExportPath $validExternalPfx -ScriptDir $pfxTestBuildDir -OutputFolder $pfxTestOutputFolder
    Assert-Test ($resolved -eq [System.IO.Path]::GetFullPath($validExternalPfx)) "Valid external destination accepted and resolved"
}
catch {
    Assert-Test $false "Valid external destination should be accepted: $($_.Exception.Message)"
}

# 9e. Omitted parameter preserves the default destination.
$defaultResolved = Resolve-PfxExportPath -PfxExportPath $null -ScriptDir $pfxTestBuildDir -OutputFolder $pfxTestOutputFolder
$expectedDefault = Join-Path $pfxTestOutDir "testcert.pfx"
Assert-Test ($defaultResolved -eq $expectedDefault) "Omitted parameter preserves default destination (OutputFolder\testcert.pfx)"

# ============================================================
# CLEANUP
# ============================================================
Remove-Item -Recurse -Force $testRoot -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "=== VALIDATION SUMMARY ==="
Write-Host "Passed: $script:passed"
Write-Host "Failed: $script:failed"
Write-Host ""

# Integration limitations
Write-Host "=== INTEGRATION-ONLY LIMITATIONS ==="
Write-Host "1. Actual Create-TestMsix.ps1 invocation (dotnet publish, makeappx, signtool, cert, network)"
Write-Host "2. Real certificate store access (Cert:\CurrentUser\My with private key)"
Write-Host "3. Real PFX export & signing (private key, password, signtool.exe, network timestamp)"
Write-Host "4. Real MSIX creation & ZIP reading (full packaging pipeline output)"
Write-Host "5. NTAccount.Translate identity resolution in all environments (tested via injection only)"
Write-Host "6. Script exit-code contract (undocumented; relies on implicit exit 0 / explicit exit 1)"
Write-Host "7. signtool child-process plaintext exposure (inherent to current script)"
Write-Host "8. Binary hash stability across builds"
Write-Host "9. Temp extraction cleanup on host crash/process kill"