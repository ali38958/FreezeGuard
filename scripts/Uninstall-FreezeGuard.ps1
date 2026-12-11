param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "FreezeGuard"),
    [switch]$KeepData
)

$ErrorActionPreference = "Stop"
$targetExe = Join-Path $InstallDir "FreezeGuard.exe"

# 1. Restore any active modifications first
if (Test-Path $targetExe) {
    Write-Host "[Uninstall] Running --restore..."
    & $targetExe --restore --dir $InstallDir | Out-Null
}

# 2. Stop running FreezeGuard processes
Get-Process -Name "FreezeGuard" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

# 3. Remove HKCU startup entry
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Test-Path $runKey) {
    Remove-ItemProperty -Path $runKey -Name "FreezeGuard" -ErrorAction SilentlyContinue
}

# 4. Remove Start Menu shortcut
$shortcutPath = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\FreezeGuard.lnk"
if (Test-Path $shortcutPath) {
    Remove-Item -Force $shortcutPath
}

# 5. Clean installed files
if ($KeepData) {
    if (Test-Path $targetExe) { Remove-Item -Force $targetExe }
    Write-Host "[Uninstall] Removed FreezeGuard.exe (user config & history preserved in $InstallDir)."
}
elseif (Test-Path $InstallDir) {
    Remove-Item -Recurse -Force $InstallDir
    Write-Host "[Uninstall] Removed $InstallDir cleanly."
}

Write-Host "[Uninstall] FreezeGuard uninstalled."
