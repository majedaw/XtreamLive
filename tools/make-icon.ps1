<#
  Draws the XtreamLive icon (blue rounded square, white play triangle, red "live" dot)
  and writes a multi-size .ico (16-256 px, PNG frames) plus a 256 px PNG preview.
    .\tools\make-icon.ps1
#>
param([string] $Out = (Join-Path $PSScriptRoot '..\src\XtreamLive\Assets\XtreamLive.ico'))
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.InterpolationMode = 'HighQualityBicubic'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Tile: small sizes use almost the whole square so they stay readable.
    $m = if ($s -le 24) { 0.5 } else { $s * 0.04 }
    $w = $s - 2 * $m
    $tile = New-RoundRect $m $m $w $w ($w * 0.23)
    $rect = New-Object System.Drawing.RectangleF $m, $m, $w, $w
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
        ([System.Drawing.Color]::FromArgb(255, 0x4F, 0x8D, 0xFF)), ([System.Drawing.Color]::FromArgb(255, 0x1E, 0x40, 0xC8)), 60.0
    $g.FillPath($grad, $tile)
    if ($s -ge 48) {
        # soft top highlight
        $hl = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
            ([System.Drawing.Color]::FromArgb(60, 255, 255, 255)), ([System.Drawing.Color]::FromArgb(0, 255, 255, 255)), 90.0
        $g.FillPath($hl, $tile)
    }

    # Play triangle, optically centred (nudged right), with rounded corners.
    $cx = $s * 0.53; $cy = $s * 0.5; $h = $s * 0.42; $tw = $h * 0.9
    $pts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($cx - $tw * 0.45), ($cy - $h / 2)),
        (New-Object System.Drawing.PointF ($cx + $tw * 0.55), $cy),
        (New-Object System.Drawing.PointF ($cx - $tw * 0.45), ($cy + $h / 2)))
    $tri = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tri.AddPolygon($pts)
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $g.FillPath($white, $tri)
    if ($s -ge 32) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ($s * 0.05)
        $pen.LineJoin = 'Round'
        $g.DrawPath($pen, $tri)
    }

    # Small red "live" dot, tucked into the top-right corner.
    if ($s -ge 24) {
        $r = [Math]::Max($w * 0.085, 2.2); $cxDot = $m + $w * 0.8; $cyDot = $m + $w * 0.2
        $red = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xFF, 0x4D, 0x4D))
        $g.FillEllipse($red, $cxDot - $r, $cyDot - $r, $r * 2, $r * 2)
    }
    $g.Dispose()
    $bmp
}

$Out = [IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
# 256 px as PNG; smaller sizes as classic 32-bit DIBs, which every part of Windows can read.
function Get-DibBytes($b) {
    $s = $b.Width
    $ms = New-Object System.IO.MemoryStream; $w = New-Object IO.BinaryWriter $ms
    $w.Write([uint32]40); $w.Write([int32]$s); $w.Write([int32]($s * 2)); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]0); $w.Write([uint32]0); $w.Write([int32]0); $w.Write([int32]0); $w.Write([uint32]0); $w.Write([uint32]0)
    $data = $b.LockBits((New-Object System.Drawing.Rectangle 0, 0, $s, $s), 'ReadOnly', ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb))
    $row = New-Object byte[] ($s * 4)
    for ($y = $s - 1; $y -ge 0; $y--) {   # bottom-up
        [Runtime.InteropServices.Marshal]::Copy([IntPtr]($data.Scan0.ToInt64() + $y * $data.Stride), $row, 0, $s * 4)
        $w.Write($row)
    }
    $b.UnlockBits($data)
    $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
    $w.Write((New-Object byte[] ($maskRow * $s)))   # AND mask: all zero, alpha does the work
    $w.Flush(); $ms.ToArray()
}

$frames = foreach ($s in $sizes) {
    $b = New-IconBitmap $s
    if ($s -ge 256) {
        $ms = New-Object System.IO.MemoryStream
        $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $b.Save([IO.Path]::ChangeExtension($Out, '.png'), [System.Drawing.Imaging.ImageFormat]::Png)
        $bytes = $ms.ToArray()
    } else { $bytes = Get-DibBytes $b }
    $b.Dispose()
    , @($s, $bytes)
}

New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$fs = [IO.File]::Create($Out); $bw = New-Object IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $s = $f[0]; $data = $f[1]
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length); $bw.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($f in $frames) { $bw.Write([byte[]]$f[1]) }
$bw.Close()
Write-Host "Wrote $Out"
