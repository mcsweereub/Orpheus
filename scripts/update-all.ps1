<#
.SYNOPSIS
    Brings Orpheus and every project beside it up to date from GitHub, in one go.

.DESCRIPTION
    Finds the git folders in C:\Code and C:\Code\PersonalApps (wherever this copy of Orpheus is), fetches them
    all at once and moves each one forward. It only ever fast-forwards: a folder with its own commits, on
    another branch, or with edits the update would overwrite is left exactly as it was and listed at the end.
    Modules whose page is built with npm get it rebuilt when its files are newer than the built copy, so code you
    pulled by hand earlier counts too.
    Then it reinstalls Orpheus if it has changed, or restarts it if only modules have.
    Projects that use other programs (The Informant's browser, say) install any that are missing or out of step.
    Night Shift installs its own update once its folder has moved on.

.EXAMPLE
    ./scripts/update-all.ps1              # update everything (or double-click update-all.cmd)
    ./scripts/update-all.ps1 -PullOnly    # only get the new code: don't install or restart anything
#>
param(
    [string]$Root = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [switch]$PullOnly
)
$ErrorActionPreference = 'Continue' # git writes ordinary messages to stderr
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'Git is not installed: winget install Git.Git' }

$apps = Join-Path $Root 'PersonalApps'
$repos = @(@($Root, $apps) | Where-Object { Test-Path $_ } | ForEach-Object { Get-ChildItem $_ -Directory } |
    Where-Object { Test-Path (Join-Path $_.FullName '.git') })
if (-not $repos) { throw "No git folders found in $Root." }

function Invoke-Git([string]$dir) { & git -c 'safe.directory=*' -C $dir @args 2>$null }

