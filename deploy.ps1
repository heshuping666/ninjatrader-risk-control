$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$ntCustomAddOns = Join-Path $env:USERPROFILE "Documents\NinjaTrader 8\bin\Custom\AddOns"
if (-not (Test-Path $ntCustomAddOns)) {
    throw "未找到 NinjaTrader 8 AddOns 目录: $ntCustomAddOns"
}

$targetDir = Join-Path $ntCustomAddOns "RiskControl"
$sourceDir = Join-Path $PSScriptRoot "src"

if (Test-Path $targetDir) {
    Remove-Item -Path $targetDir -Recurse -Force
}
New-Item -ItemType Directory -Path $targetDir | Out-Null

$files = Get-ChildItem -Path $sourceDir -Filter "*.cs" -Recurse
foreach ($file in $files) {
    $relativePath = $file.FullName.Substring($sourceDir.Length).TrimStart('\', '/')
    $destPath = Join-Path $targetDir $relativePath
    $destParent = Split-Path -Path $destPath -Parent
    if (-not (Test-Path $destParent)) {
        New-Item -ItemType Directory -Path $destParent | Out-Null
    }
    Copy-Item -Path $file.FullName -Destination $destPath -Force
}

Write-Output "已同步 $($files.Count) 个源码文件到: $targetDir"
Write-Output ""
Write-Output "下一步操作："
Write-Output "1. 在 NinjaTrader 8 Control Center 中打开：New -> NinjaScript Editor"
Write-Output "2. 按 F5（或右键 AddOns -> Compile）完成编译"
Write-Output "3. 编译成功后插件会自动在后台运行，可在 Control Center -> New -> Risk Control 打开监控面板"
