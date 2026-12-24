<#
.SYNOPSIS
    Copies shared/hubcontract.py (the token check, security headers and port rules) into every Python module beside Orpheus.

.DESCRIPTION
    Each module keeps its own copy so it runs without Orpheus. This keeps the copies the same. It changes files only:
    look at each project's changes, run its tests and commit them there.

.EXAMPLE
    ./scripts/sync-contract.ps1          # update every copy
    ./scripts/sync-contract.ps1 -Check   # change nothing; exit code 1 if a copy is different
#>
param(
    [string]$Apps = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'PersonalApps'),
    [switch]$Check
)
$ErrorActionPreference = 'Stop'
$source = [IO.File]::ReadAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'shared\hubcontract.py')).Replace("`r`n", "`n")
$different = 0
foreach ($file in Get-ChildItem (Join-Path $Apps '*\src\*\hubcontract.py'), (Join-Path $Apps '*\src\*\hub\contract.py') -ErrorAction SilentlyContinue) {
    $name = $file.FullName.Substring($Apps.Length + 1)
    if ([IO.File]::ReadAllText($file.FullName).Replace("`r`n", "`n") -ceq $source) { Write-Host "  same       $name"; continue }
    $different++
    if ($Check) { Write-Host "  DIFFERENT  $name" -ForegroundColor Yellow }
    else { [IO.File]::WriteAllText($file.FullName, $source); Write-Host "  updated    $name" -ForegroundColor Green }
}
if ($Check -and $different) { Write-Host "$different out of date: run scripts/sync-contract.ps1"; exit 1 }
