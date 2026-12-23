<#
.SYNOPSIS
    Isolated validation of the recursion fix:
    - Shared Check-AncestorRedirection works correctly
#>

$testRoot = Join-Path $env:TEMP "RecursionFixTest_$(New-Guid)"
New-Item -ItemType Directory -Path $testRoot | Out-Null

$passed = 0
$failed = 0

function Assert-Test($condition, $message) {
    if ($condition) { Write-Host "  PASS: $message"; $script:passed++ }
    else { Write-Host "  FAIL: $message"; $script:failed++ }
}

Write-Host "=== SOURCE/AST ASSERTIONS ==="

# 1. Shared-PackagingHelpers.ps1 parses
$c2 = Get-Content "$PSScriptRoot\Shared-PackagingHelpers.ps1" -Raw
$ast2 = [System.Management.Automation.Language.Parser]::ParseInput($c2, [ref]$null, [ref]$null)
Assert-Test ($ast2.Errors.Count -eq 0) "Shared-PackagingHelpers.ps1: Parser OK"

Write-Host ""
Write-Host "=== EXECUTED HELPER TESTS (shared Check-AncestorRedirection) ==="

# Load shared helpers
. "$PSScriptRoot\Shared-PackagingHelpers.ps1"

# Test ordinary traversal succeeds
$ordinaryDir = Join-Path $testRoot "ordinary"
New-Item -ItemType Directory -Path $ordinaryDir | Out-Null
$subDir = Join-Path $ordinaryDir "sub"
New-Item -ItemType Directory -Path $subDir | Out-Null

try {
    $result = Check-AncestorRedirection -StartPath $subDir
    Assert-Test ($result -eq $true) "Ordinary tree traversal succeeds"
}
catch {
    Assert-Test $false "Ordinary tree: $($_.Exception.Message)"
}

# Test injected redirection throws (simulated rejection)
$injectedDir = Join-Path $testRoot "injected"
New-Item -ItemType Directory -Path $injectedDir | Out-Null

try {
    Check-AncestorRedirection -StartPath $injectedDir -InjectReparsePointAt $injectedDir
    Assert-Test $false "Injected redirection should throw"
}
catch {
    Assert-Test ($_.Exception.Message -match "Injected reparse point") "Injected redirection throws (SIMULATED rejection, not real junction)"
}

# Test real junction creation (if available, but report as simulated-only)
$junctionTarget = Join-Path $testRoot "junction-target"
New-Item -ItemType Directory -Path $junctionTarget | Out-Null
$junctionLink = Join-Path $testRoot "junction-link"
$junctionCreated = $false
try {
    cmd /c "mklink /J `"$junctionLink`" `"$junctionTarget`"" 2>$null | Out-Null
    if (Test-Path $junctionLink) { $junctionCreated = $true }
}
catch { }

if ($junctionCreated) {
    try {
        Check-AncestorRedirection -StartPath $junctionLink
        Assert-Test $false "Real junction should throw"
    }
    catch {
        Assert-Test $true "Real junction throws"
    }
}
else {
    Write-Host "  SKIP: Real junction creation not available (requires admin) - test marked as SIMULATED only"
}

# Cleanup
Remove-Item -Recurse -Force $testRoot -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "=== VALIDATION SUMMARY ==="
Write-Host "Source/AST assertions passed: $passed (AST phase)"
$fixturePassed = 0
# The executed helper tests are mixed in above; count them separately
# Actually let's just report total
Write-Host "Total passed: $passed"
Write-Host "Total failed: $failed"
exit $failed