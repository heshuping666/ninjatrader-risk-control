param(
    [switch]$PurgeData,
    [switch]$Pause
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "This uninstaller requires Administrator privileges. Please double-click uninstall_guard.bat or run PowerShell as Administrator."
    exit 1
}

$serviceName = "NinjaTraderLaunchGuard"
$installDir = "C:\ProgramData\NinjaTraderLaunchGuard"
$serviceBinPath = Join-Path $installDir "NinjaTraderGuardService.exe"

Write-Output "Step 1/3: Stopping and removing service '$serviceName'..."
$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existing) {
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }
    sc.exe delete $serviceName | Out-Null
    Write-Output "Removed service '$serviceName'."
} else {
    Write-Output "Service '$serviceName' is not installed."
}

Write-Output "Step 2/3: Removing IFEO launch block entries..."
if (Test-Path $serviceBinPath) {
    & $serviceBinPath --clear-ifeo
}

$ifeoPaths = @(
    "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\NinjaTrader.exe",
    "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\NinjaTrader.exe"
)
foreach ($regPath in $ifeoPaths) {
    if (Test-Path $regPath) {
        $prop = Get-ItemProperty -Path $regPath -Name "Debugger" -ErrorAction SilentlyContinue
        if ($prop) {
            Remove-ItemProperty -Path $regPath -Name "Debugger" -ErrorAction SilentlyContinue
            Write-Output "Cleared Debugger value at $regPath"
        }
    }
}

Write-Output "Step 3/3: Cleanup..."
if ($PurgeData -and (Test-Path $installDir)) {
    Remove-Item -Path $installDir -Recurse -Force
    Write-Output "Removed $installDir"
} else {
    Write-Output "Kept config and logs in $installDir (pass -PurgeData to delete)."
}

Write-Output "Uninstall complete. NinjaTrader can now be launched normally."
if ($Pause) {
    Write-Output ""
    Read-Host "Press Enter to close this window" | Out-Null
}
