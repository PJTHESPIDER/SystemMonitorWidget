<#
.SYNOPSIS
    Isolated validation of Package-Alpha.ps1 -> Invoke-AndCheckExitCode wiring.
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

# Package-Alpha.ps1 is an excluded, uncommitted wrapper. When it is absent
# (for example in a clean checkout of the committed validation set), the
# wrapper-specific assertions are skipped rather than failed, so this
# script remains self-contained.
$wrapperPath = Join-Path $PSScriptRoot "Package-Alpha.ps1"
$wrapperPresent = Test-Path $wrapperPath -PathType Leaf

# Test 4: Verify Package-Alpha.ps1 parser still OK
Write-Host ""
Write-Host "Test 4: Package-Alpha.ps1 parser check"
if ($wrapperPresent) {
    $content = Get-Content $wrapperPath -Raw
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

# Test 5: Verify Invoke-AndCheckExitCode is called in wrapper
Write-Host ""
Write-Host "Test 5: Wrapper calls shared helper"
if ($wrapperPresent) {
    Assert-Test ($content -match 'Invoke-AndCheckExitCode -ScriptBlock') "Invoke-AndCheckExitCode invoked"
    Assert-Test ($content -match '\$invokeResult = Invoke-AndCheckExitCode') "Result captured"
    Assert-Test ($content -match 'if \(-not \$invokeResult\.Success\)') "Success checked"
    Assert-Test ($content -match 'throw "Packaging script failed') "Error rethrown with detail"
}
else {
    Write-Host "  SKIP: Package-Alpha.ps1 not present (excluded wrapper) - wiring assertions skipped"
}

# Cleanup
Remove-Item -Recurse -Force $testRoot -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "=== WIRING VALIDATION SUMMARY ==="
Write-Host "Passed: $passed"
Write-Host "Failed: $failed"
exit $failed