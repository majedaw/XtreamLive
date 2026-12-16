<#
  Draws the iPhone app icon (same art as Windows / TV: blue gradient, white play triangle, red "live" dot).
  iOS wants one 1024 px square, edge to edge and without transparency; the iPhone rounds the corners itself.
    .\tools\make-ios-icon.ps1
#>
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot '..\ios\XtreamLive\Assets.xcassets\AppIcon.appiconset'
New-Item -ItemType Directory -Force $dir | Out-Null
$s = 1024

$bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
$rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
$grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
    ([System.Drawing.Color]::FromArgb(255, 0x4F, 0x8D, 0xFF)), ([System.Drawing.Color]::FromArgb(255, 0x1E, 0x40, 0xC8)), 60.0
$g.FillRectangle($grad, $rect)
$hl = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
    ([System.Drawing.Color]::FromArgb(60, 255, 255, 255)), ([System.Drawing.Color]::FromArgb(0, 255, 255, 255)), 90.0
$g.FillRectangle($hl, $rect)

$cx = $s * 0.53; $cy = $s * 0.5; $h = $s * 0.40; $tw = $h * 0.9
$pts = [System.Drawing.PointF[]]@(
    (New-Object System.Drawing.PointF ($cx - $tw * 0.45), ($cy - $h / 2)),
    (New-Object System.Drawing.PointF ($cx + $tw * 0.55), $cy),
    (New-Object System.Drawing.PointF ($cx - $tw * 0.45), ($cy + $h / 2)))
$tri = New-Object System.Drawing.Drawing2D.GraphicsPath
$tri.AddPolygon($pts)
$g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)), $tri)
$pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ($s * 0.05)
$pen.LineJoin = 'Round'
$g.DrawPath($pen, $tri)

$r = $s * 0.075; $cxDot = $s * 0.78; $cyDot = $s * 0.22
$g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xFF, 0x4D, 0x4D))), $cxDot - $r, $cyDot - $r, $r * 2, $r * 2)
$g.Dispose()
$bmp.Save((Join-Path $dir 'AppIcon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

# Plain UTF-8 without a BOM: Xcode's asset compiler reads these.
$utf8 = New-Object System.Text.UTF8Encoding $false
[IO.File]::WriteAllText([IO.Path]::GetFullPath((Join-Path $dir 'Contents.json')),
    '{ "images" : [ { "filename" : "AppIcon.png", "idiom" : "universal", "platform" : "ios", "size" : "1024x1024" } ], "info" : { "author" : "xcode", "version" : 1 } }', $utf8)
[IO.File]::WriteAllText([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\ios\XtreamLive\Assets.xcassets\Contents.json')),
    '{ "info" : { "author" : "xcode", "version" : 1 } }', $utf8)
Write-Host "Wrote $dir"
