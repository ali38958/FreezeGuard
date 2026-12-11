param(
    [string]$SourceExe = (Join-Path $PSScriptRoot "..\publish\FreezeGuard.exe"),
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "FreezeGuard"),
    [switch]$AutoStart,
    [switch]$LaunchNow
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path $SourceExe)) {
    throw "FreezeGuard.exe not found at '$SourceExe'. Publish first using: dotnet publish src\FreezeGuard.App\FreezeGuard.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=embedded -o publish"
}

$targetExe = Join-Path $InstallDir "FreezeGuard.exe"

# Gracefully restore & stop an existing installed instance if running
$existing = Get-Process -Name "FreezeGuard" -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "[Install] Restoring active baseline before replacing FreezeGuard.exe..."
    if (Test-Path $targetExe) {
        & $targetExe --restore --dir $InstallDir | Out-Null
    }
    $existing | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 600
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Force $SourceExe $targetExe

$defaultCfg = Join-Path $PSScriptRoot "..\config.json"
$targetCfg = Join-Path $InstallDir "config.json"
if ((Test-Path $defaultCfg) -and (-not (Test-Path $targetCfg))) {
    Copy-Item $defaultCfg $targetCfg
}

# Create Start Menu Shortcut
$startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$shortcutPath = Join-Path $startMenuDir "FreezeGuard.lnk"
$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($shortcutPath)
$sc.TargetPath = $targetExe
$sc.WorkingDirectory = $InstallDir
$sc.Description = "FreezeGuard — User-Mode Windows Responsiveness Guardian"
$sc.Save()

if ($AutoStart) {
    $runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
    New-Item -Path $runKey -Force | Out-Null
    Set-ItemProperty -Path $runKey -Name "FreezeGuard" -Value "`"$targetExe`" --tray --dir `"$InstallDir`""
    Write-Host "[Install] Enabled Start with Windows (minimized to tray)."
}

Write-Host "[Install] Installed FreezeGuard to: $targetExe"
Write-Host "[Install] Start Menu shortcut:      $shortcutPath"

if ($LaunchNow) {
    Start-Process -FilePath $targetExe -ArgumentList "--dir `"$InstallDir`"" -WorkingDirectory $InstallDir
    Write-Host "[Install] Launched FreezeGuard."
}
