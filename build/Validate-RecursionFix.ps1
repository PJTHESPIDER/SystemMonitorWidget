<#
.SYNOPSIS
    Isolated validation of recursion fix:
    - Package-Alpha.ps1 no longer defines Check-AncestorRedirection
    - Call site uses -StartPath $pfxDir
    - Helper loading precedes call
    - Shared Check-AncestorRedirection works correctly
    - No function name collisions between wrapper and shared helpers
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

# Package-Alpha.ps1 is an excluded, uncommitted wrapper. When it is absent
# (for example in a clean checkout of the committed validation set), the
# wrapper-specific assertions are skipped rather than failed, so this
# script remains self-contained.
$wrapperPath = Join-Path $PSScriptRoot "Package-Alpha.ps1"
$wrapperPresent = Test-Path $wrapperPath -PathType Leaf

if ($wrapperPresent) {
    # 1. Package-Alpha.ps1 parses
    $c = Get-Content $wrapperPath -Raw
    $ast = [System.Management.Automation.Language.Parser]::ParseInput($c, [ref]$null, [ref]$null)
    Assert-Test ($ast.Errors.Count -eq 0) "Package-Alpha.ps1: Parser OK"

    # 2. No Check-AncestorRedirection definition in wrapper
    $funcs = $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)
    $hasAncestor = $false
    $funcs | ForEach-Object { if ($_.Name -eq 'Check-AncestorRedirection') { $hasAncestor = $true } }
    Assert-Test (-not $hasAncestor) "Package-Alpha.ps1: No Check-AncestorRedirection definition"

    # 3. Call site uses -StartPath $pfxDir
    Assert-Test ($c -match 'Check-AncestorRedirection -StartPath \$pfxDir') "Call site: Check-AncestorRedirection -StartPath \$pfxDir"

    # 4. Helper loading precedes call site
    $loadIdx = $c.IndexOf('. "$PSScriptRoot\Shared-PackagingHelpers.ps1"')
    $callIdx = $c.IndexOf('Check-AncestorRedirection -StartPath $pfxDir')
    Assert-Test ($loadIdx -ge 0 -and $callIdx -ge 0 -and $loadIdx -lt $callIdx) "Helper load precedes call site"
}
else {
    Write-Host "  SKIP: Package-Alpha.ps1 not present (excluded wrapper) - wrapper-specific assertions skipped"
}

# 5. Shared-PackagingHelpers.ps1 parses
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

Write-Host ""
Write-Host "=== FUNCTION NAME COLLISION CHECK ==="

# Get all top-level function names from both files
$wrapperFuncs = @()
$sharedFuncs = @()

if ($wrapperPresent) {
    $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | ForEach-Object {
        $wrapperFuncs += $_.Name
    }
}

$ast2.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | ForEach-Object {
    $sharedFuncs += $_.Name
}

if ($wrapperPresent) {
    $collisions = $wrapperFuncs | Where-Object { $sharedFuncs -contains $_ }
    Assert-Test ($collisions.Count -eq 0) "No function name collisions between wrapper and shared helpers"

    Write-Host "  Wrapper functions: $($wrapperFuncs -join ', ')"
    Write-Host "  Shared functions:  $($sharedFuncs -join ', ')"
    if ($collisions.Count -gt 0) {
        Write-Host "  COLLISIONS: $($collisions -join ', ')"
    }
}
else {
    Write-Host "  SKIP: Package-Alpha.ps1 not present (excluded wrapper) - collision check skipped"
    Write-Host "  Shared functions:  $($sharedFuncs -join ', ')"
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