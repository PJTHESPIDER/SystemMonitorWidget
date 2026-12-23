<#
.SYNOPSIS
    Isolated validation of Invoke-AndCheckExitCode wiring.
    Uses harmless stand-in scripts. No Create-TestMsix.ps1, no real password.
#>

. "$PSScriptRoot\Shared-PackagingHelpers.ps1"

$testRoot = Join-Path $env:TEMP "WiringTest_$(New-Guid)"
New-Item -ItemType Directory -Path $testRoot | Out-Null

$passed = 0
$failed = 0

function Assert-Test($condition, $message) {
    if ($condition) { Write-Host "  PASS: $message"; $script:passed++ }
    else { Write-Host "  FAIL: $message"; $script:failed++ }
}

# Stand-in scripts
$successScript = Join-Path $testRoot "success.ps1"
@'
Write-Host "Packaging simulation started..."
Write-Host "Arguments received: $($args.Count)"
exit 0
'@ | Set-Content $successScript

$explicitNonzeroScript = Join-Path $testRoot "nonzero.ps1"
"exit 42" | Set-Content $explicitNonzeroScript

$throwScript = Join-Path $testRoot "throw.ps1"
"throw 'Simulated packaging failure'" | Set-Content $throwScript

Write-Host "=== WIRING VALIDATION ==="

# Test 1: Successful completion with argument forwarding
Write-Host ""
Write-Host "Test 1: Successful completion with args"
$securePwd = ConvertTo-SecureString "dummy" -AsPlainText -Force
$result = Invoke-AndCheckExitCode -ScriptBlock {
    & $successScript -ProjectRelativePath "test.csproj" -CertPassword $securePwd -OutputFolder "out"
}
Assert-Test ($result.Success -and $result.ExitCode -eq 0) "Success + args forwarded -> Success=True, ExitCode=0"

# Test 2: Explicit nonzero exit
Write-Host ""
Write-Host "Test 2: Explicit nonzero exit"
$result = Invoke-AndCheckExitCode -ScriptBlock { & $explicitNonzeroScript }
Assert-Test (-not $result.Success -and $result.ExitCode -eq 42) "exit 42 -> Success=False, ExitCode=42"

# Test 3: Terminating exception
Write-Host ""
Write-Host "Test 3: Terminating exception"
$result = Invoke-AndCheckExitCode -ScriptBlock { & $throwScript }
Assert-Test (-not $result.Success -and $result.Error -like "*Simulated packaging failure*") "throw -> Success=False, error preserved"

# Cleanup
Remove-Item -Recurse -Force $testRoot -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "=== WIRING VALIDATION SUMMARY ==="
Write-Host "Passed: $passed"
Write-Host "Failed: $failed"
exit $failed