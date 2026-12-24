<#
.SYNOPSIS
  Orpheus Setup: installs Orpheus and its modules on this PC, or checks an existing install.

.DESCRIPTION
  1. Installs the tools the projects need (Git, .NET 10, uv, Node.js) with winget, if missing.
  2. Downloads each project you choose from GitHub into the workspace folder (default C:\Code),
     or updates it if it's already there (only when it has no unsaved changes).
  3. Builds each project, installs the other programs it uses (for The Informant: a browser, Tesseract and
     Claude Code), then installs Orpheus with a Start Menu entry.

  Nothing personal is copied: your settings, data and keys stay on the PC they were made on.
  Orpheus still asks you to approve each module the first time you open it.
  Safe to run again at any time: it updates what's there and fills in what's missing.

.EXAMPLE
  .\setup.ps1                          # choose projects from a list
  .\setup.ps1 -All                     # everything
  .\setup.ps1 -Projects Momentum,Scholar
  .\setup.ps1 -Check                   # report what's installed and what's missing; change nothing
  .\setup.ps1 -All -WithOptional       # also install Ollama and the GitHub CLI
#>
[CmdletBinding()]
param(
    [string]$Root = 'C:\Code',
    [string[]]$Projects,
    [switch]$All,
    [switch]$Check,
    [switch]$WithOptional,
    [switch]$SkipTools,
    [switch]$NoLaunch,
    [string]$ClaudeConfig   # owner only: name of a private repo holding Claude memory/skills, e.g. claude-config
)
$ErrorActionPreference = 'Stop'
$ManifestUrl = 'https://raw.githubusercontent.com/mcsweereub/Orpheus/main/setup/workspace.json'

function Say([string]$Text, [string]$Color = 'Gray') { Write-Host $Text -ForegroundColor $Color }
function Has([string]$Command) { [bool](Get-Command $Command -ErrorAction SilentlyContinue) }
function Test-Tool($Tool) { if ($Tool.path) { Test-Path ([Environment]::ExpandEnvironmentVariables($Tool.path)) } else { Has $Tool.command } }
function Update-Path {
    $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $user    = [Environment]::GetEnvironmentVariable('Path', 'User')
    $env:Path = "$machine;$user"
    # Places installers put programs without (or before) adding them to PATH: winget's portable-app links (uv),
    # and Ollama.
    foreach ($extra in @("$env:USERPROFILE\.local\bin", "$env:USERPROFILE\.cargo\bin", "$env:LOCALAPPDATA\Microsoft\WinGet\Links",
                         "$env:LOCALAPPDATA\Programs\Ollama")) {
        if ((Test-Path $extra) -and ($env:Path -notlike "*$extra*")) { $env:Path += ";$extra" }
    }
}
function Invoke-Setup($Project, [string]$Dir, [switch]$Report) {
    # The project's own command for the other programs it uses. It says what it's doing; true = all there.
    $command = @($Project.setup)
    if ($Report) { $command += '--check' }
    $ErrorActionPreference = 'Continue'
    Push-Location $Dir
    try { & uv run -q @command 2>&1 | ForEach-Object { Say "           $_" DarkGray }; return ($LASTEXITCODE -eq 0) }
    finally { Pop-Location }
}
function Invoke-Step([string]$What, [scriptblock]$Action) {
    # Programs like git and npm write progress to stderr; Windows PowerShell 5.1 would treat that as a
    # terminating error under 'Stop', so judge success by exit code instead.
    $ErrorActionPreference = 'Continue'
    $global:LASTEXITCODE = 0
    try {
        $out = & $Action 2>&1
        if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw (($out | Select-Object -Last 5) -join "`n") }
        return @{ ok = $true }
    } catch {
        return @{ ok = $false; error = "$What failed: $($_.Exception.Message)".Trim() }
    }
}

# ---- Workspace list -------------------------------------------------------------------------
$local = Join-Path $PSScriptRoot 'workspace.json'
if ($PSScriptRoot -and (Test-Path $local)) {
    $ws = Get-Content $local -Raw | ConvertFrom-Json
} else {
    $ws = Invoke-RestMethod $ManifestUrl
}
$owner = $ws.owner

# ---- Which projects -------------------------------------------------------------------------
$chosen = @()
if ($All -or $Check) {
    $chosen = $ws.projects
} elseif ($Projects) {
    foreach ($p in $Projects) {
        $m = $ws.projects | Where-Object { $_.name -ieq $p }
        if (-not $m) { throw "Unknown project '$p'. Choose from: $(($ws.projects.name) -join ', ')" }
        $chosen += $m
    }
} else {
    Say "`nWhich projects do you want?" Cyan
    $i = 0
    foreach ($p in $ws.projects) { $i++; Say ("  {0,2}. {1,-16} {2}" -f $i, $p.name, $p.about) }
    $answer = Read-Host "`nNumbers separated by commas, or press Enter for all"
    if ([string]::IsNullOrWhiteSpace($answer)) { $chosen = $ws.projects }
    else {
        foreach ($n in $answer -split '[,\s]+' | Where-Object { $_ }) {
            $idx = [int]$n - 1
            if ($idx -lt 0 -or $idx -ge $ws.projects.Count) { throw "There's no project number $n." }
            $chosen += $ws.projects[$idx]
        }
    }
}
# Always include what's required, and anything a chosen project needs.
$names = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
foreach ($p in $ws.projects | Where-Object { $_.required }) { [void]$names.Add($p.name) }
foreach ($p in $chosen) { [void]$names.Add($p.name); foreach ($n in @($p.needs)) { if ($n) { [void]$names.Add($n) } } }
$plan = @($ws.projects | Where-Object { $names.Contains($_.name) })   # keeps the manifest's order

