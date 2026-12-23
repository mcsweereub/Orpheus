# Regenerates src/Orpheus/Assets/Orpheus.ico: a laurel wreath, deep red up to gold, on a transparent background.
# Controls/LaurelLogo.cs draws the same shapes in the sidebar. Sizes up to 32 px get fewer, bigger leaves.
# Pass -Preview <folder> to also write each size as a PNG.
param([string]$Preview)
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '..\src\Orpheus\Assets\Orpheus.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

$outer = '#D23C3C', '#FF8A3D', '#FFD37A'
$inner = '#8E2430', '#C4581F', '#D69A3C'

function Ramp([string[]]$c, [double]$t) {
    $t = [math]::Max(0.0, [math]::Min(0.9999, $t)) * ($c.Count - 1)
    $i = [int][math]::Floor($t); $k = $t - $i
    $a = [System.Drawing.ColorTranslator]::FromHtml($c[$i]); $b = [System.Drawing.ColorTranslator]::FromHtml($c[$i + 1])
    [System.Drawing.Color]::FromArgb([int]($a.R + ($b.R - $a.R) * $k), [int]($a.G + ($b.G - $a.G) * $k), [int]($a.B + ($b.B - $a.B) * $k))
}

function Add-Leaf($g, [double]$x, [double]$y, [double]$angle, [double]$l, [double]$w, $color) {
    $keep = $g.Save()
    $g.TranslateTransform($x, $y); $g.RotateTransform($angle)
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddBezier([float]0, [float]0, [float]($l * .3), [float](-$w), [float]($l * .75), [float](-$w), [float]$l, [float]0)
    $p.AddBezier([float]$l, [float]0, [float]($l * .75), [float]$w, [float]($l * .3), [float]$w, [float]0, [float]0)
    $p.CloseFigure()
    $brush = New-Object System.Drawing.SolidBrush $color
    $g.FillPath($brush, $p)
    $g.Restore($keep)
}

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 64.0 * 1.08 # the wreath reaches a little nearer the edge than its 64-unit box
    $g.TranslateTransform([float]($size / 2), [float]($size / 2)); $g.ScaleTransform([float]$s, [float]$s); $g.TranslateTransform(-32, -31.5)
    $small = $size -le 32
    $n = if ($small) { 4 } else { 8 }
    $r = if ($small) { 20.5 } else { 21 }

    foreach ($side in 1, -1) {
        $half = $g.Save()
        if ($side -lt 0) { $g.TranslateTransform(64, 0); $g.ScaleTransform(-1, 1) }
        if (-not $small) {
            for ($i = 0; $i -lt 20; $i++) {
                $a = (.52 + .8 * $i / 20) * [math]::PI; $b = (.52 + .8 * ($i + 1.05) / 20) * [math]::PI
                $pen = New-Object System.Drawing.Pen (Ramp $inner ($i / 19)), 3.2
                $g.DrawLine($pen, [float](32 + $r * [math]::Cos($a)), [float](33 + $r * [math]::Sin($a)), [float](32 + $r * [math]::Cos($b)), [float](33 + $r * [math]::Sin($b)))
            }
        }
        for ($i = 0; $i -lt $n; $i++) {
            $q = $i / ($n - 1)
            $t = $(if ($small) { .53 + .66 * $q } else { .56 + .74 * $q }) * [math]::PI
            $x = 32 + $r * [math]::Cos($t); $y = 33 + $r * [math]::Sin($t); $turn = $t * 180 / [math]::PI + 90
            $l = $(if ($small) { 21 } else { 12.5 }) * (1 - .2 * $q)
            if ($small) { Add-Leaf $g $x $y ($turn - 20) $l 5.6 (Ramp $outer $q) }
            else { Add-Leaf $g $x $y ($turn + 34) ($l * .86) 2.7 (Ramp $inner $q); Add-Leaf $g $x $y ($turn - 34) $l 2.9 (Ramp $outer $q) }
        }
        $g.Restore($half)
    }
    $berry = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#FFF0CF'))
    $rb = if ($small) { 5.6 } else { 3.8 }; $yb = if ($small) { 8.5 } else { 10 }
    $g.FillEllipse($berry, [float](32 - $rb), [float]($yb - $rb), [float](2 * $rb), [float](2 * $rb))

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($sz in $sizes) { , (New-IconPng $sz) }

if ($Preview) {
    New-Item -ItemType Directory -Force $Preview | Out-Null
    for ($i = 0; $i -lt $sizes.Count; $i++) { [System.IO.File]::WriteAllBytes((Join-Path $Preview "icon-$($sizes[$i]).png"), $pngs[$i]) }
}

$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $len = $pngs[$i].Length
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
Write-Host "Wrote $out"
