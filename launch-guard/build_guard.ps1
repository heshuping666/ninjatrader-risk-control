$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $repoRoot "build\launch-guard"
if (-not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir | Out-Null
}

$coreSources = @(
    (Join-Path $PSScriptRoot "Core\GuardConfig.cs"),
    (Join-Path $PSScriptRoot "Core\LaunchGuardSchedule.cs"),
    (Join-Path $PSScriptRoot "Core\TrustedClock.cs"),
    (Join-Path $PSScriptRoot "Core\IfeoManager.cs"),
    (Join-Path $PSScriptRoot "Core\ProcessEnforcer.cs"),
    (Join-Path $PSScriptRoot "Core\GuardLogger.cs")
)

$serviceExe = Join-Path $outDir "NinjaTraderGuardService.exe"
$noticeExe = Join-Path $outDir "NinjaTraderBlockNotice.exe"
$testExe = Join-Path $outDir "LaunchGuardTests.exe"

Write-Output "Building NinjaTraderGuardService.exe..."
& $csc /nologo /utf8output /target:exe /platform:x64 /optimize+ "/out:$serviceExe" `
    /r:System.dll /r:System.Core.dll /r:System.ServiceProcess.dll /r:System.Web.Extensions.dll `
    @coreSources (Join-Path $PSScriptRoot "Service\GuardServiceProgram.cs")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Output "Building NinjaTraderBlockNotice.exe..."
& $csc /nologo /utf8output /target:winexe /platform:x64 /optimize+ "/out:$noticeExe" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
    (Join-Path $PSScriptRoot "Core\GuardConfig.cs") `
    (Join-Path $PSScriptRoot "Core\LaunchGuardSchedule.cs") `
    (Join-Path $PSScriptRoot "Core\TrustedClock.cs") `
    (Join-Path $PSScriptRoot "BlockNotice\BlockNoticeProgram.cs")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Output "Building and running LaunchGuardTests.exe..."
& $csc /nologo /utf8output /target:exe /platform:x64 "/out:$testExe" `
    /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll `
    (Join-Path $PSScriptRoot "Core\GuardConfig.cs") `
    (Join-Path $PSScriptRoot "Core\LaunchGuardSchedule.cs") `
    (Join-Path $PSScriptRoot "Core\TrustedClock.cs") `
    (Join-Path $PSScriptRoot "Tests\LaunchGuardTests.cs")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $testExe
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Output "Build succeeded:"
Write-Output "  Service : $serviceExe"
Write-Output "  Notice  : $noticeExe"
