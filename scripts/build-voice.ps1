<#
.SYNOPSIS
    Builds the voice engine (src/voice-engine) and packs it where Orpheus.csproj picks it up. Needs Rust (https://rustup.rs)
    and the Visual Studio C++ build tools. Skipped if nothing changed since last time.
#>
param([switch]$Force)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\src\voice-engine')).Path
$out = Join-Path $root 'dist\orpheus-voice.exe.gz'
$sources = Get-ChildItem $root -File -Recurse -Include *.rs, Cargo.toml, Cargo.lock, config.toml | Where-Object { $_.FullName -notlike "$root\target\*" }
if (-not $Force -and (Test-Path $out) -and -not ($sources | Where-Object { $_.LastWriteTime -gt (Get-Item $out).LastWriteTime })) { return }

# The ONNX runtime's build step copies files into two folders that newer versions of cargo no longer make.
foreach ($d in 'deps', 'examples') { New-Item -ItemType Directory -Force (Join-Path $root "target\release\build\$d") | Out-Null }
Push-Location $root # cargo reads .cargo\config.toml from here
try { cargo build --release --locked; if ($LASTEXITCODE -ne 0) { throw 'The voice engine did not build.' } }
finally { Pop-Location }

New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
# SmallestSize isn't in the Windows PowerShell that comes with Windows.
$level = if ([enum]::GetNames([IO.Compression.CompressionLevel]) -contains 'SmallestSize') { 'SmallestSize' } else { 'Optimal' }
$part = "$out.part" # so a failed try never looks like a finished one
$from = [IO.File]::OpenRead((Join-Path $root 'target\release\orpheus-voice.exe'))
try {
    $to = [IO.File]::Create($part)
    try { $gz = [IO.Compression.GZipStream]::new($to, [IO.Compression.CompressionLevel]$level); $from.CopyTo($gz); $gz.Dispose() } finally { $to.Dispose() }
} finally { $from.Dispose() }
Move-Item $part $out -Force
Write-Host ("Voice engine: {0:N1} MB packed" -f ((Get-Item $out).Length / 1MB))