# ---- Tools ----------------------------------------------------------------------------------
Update-Path
$results = New-Object System.Collections.Generic.List[object]
Say "`nTools" Cyan
$neededTools = @{ dotnet = $false; uv = $false; node = $false; cargo = $false }
foreach ($p in $plan) {
    foreach ($b in $p.build) {
        switch ($b) { 'uv' { $neededTools.uv = $true } 'ui' { $neededTools.node = $true } { $_ -in 'dotnet', 'orpheus' } { $neededTools.dotnet = $true } 'rust' { $neededTools.cargo = $true } }
    }
}
foreach ($t in $ws.tools) {
    $wanted = $t.required -or $WithOptional
    if ($t.command -in 'dotnet', 'uv', 'node', 'cargo') { $wanted = $neededTools[$t.command] }
    if ($t.path) { $wanted = $neededTools.cargo }   # the C++ Build Tools are only for Rust projects
    if ($t.command -eq 'git') { $wanted = $true }
    if (Test-Tool $t) { Say ("  ok       {0}" -f $t.name) Green; continue }
    if (-not $wanted) { Say ("  -        {0} (optional: {1})" -f $t.name, $t.about) DarkGray; continue }
    if ($Check -or $SkipTools) { Say ("  MISSING  {0}" -f $t.name) Yellow; $results.Add([pscustomobject]@{ Item = $t.name; Status = 'missing' }); continue }
    if (-not (Has 'winget')) { throw "winget isn't available, so $($t.name) can't be installed automatically. Install it, then run this again." }
    Say ("  install  {0}..." -f $t.name) Yellow
    $extraArgs = @(if ($t.override) { '--override', $t.override })
    $r = Invoke-Step "Install $($t.name)" { winget install --id $t.winget -e --silent --accept-source-agreements --accept-package-agreements @extraArgs }
    Update-Path
    if (Test-Tool $t) { Say ("  ok       {0}" -f $t.name) Green }
    elseif (-not $r.ok) {
        Say ("  FAILED   {0}: {1}" -f $t.name, $r.error) Red
        Say  "           If Windows asked for permission and it was declined, run this again and allow it." DarkGray
        $results.Add([pscustomobject]@{ Item = $t.name; Status = 'install failed' }) }
    else { Say ("  FAILED   {0}: installed, but Windows can't find it yet. Open a new terminal and run this again." -f $t.name) Red
           $results.Add([pscustomobject]@{ Item = $t.name; Status = 'install failed' }) }
}
if (-not $Check -and -not (Has 'git')) { throw 'Git is required. Open a new terminal and run this again.' }
$ghReady = $false
if (Has 'gh') { $ErrorActionPreference = 'Continue'; $ghReady = ((& gh auth status 2>&1 | Out-String) -match 'Logged in'); $ErrorActionPreference = 'Stop' }

# ---- Projects -------------------------------------------------------------------------------
Say "`nProjects in $Root" Cyan
if (-not $Check) { New-Item -ItemType Directory -Force $Root | Out-Null }
$env:GIT_TERMINAL_PROMPT = '0'; $env:GCM_INTERACTIVE = 'never'

