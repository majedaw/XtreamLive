<#
  Draws the Google TV app icon (mipmaps) and the home-screen banner (320x180, xhdpi 640x360)
  in the same style as the Windows icon.
#>
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$res = Join-Path $PSScriptRoot '..\tv\app\src\main\res'

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath; $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); $p
}

function Draw-Mark($g, [float]$x, [float]$y, [float]$w) {
    $tile = New-RoundRect $x $y $w $w ($w * 0.23)
    $rect = New-Object System.Drawing.RectangleF $x, $y, $w, $w
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
        ([System.Drawing.Color]::FromArgb(255, 0x4F, 0x8D, 0xFF)), ([System.Drawing.Color]::FromArgb(255, 0x1E, 0x40, 0xC8)), 60.0
    $g.FillPath($grad, $tile)
    $hl = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
        ([System.Drawing.Color]::FromArgb(60, 255, 255, 255)), ([System.Drawing.Color]::FromArgb(0, 255, 255, 255)), 90.0
    $g.FillPath($hl, $tile)
    $cx = $x + $w * 0.53; $cy = $y + $w * 0.5; $h = $w * 0.42; $tw = $h * 0.9
    $tri = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tri.AddPolygon([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($cx - $tw * 0.45), ($cy - $h / 2)),
        (New-Object System.Drawing.PointF ($cx + $tw * 0.55), $cy),
        (New-Object System.Drawing.PointF ($cx - $tw * 0.45), ($cy + $h / 2))))
    $g.FillPath([System.Drawing.Brushes]::White, $tri)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ($w * 0.05); $pen.LineJoin = 'Round'
    $g.DrawPath($pen, $tri)
    $r = $w * 0.085
    $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xFF, 0x4D, 0x4D))),
        ($x + $w * 0.8 - $r), ($y + $w * 0.2 - $r), $r * 2, $r * 2)
}

function New-Canvas([int]$w, [int]$h) {
    $b = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    , @($b, $g)
}

# Launcher icons
$dens = @{ 'mdpi' = 48; 'hdpi' = 72; 'xhdpi' = 96; 'xxhdpi' = 144; 'xxxhdpi' = 192 }
foreach ($d in $dens.Keys) {
    $s = $dens[$d]
    $c = New-Canvas $s $s; $b = $c[0]; $g = $c[1]
    Draw-Mark $g ($s * 0.04) ($s * 0.04) ($s * 0.92)
    $dir = Join-Path $res "mipmap-$d"; New-Item -ItemType Directory -Force $dir | Out-Null
    $b.Save((Join-Path $dir 'ic_launcher.png'), [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $b.Dispose()
}

# Adaptive icon foreground (108 dp canvas, see-through): play mark + red dot inside the 66 dp safe circle,
# so Google TV can crop the icon to a circle without white corners. The blue background is a drawable.
$fg = @{ 'mdpi' = 108; 'hdpi' = 162; 'xhdpi' = 216; 'xxhdpi' = 324; 'xxxhdpi' = 432 }
foreach ($d in $fg.Keys) {
    $s = $fg[$d]; $u = $s / 108.0
    $c = New-Canvas $s $s; $b = $c[0]; $g = $c[1]
    $cx = 56 * $u; $cy = 54 * $u; $h = 34 * $u; $tw = $h * 0.9
    $tri = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tri.AddPolygon([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($cx - $tw * 0.45), ($cy - $h / 2)),
        (New-Object System.Drawing.PointF ($cx + $tw * 0.55), $cy),
        (New-Object System.Drawing.PointF ($cx - $tw * 0.45), ($cy + $h / 2))))
    $g.FillPath([System.Drawing.Brushes]::White, $tri)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), (2.5 * $u); $pen.LineJoin = 'Round'
    $g.DrawPath($pen, $tri)
    $r = 6 * $u
    $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xFF, 0x4D, 0x4D))),
        (72 * $u - $r), (36 * $u - $r), $r * 2, $r * 2)
    $dir = Join-Path $res "mipmap-$d"; New-Item -ItemType Directory -Force $dir | Out-Null
    $b.Save((Join-Path $dir 'ic_launcher_foreground.png'), [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $b.Dispose()
}

# TV banner 640x360 (xhdpi = 320x180 dp)
$W = 640; $H = 360
$c = New-Canvas $W $H; $b = $c[0]; $g = $c[1]
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Rectangle 0, 0, $W, $H),
    ([System.Drawing.Color]::FromArgb(255, 0x10, 0x22, 0x44)), ([System.Drawing.Color]::FromArgb(255, 0x07, 0x10, 0x22)), 35.0
$g.FillRectangle($bg, 0, 0, $W, $H)
Draw-Mark $g 56 92 176
$font = New-Object System.Drawing.Font 'Segoe UI Semibold', 62, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString('Xtream', $font, [System.Drawing.Brushes]::White, 256, 118)
$font2 = New-Object System.Drawing.Font 'Segoe UI', 62, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
$wx = $g.MeasureString('Xtream', $font).Width
$g.DrawString('Live', $font2, (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x6F, 0xA8, 0xFF))), (256 + $wx - 14), 118)
$small = New-Object System.Drawing.Font 'Segoe UI', 24, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString('Live TV', $small, (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xB8, 0xC0, 0xCC))), 262, 196)
$dir = Join-Path $res 'drawable-xhdpi'; New-Item -ItemType Directory -Force $dir | Out-Null
$b.Save((Join-Path $dir 'banner.png'), [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $b.Dispose()
Write-Host 'TV art written.'
