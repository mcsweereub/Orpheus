<#
.SYNOPSIS
    Builds Orpheus and installs it for the current user, with a Start Menu entry.

.EXAMPLE
    ./scripts/install.ps1              # install C:\Code\Orpheus.exe and launch it
    ./scripts/install.ps1 -Desktop     # also add a desktop shortcut
    ./scripts/install.ps1 -NoLaunch    # don't start Orpheus afterwards
#>
param(
    [string]$InstallDir = 'C:\Code',
    [switch]$Desktop,
    [switch]$NoLaunch
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\src\Orpheus\Orpheus.csproj'

# The voice engine needs Rust. Built first, while a running copy can stay open. Without it, Orpheus still builds and uses the Windows voice (or the engine built last time).
if (Get-Command cargo -ErrorAction SilentlyContinue) {
    Write-Host "Building the voice engine (a few minutes the first time)..." -ForegroundColor Cyan
    try { & (Join-Path $PSScriptRoot 'build-voice.ps1') } catch { Write-Warning "$_ Carrying on without it." }
} else { Write-Host "Rust isn't installed, so the voice engine isn't rebuilt." }

# Close a running copy so its files can be replaced (settings are saved on exit).
# MyHub is the app's old name: close that too, so its settings folder can move to Orpheus.
Get-Process Orpheus, MyHub -ErrorAction SilentlyContinue | ForEach-Object {
    $_.CloseMainWindow() | Out-Null
    if (-not $_.WaitForExit(5000)) { $_.Kill() }
}

Write-Host "Building Orpheus..." -ForegroundColor Cyan
# Publish to a staging folder first, then copy only Orpheus.exe, so nothing else lands in $InstallDir.
$staging = Join-Path $env:TEMP "Orpheus-publish-$PID"
dotnet publish $project -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=none -o $staging --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

New-Item -ItemType Directory -Force $InstallDir | Out-Null
$exe = Join-Path $InstallDir 'Orpheus.exe'
Copy-Item (Join-Path $staging 'Orpheus.exe') $exe -Force
Remove-Item -Recurse -Force $staging

# update-all.ps1 compares this with the project's commit to know whether Orpheus needs installing again.
$data = Join-Path $env:LOCALAPPDATA 'Orpheus'
New-Item -ItemType Directory -Force $data | Out-Null
try { git -c safe.directory=* -C (Join-Path $PSScriptRoot '..') rev-parse HEAD | Set-Content (Join-Path $data 'installed-commit.txt') } catch { }

# Clean up the old install location from earlier versions of this script.
$old = Join-Path $env:LOCALAPPDATA 'Programs\MyHub'
if ((Test-Path $old) -and ((Resolve-Path $old).Path -ne (Resolve-Path $InstallDir).Path)) { Remove-Item -Recurse -Force $old }

$shell = New-Object -ComObject WScript.Shell
function New-Shortcut([string]$path) {
    $lnk = $shell.CreateShortcut($path)
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $InstallDir
    $lnk.IconLocation = "$exe,0"
    $lnk.Description = 'Orpheus - your apps, modules, notes and Claude in one place'
    $lnk.Save()
}

$programs = [Environment]::GetFolderPath('Programs')
$desktopDir = [Environment]::GetFolderPath('DesktopDirectory')
$startupDir = [Environment]::GetFolderPath('Startup')

# Replace the shortcuts and the exe left by MyHub (the old name). Only MyHub.exe itself is removed, never the folder.
$hadDesktop = Test-Path (Join-Path $desktopDir 'MyHub.lnk')
$hadStartup = Test-Path (Join-Path $startupDir 'MyHub.lnk')
foreach ($l in @((Join-Path $programs 'MyHub.lnk'), (Join-Path $desktopDir 'MyHub.lnk'), (Join-Path $startupDir 'MyHub.lnk'))) {
    if (Test-Path $l) { Remove-Item $l }
}
$oldExe = Join-Path $InstallDir 'MyHub.exe'
if (Test-Path $oldExe) { Remove-Item -Force $oldExe; Write-Host "Removed the old $oldExe" }

New-Shortcut (Join-Path $programs 'Orpheus.lnk')
if ($Desktop -or $hadDesktop) { New-Shortcut (Join-Path $desktopDir 'Orpheus.lnk') }

# If "start with Windows" was on (from a dev build, or under the old name), point it at the installed copy.
$startup = Join-Path $startupDir 'Orpheus.lnk'
if ((Test-Path $startup) -or $hadStartup) {
    New-Shortcut $startup
    $l = $shell.CreateShortcut($startup); $l.Arguments = '--minimized'; $l.Save()
}

Write-Host "Installed to $InstallDir" -ForegroundColor Green
Write-Host "Orpheus is in your Start Menu. Press Ctrl+Alt+H any time to bring it to the front."
if (-not $NoLaunch) { Start-Process $exe }
