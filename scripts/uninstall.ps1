<#
.SYNOPSIS
    Removes Orpheus.exe and its shortcuts. Your settings are kept unless you pass -RemoveSettings.
    Only Orpheus's own file is deleted, never the rest of the install folder (C:\Code by default).
    Anything left from MyHub (the app's old name) is removed the same way.
#>
param(
    [string]$InstallDir = 'C:\Code',
    [switch]$RemoveSettings
)
$ErrorActionPreference = 'Stop'

Get-Process Orpheus, MyHub -ErrorAction SilentlyContinue | ForEach-Object {
    $_.CloseMainWindow() | Out-Null
    if (-not $_.WaitForExit(5000)) { $_.Kill() }
}

foreach ($name in 'Orpheus', 'MyHub') {
    $links = @(
        (Join-Path ([Environment]::GetFolderPath('Programs')) "$name.lnk"),
        (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) "$name.lnk"),
        (Join-Path ([Environment]::GetFolderPath('Startup')) "$name.lnk")
    )
    foreach ($l in $links) { if (Test-Path $l) { Remove-Item $l; Write-Host "Removed $l" } }

    $exe = Join-Path $InstallDir "$name.exe"
    if (Test-Path $exe) { Remove-Item -Force $exe; Write-Host "Removed $exe" }

    $data = Join-Path $env:APPDATA $name
    if ($RemoveSettings -and (Test-Path $data)) { Remove-Item -Recurse -Force $data; Write-Host "Removed $data" }
    elseif (Test-Path $data) { Write-Host "Kept your settings in $data (use -RemoveSettings to delete them)." }
}