foreach ($p in $plan) {
    $dir = Join-Path $Root $p.path
    $status = ''
    $isRepo = Test-Path (Join-Path $dir '.git')

    if ($Check) {
        $status = if (-not (Test-Path $dir)) { 'not installed' }
                  elseif (-not $isRepo) { 'installed (not a git copy)' }
                  else {
                      $dirty = (& git -c safe.directory=* -C $dir status --porcelain 2>$null | Measure-Object).Count
                      if ($dirty) { "installed, $dirty unsaved change(s)" } else { 'installed' }
                  }
        # A downloaded project whose build never finished shows "Not Found" pages in Orpheus, so say so.
        if (Test-Path $dir) {
            $unbuilt = @()
            if ($p.build -contains 'uv' -and -not (Test-Path (Join-Path $dir '.venv'))) { $unbuilt += 'Python packages' }
            if ($p.build -contains 'ui' -and -not (Test-Path (Join-Path $dir 'ui\dist\index.html'))) { $unbuilt += 'UI' }
            if ($p.build -contains 'rust' -and -not (Test-Path (Join-Path $dir 'bin'))) { $unbuilt += 'program' }
            if ($unbuilt) { $status += ", NOT BUILT ($($unbuilt -join ', ')): run setup again without -Check" }
        }
        Say ("  {0,-16} {1}" -f $p.name, $status)
        if ($p.setup -and (Test-Path (Join-Path $dir '.venv')) -and (Has 'uv') -and -not (Invoke-Setup $p $dir -Report)) { $status += ', programs missing' }
        $results.Add([pscustomobject]@{ Item = $p.name; Status = $status })
        continue
    }

    # Download or update.
    if (-not (Test-Path $dir)) {
        New-Item -ItemType Directory -Force (Split-Path $dir) | Out-Null
        $url = "https://github.com/$owner/$($p.repo).git"
        $r = if ($p.private -and $ghReady) { Invoke-Step 'Download' { gh repo clone "$owner/$($p.repo)" $dir -- -q } }
             else { Invoke-Step 'Download' { git clone -q $url $dir } }
        if (-not $r.ok) {
            $why = if ($p.private) { 'it is private: sign in with "gh auth login" first if you have access' } else { $r.error }
            Say ("  skipped  {0}: {1}" -f $p.name, $why) Yellow
            $results.Add([pscustomobject]@{ Item = $p.name; Status = "skipped ($why)" }); continue
        }
        $status = 'downloaded'
    } elseif ($isRepo) {
        $dirty = (& git -c safe.directory=* -C $dir status --porcelain 2>$null | Measure-Object).Count
        if ($dirty) { $status = 'kept as is (has unsaved changes)' }
        else {
            $r = Invoke-Step 'Update' { git -c safe.directory=* -C $dir pull -q --ff-only }
            $status = if ($r.ok) { 'updated' } else { 'kept as is (could not update)' }
        }
    } else { $status = 'kept as is (not a git copy)' }

    # Build.
    $failed = $null
    foreach ($b in $p.build) {
        $r = switch ($b) {
            'uv'      { Invoke-Step 'uv sync' { Push-Location $dir; try { uv sync -q } finally { Pop-Location } } }
            'ui'      { Invoke-Step 'UI build' { Push-Location (Join-Path $dir 'ui'); try {
                            if (Test-Path 'package-lock.json') { npm ci --no-audit --no-fund --loglevel=error } else { npm install --no-audit --no-fund --loglevel=error }
                            if ($LASTEXITCODE -eq 0) { npm run build --silent } } finally { Pop-Location } } }
            'dotnet'  { Invoke-Step 'dotnet build' { dotnet build $dir -c Release --nologo -v quiet } }
            'rust'    { Invoke-Step 'Rust build' { & (Join-Path $dir 'scripts\install.ps1') } }
            'orpheus' { Invoke-Step 'Orpheus install' {
                            $installArgs = @{ InstallDir = $Root; NoLaunch = $true }
                            & (Join-Path $dir 'scripts\install.ps1') @installArgs } }
        }
        if (-not $r.ok) { $failed = $r.error; break }
    }
    if (-not $failed -and $p.setup) {
        Say ("  setup    {0}: the other programs it uses..." -f $p.name) Yellow
        if (-not (Invoke-Setup $p $dir)) { $status += ', some programs missing (above)' }
    }
    if ($failed) { Say ("  FAILED   {0}: {1}" -f $p.name, $failed) Red; $status = "build failed: $failed" }
    else { Say ("  ok       {0} ({1}, built)" -f $p.name, $status) Green; $status = "$status, built" }
    $results.Add([pscustomobject]@{ Item = $p.name; Status = $status })
}

# ---- Claude memory and skills (owner only) --------------------------------------------------
if ($ClaudeConfig -and -not $Check) {
    Say "`nClaude memory and skills" Cyan
    $cc = Join-Path $Root $ClaudeConfig
    if (-not (Test-Path $cc)) {
        if (-not $ghReady) { Say '  skipped: sign in with "gh auth login" first (the repo is private).' Yellow }
        else { [void](Invoke-Step 'Download' { gh repo clone "$owner/$ClaudeConfig" $cc -- -q }) }
    } else { [void](Invoke-Step 'Update' { git -C $cc pull -q --rebase --autostash }) }
    if (Test-Path (Join-Path $cc 'scripts\install.ps1')) {
        & pwsh -NoProfile -ExecutionPolicy Bypass -File (Join-Path $cc 'scripts\install.ps1') | ForEach-Object { Say "  $_" }
    }
}

# ---- Summary --------------------------------------------------------------------------------
Say "`nSummary" Cyan
$results | Format-Table -AutoSize | Out-String | Write-Host
$problems = @($results | Where-Object { $_.Status -match 'FAILED|failed|missing|skipped' })
if ($Check) { Say 'Check only: nothing was changed.' DarkGray }
elseif ($problems.Count) { Say "$($problems.Count) item(s) need attention (above). Fix them and run this again; finished items are skipped quickly." Yellow }
else { Say 'All done.' Green }
if (-not $Check -and -not $NoLaunch -and (Test-Path (Join-Path $Root 'Orpheus.exe'))) {
    Say 'Starting Orpheus. Add modules from the sidebar (Add module) and pick their folders under PersonalApps.' DarkGray
    Start-Process (Join-Path $Root 'Orpheus.exe')
}
if (-not (Has 'claude')) {
    Say "`nClaude features need Claude Code: install it from https://claude.com/claude-code and sign in. Everything else works without it." DarkGray
}