Write-Host "Checking GitHub for $($repos.Count) projects..." -ForegroundColor Cyan
$fetches = foreach ($r in $repos) {
    $p = Start-Process git -ArgumentList "-c safe.directory=* -C `"$($r.FullName)`" fetch --quiet origin" -PassThru -WindowStyle Hidden
    $null = $p.Handle # or Windows PowerShell forgets the exit code
    [pscustomobject]@{ Name = $r.Name; Dir = $r.FullName; Fetch = $p }
}

$updated = @(); $left = @()
foreach ($f in $fetches) {
    if (-not $f.Fetch.WaitForExit(120000)) { $f.Fetch.Kill(); $left += "$($f.Name): GitHub took too long to answer"; continue }
    if ($f.Fetch.ExitCode -ne 0) { $left += "$($f.Name): couldn't fetch it (offline, or not signed in to GitHub?)"; continue }
    $branch = Invoke-Git $f.Dir branch --show-current
    if ($branch -notin 'main', 'master') { $left += "$($f.Name): it's on the branch '$branch', not main"; continue }
    $before = Invoke-Git $f.Dir rev-parse HEAD
    $behind = Invoke-Git $f.Dir rev-list --count "HEAD..origin/$branch"
    if ($LASTEXITCODE -ne 0) { $left += "$($f.Name): GitHub has no '$branch' branch for it"; continue }
    if ([int]$behind -eq 0) { Write-Host "  $($f.Name): up to date"; continue }
    Invoke-Git $f.Dir merge --ff-only --quiet "origin/$branch" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        $ahead = Invoke-Git $f.Dir rev-list --count "origin/$branch..HEAD"
        $left += if ([int]$ahead) { "$($f.Name): this PC has $ahead commit(s) that aren't on GitHub, and GitHub has $behind new" }
                 else { "$($f.Name): files you've changed here would be overwritten" }
        continue
    }
    $updated += $f
    Write-Host "  $($f.Name): updated ($behind new)" -ForegroundColor Green
}

# GitHub holds a page's source, not the built copy that Orpheus shows.
function Test-StalePage([string]$ui) {
    $built = Get-Item (Join-Path $ui 'dist\index.html') -ErrorAction SilentlyContinue
    if (-not $built) { return $true }
    $files = @(Get-ChildItem $ui -File) + @('src', 'public' | ForEach-Object { Join-Path $ui $_ } | Where-Object { Test-Path $_ } | ForEach-Object { Get-ChildItem $_ -Recurse -File })
    return [bool]($files | Where-Object { $_.LastWriteTime -gt $built.LastWriteTime })
}
$rebuilt = @()
if (-not $PullOnly) {
    foreach ($r in $repos) {
        $ui = Join-Path $r.FullName 'ui'
        if (-not (Test-Path (Join-Path $ui 'package.json')) -or -not (Test-StalePage $ui)) { continue }
        if (-not (Get-Command npm.cmd -ErrorAction SilentlyContinue)) { $left += "$($r.Name): its page needs rebuilding, which needs Node.js (winget install OpenJS.NodeJS.LTS)"; continue }
        Write-Host "  $($r.Name): rebuilding its page..." -ForegroundColor Cyan
        Push-Location $ui
        try {
            $lock = Get-Item 'package-lock.json' -ErrorAction SilentlyContinue
            $have = Get-Item 'node_modules\.package-lock.json' -ErrorAction SilentlyContinue
            $out = @(); $ok = $true
            if (-not $have -or ($lock -and $lock.LastWriteTime -gt $have.LastWriteTime)) {
                $out = & npm.cmd $(if ($lock) { 'ci' } else { 'install' }) --no-audit --no-fund 2>&1; $ok = $LASTEXITCODE -eq 0
            }
            if ($ok) { $out = & npm.cmd run build 2>&1; $ok = $LASTEXITCODE -eq 0 }
            if ($ok) { $rebuilt += $r.Name }
            else { $left += "$($r.Name): its page didn't build, so it shows the old one. $(($out | Select-Object -Last 3) -join ' ')" }
        }
        finally { Pop-Location }
    }
}

if (-not $PullOnly) {
    # install.ps1 notes the commit it installed, so an update pulled by hand earlier is installed too.
    $orpheus = Split-Path -Parent $PSScriptRoot
    $stamp = Join-Path $env:LOCALAPPDATA 'Orpheus\installed-commit.txt'
    $installed = if (Test-Path $stamp) { (Get-Content $stamp -TotalCount 1) } else { '' }
    $modules = @($updated | Where-Object { (Split-Path -Parent $_.Dir) -eq $apps -and $_.Name -ne 'NightShift' })
    if ($installed -ne (Invoke-Git $orpheus rev-parse HEAD)) {
        & (Join-Path $PSScriptRoot 'install.ps1')
    }
    elseif (($modules -or $rebuilt) -and ($running = @(Get-Process Orpheus -ErrorAction SilentlyContinue))) {
        Write-Host 'Restarting Orpheus so the modules pick up their new versions...' -ForegroundColor Cyan
        $exe = $running[0].Path
        $running | ForEach-Object { $_.CloseMainWindow() | Out-Null }
        if (@($running | Where-Object { -not $_.WaitForExit(15000) })) { $left += "Orpheus: it didn't close, so close and reopen it yourself" }
        else { Start-Process $exe }
    }
}

# Last, once a restarted Orpheus has let go of the old packages. Which projects: 'setup' in setup/workspace.json.
if (-not $PullOnly -and (Get-Command uv -ErrorAction SilentlyContinue)) {
    $workspace = Get-Content (Join-Path (Split-Path -Parent $PSScriptRoot) 'setup\workspace.json') -Raw | ConvertFrom-Json
    foreach ($p in $workspace.projects | Where-Object { $_.setup }) {
        $dir = Join-Path $Root $p.path
        if (-not (Test-Path $dir)) { continue }
        Write-Host "  $($p.name): checking the other programs it uses..." -ForegroundColor Cyan
        $command = @($p.setup)
        Push-Location $dir
        try { $out = @(& uv run -q @command 2>&1); if ($LASTEXITCODE -ne 0) { $left += "$($p.name): " + ((($out | Select-String 'missing|error') | Select-Object -First 3) -join '; ') } }
        finally { Pop-Location }
    }
}

Write-Host ''
Write-Host "$($updated.Count) updated, $($repos.Count - $updated.Count) unchanged.$(if ($rebuilt) { " Pages rebuilt: $($rebuilt -join ', ')." })" -ForegroundColor Green
if ($left) { Write-Host 'Left alone:' -ForegroundColor Yellow; $left | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow } }
