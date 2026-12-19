# Regenerates src/Orpheus/Assets/Orpheus.ico: a golden lyre (Orpheus's instrument) on a transparent background.
# The same lyre is drawn in MainWindow.xaml's sidebar logo.
# Pass -Preview <folder> to also write each size as a PNG.
param([string]$Preview)
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '..\src\Orpheus\Assets\Orpheus.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function C([int]$a, [int]$r, [int]$g, [int]$b) { [System.Drawing.Color]::FromArgb($a, $r, $g, $b) }
function P([float]$x, [float]$y) { New-Object System.Drawing.PointF $x, $y }

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0
    $g.ScaleTransform($s, $s)
    $small = $size -lt 32

    # No background: the lyre alone, enlarged to fill the icon (its shapes span about x 29-227, y 41-214).
    $g.TranslateTransform(128, 128)
    $g.ScaleTransform(1.22, 1.22)
    $g.TranslateTransform(-128, -127.5)

    $gold = New-Object System.Drawing.Drawing2D.LinearGradientBrush((P 0 44), (P 0 214), (C 255 255 231 150), (C 255 201 136 38))
    $boost = if ($small) { 1.35 } else { 1.0 }

    # Strings (drawn first so the crossbar and sound box sit over their ends).
    if ($size -ge 32) {
        $sp = New-Object System.Drawing.Pen ((C 255 224 194 122)), ([math]::Max(4.0, 1.1 / $s))
        foreach ($x in 106, 117, 128, 139, 150) { $g.DrawLine($sp, $x, 82, $x + ($(128 - $x) * 0.12), 172) }
    }

    # Arms: they rise from the sound box, sweep outwards, and curl out at the tips.
    $arm = New-Object System.Drawing.Pen $gold, (17 * $boost)
    $arm.StartCap = 'Round'; $arm.EndCap = 'Round'; $arm.LineJoin = 'Round'
    $left = New-Object System.Drawing.Drawing2D.GraphicsPath
    $left.AddBezier((P 100 176), (P 48 160), (P 38 104), (P 74 72))
    $left.AddBezier((P 74 72), (P 82 64), (P 78 52), (P 64 50))
    $right = New-Object System.Drawing.Drawing2D.GraphicsPath
    $right.AddBezier((P 156 176), (P 208 160), (P 218 104), (P 182 72))
    $right.AddBezier((P 182 72), (P 174 64), (P 178 52), (P 192 50))
    $g.DrawPath($arm, $left)
    $g.DrawPath($arm, $right)

    # Crossbar (the yoke).
    $bar = New-Object System.Drawing.Pen $gold, (12 * $boost)
    $bar.StartCap = 'Round'; $bar.EndCap = 'Round'
    $g.DrawLine($bar, 70, 80, 186, 80)

    # Sound box: a rounded bowl.
    $box = New-Object System.Drawing.Drawing2D.GraphicsPath
    $box.AddLine(84, 166, 172, 166)
    $box.AddBezier((P 172 166), (P 174 198), (P 154 214), (P 128 214))
    $box.AddBezier((P 128 214), (P 102 214), (P 82 198), (P 84 166))
    $box.CloseFigure()
    $g.FillPath($gold, $box)
    if (-not $small) {
        # A darker sound hole gives the bowl some depth.
        $hole = New-Object System.Drawing.SolidBrush (C 150 120 72 12)
        $g.FillEllipse($hole, 116, 180, 24, 16)
    }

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
