$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$buildDir = Join-Path $PSScriptRoot "build"
if (-not (Test-Path $buildDir)) {
    New-Item -ItemType Directory -Path $buildDir | Out-Null
}

$testExe = Join-Path $buildDir "RiskControlTests.exe"
$sources = @(
    (Join-Path $PSScriptRoot "src\Core\DailyActivityStore.cs"),
    (Join-Path $PSScriptRoot "src\Core\DailyLossPolicy.cs"),
    (Join-Path $PSScriptRoot "src\Core\OrderConfirmationPolicy.cs"),
    (Join-Path $PSScriptRoot "src\Core\StopLossAdjustmentPolicy.cs"),
    (Join-Path $PSScriptRoot "src\Core\RiskConfig.cs"),
    (Join-Path $PSScriptRoot "src\Core\TradingSessionPolicy.cs"),
    (Join-Path $PSScriptRoot "src\Core\PreTradeGateEvaluator.cs"),
    (Join-Path $PSScriptRoot "src\Core\RiskEvaluationContext.cs"),
    (Join-Path $PSScriptRoot "src\Core\RiskLogger.cs"),
    (Join-Path $PSScriptRoot "src\Rules\IRiskRule.cs"),
    (Join-Path $PSScriptRoot "src\Rules\DailyLossLimitRule.cs"),
    (Join-Path $PSScriptRoot "src\Rules\MaxPositionSizeRule.cs"),
    (Join-Path $PSScriptRoot "src\Rules\TradeCooldownRule.cs"),
    (Join-Path $PSScriptRoot "src\Rules\TradingSessionRule.cs"),
    (Join-Path $PSScriptRoot "tests\RiskControlTests.cs")
)

$args = @(
    "/nologo",
    "/utf8output",
    "/target:exe",
    "/platform:x64",
    "/out:$testExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Web.Extensions.dll"
) + $sources

& $csc @args
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

& $testExe
exit $LASTEXITCODE
