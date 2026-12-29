$ErrorActionPreference = "SilentlyContinue"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$serviceName = "NinjaTraderLaunchGuard"
$installDir = "C:\ProgramData\NinjaTraderLaunchGuard"
$serviceBinPath = Join-Path $installDir "NinjaTraderGuardService.exe"
$fallbackBinPath = Join-Path (Split-Path -Parent $PSScriptRoot) "build\launch-guard\NinjaTraderGuardService.exe"

Write-Output "=== Windows Service ==="
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    Write-Output ("Name: {0} | Status: {1} | StartType: {2}" -f $svc.Name, $svc.Status, $svc.StartType)
} else {
    Write-Output "Service '$serviceName' is NOT installed yet."
}

Write-Output ""
if (Test-Path $serviceBinPath) {
    & $serviceBinPath --status
} elseif (Test-Path $fallbackBinPath) {
    & $fallbackBinPath --status
} else {
    Write-Output "Binaries not built yet. Run launch-guard\build_guard.ps1 first."
}

$logDir = Join-Path $installDir "logs"
if (Test-Path $logDir) {
    $latestLog = Get-ChildItem -Path $logDir -Filter "launch_guard_*.log" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($latestLog) {
        Write-Output ""
        Write-Output ("=== Recent Logs ({0}) ===" -f $latestLog.Name)
        Get-Content -Path $latestLog.FullName -Tail 10 -Encoding UTF8
    }
}
