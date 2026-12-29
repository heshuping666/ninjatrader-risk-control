param(
    [string]$BlockStartBeijingTime = "06:00",
    [string]$UnlockBeijingTime = "14:30",
    [switch]$ResetConfig,
    [switch]$Pause
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "This installer requires Administrator privileges. Please double-click install_guard.bat or run PowerShell as Administrator."
    exit 1
}

$serviceName = "NinjaTraderLaunchGuard"
$installDir = "C:\ProgramData\NinjaTraderLaunchGuard"
$repoRoot = Split-Path -Parent $PSScriptRoot
$buildOutDir = Join-Path $repoRoot "build\launch-guard"

Write-Output "Step 1/5: Building Launch Guard binaries and running tests..."
& (Join-Path $PSScriptRoot "build_guard.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Output "Step 2/5: Stopping existing service (if any)..."
$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existing) {
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }
    sc.exe delete $serviceName | Out-Null
    Start-Sleep -Seconds 1
}

Write-Output "Step 3/5: Copying binaries to $installDir ..."
if (-not (Test-Path $installDir)) {
    New-Item -ItemType Directory -Path $installDir | Out-Null
}
Copy-Item -Path (Join-Path $buildOutDir "NinjaTraderGuardService.exe") -Destination (Join-Path $installDir "NinjaTraderGuardService.exe") -Force
Copy-Item -Path (Join-Path $buildOutDir "NinjaTraderBlockNotice.exe") -Destination (Join-Path $installDir "NinjaTraderBlockNotice.exe") -Force

$configPath = Join-Path $installDir "guard_config.json"
if ($ResetConfig -or -not (Test-Path $configPath)) {
    $configJson = @"
{
  "Enabled": true,
  "BlockStartBeijingTime": "$BlockStartBeijingTime",
  "UnlockBeijingTime": "$UnlockBeijingTime",
  "CheckIntervalMs": 3000,
  "NtpRefreshMinutes": 10,
  "NtpTimeoutMs": 2000,
  "EnableIfeoBlock": true,
  "EnableProcessKill": true,
  "TargetExecutables": ["NinjaTrader.exe"],
  "NtpServers": ["ntp.aliyun.com", "ntp.tencent.com", "cn.pool.ntp.org", "ntp1.aliyun.com", "time.cloudflare.com", "time.windows.com"]
}
"@
    [System.IO.File]::WriteAllText($configPath, $configJson, (New-Object System.Text.UTF8Encoding($false)))
    Write-Output "Created config: $configPath ($BlockStartBeijingTime - $UnlockBeijingTime BJT)"
} else {
    Write-Output "Preserved existing config: $configPath"
}

Write-Output "Step 4/5: Installing and starting Windows Service '$serviceName'..."
$serviceBinPath = Join-Path $installDir "NinjaTraderGuardService.exe"
$displayName = "NinjaTrader Launch Guard ($BlockStartBeijingTime-$UnlockBeijingTime BJT)"
sc.exe create $serviceName binPath= "`"$serviceBinPath`"" start= auto DisplayName= "$displayName" | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "Failed to create Windows service '$serviceName' (exit $LASTEXITCODE)."
}

sc.exe description $serviceName "Blocks opening or running NinjaTrader.exe during the configured Beijing Time window using IFEO interception, process enforcement, and NTP-verified monotonic time." | Out-Null
sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

Start-Service -Name $serviceName -ErrorAction Stop
Start-Sleep -Seconds 2

$svc = Get-Service -Name $serviceName -ErrorAction Stop
Write-Output ("Service status: " + $svc.Status + " (StartType: " + $svc.StartType + ")")
if ($svc.Status -ne "Running") {
    throw "Service '$serviceName' failed to reach Running state (current: $($svc.Status))."
}

Write-Output "Step 5/5: Verifying live status..."
& $serviceBinPath --status
Write-Output ""
Write-Output "Installation complete! NinjaTrader Launch Guard is now active."
if ($Pause) {
    Write-Output ""
    Read-Host "Press Enter to close this window" | Out-Null
}
