@echo off
chcp 65001 >nul
setlocal
set "SCRIPT_DIR=%~dp0"
set "PS_SCRIPT=%SCRIPT_DIR%uninstall_guard.ps1"

net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting Administrator privileges via UAC...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath 'powershell.exe' -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File \"%PS_SCRIPT%\" -Pause' -Verb RunAs -Wait"
    exit /b %errorlevel%
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%PS_SCRIPT%" -Pause
