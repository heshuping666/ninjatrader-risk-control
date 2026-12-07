$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$candidateBins = @(
    "C:\Program Files\NinjaTrader 8\bin",
    "D:\NinjaTrader 8\bin",
    "C:\Program Files (x86)\NinjaTrader 8\bin"
)
$ntBin = $candidateBins | Where-Object { Test-Path (Join-Path $_ "NinjaTrader.Core.dll") } | Select-Object -First 1
if (-not $ntBin) {
    throw "NinjaTrader 8 bin directory not found in: $($candidateBins -join ', ')"
}
$ntCore = Join-Path $ntBin "NinjaTrader.Core.dll"
$ntGui = Join-Path $ntBin "NinjaTrader.Gui.dll"

if (-not (Test-Path $ntCore)) { throw "Missing $ntCore" }
if (-not (Test-Path $ntGui)) { throw "Missing $ntGui" }

$wpfDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
$buildDir = Join-Path $PSScriptRoot "build"
if (-not (Test-Path $buildDir)) {
    New-Item -ItemType Directory -Path $buildDir | Out-Null
}

$outDll = Join-Path $buildDir "NinjaTraderRiskControl.Verify.dll"
$csFiles = Get-ChildItem -Path (Join-Path $PSScriptRoot "src") -Filter "*.cs" -Recurse | ForEach-Object { $_.FullName }

$args = @(
    "/nologo",
    "/utf8output",
    "/target:library",
    "/platform:x64",
    "/optimize+",
    "/out:$outDll",
    "/r:$ntCore",
    "/r:$ntGui",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Xml.dll",
    "/r:System.Xml.Linq.dll",
    "/r:System.Web.Extensions.dll",
    "/r:System.Xaml.dll",
    "/r:$(Join-Path $wpfDir 'WindowsBase.dll')",
    "/r:$(Join-Path $wpfDir 'PresentationCore.dll')",
    "/r:$(Join-Path $wpfDir 'PresentationFramework.dll')"
) + $csFiles

Write-Output "Compiling $($csFiles.Count) C# files against NinjaTrader 8 DLLs..."
& $csc @args
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
Write-Output "Build verification succeeded: $outDll"
