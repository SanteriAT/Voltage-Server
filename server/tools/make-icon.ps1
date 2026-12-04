param([string]$Out = "$PSScriptRoot\..\VoltageServer\Assets\VoltageServer.ico", [string]$PreviewPng = "")
# Builds the Voltage Server icon from the Android launcher icon's design:
# the champagne-gold bolt (#D4AF6A) from ic_launcher_foreground.xml on the near-black
# background (#141416) from ic_launcher_background.xml, as a rounded tile.
# Writes a multi-size .ico (PNG-compressed frames, 16–256 px).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$bolt = 'M58,30 L40,58 L52,58 L48,78 L68,48 L56,48 Z'   # same path as the Android icon
$gold = [Windows.Media.Color]::FromRgb(0xD4, 0xAF, 0x6A)
$bg = [Windows.Media.Color]::FromRgb(0x14, 0x14, 0x16)
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256

function Render([int]$px) {
    # Show the Android viewport's 22..86 area (the bolt spans 40..68 x 30..78), so the bolt
    # fills the tile about as much as on the phone's launcher.
    $view = 64.0; $origin = 22.0
    $s = $px / $view
    $dv = New-Object Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $radius = $px * 0.22
    $inset = if ($px -le 24) { 0 } else { [Math]::Max(1, $px * 0.02) }
    $tile = New-Object Windows.Rect $inset, $inset, ($px - 2 * $inset), ($px - 2 * $inset)
    $dc.DrawRoundedRectangle((New-Object Windows.Media.SolidColorBrush $bg), $null, $tile, $radius, $radius)
    $geo = [Windows.Media.Geometry]::Parse($bolt).Clone()   # parsed geometry is frozen
    $g = New-Object Windows.Media.TransformGroup
    $g.Children.Add((New-Object Windows.Media.TranslateTransform (-$origin), (-$origin)))
    $g.Children.Add((New-Object Windows.Media.ScaleTransform $s, $s))
    $geo.Transform = $g
    $brush = New-Object Windows.Media.SolidColorBrush $gold
    # Small sizes: a hairline outline in the same colour keeps the bolt from looking thin.
    $pen = if ($px -le 32) { New-Object Windows.Media.Pen $brush, ([Math]::Max(0.6, $px / 32.0)) } else { $null }
    if ($pen) { $pen.LineJoin = [Windows.Media.PenLineJoin]::Round }
    $dc.DrawGeometry($brush, $pen, $geo)
    $dc.Close()
    $rt = New-Object Windows.Media.Imaging.RenderTargetBitmap $px, $px, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $rt.Render($dv)
    $ms = New-Object IO.MemoryStream
    if ($px -ge 256) {
        # 256 px: PNG-compressed frame (standard for large icons).
        $enc = New-Object Windows.Media.Imaging.PngBitmapEncoder
        $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($rt))
        $enc.Save($ms)
        return , $ms.ToArray()
    }
    # Smaller sizes: classic 32-bit DIB frame, which every Windows API can read.
    $bgra = New-Object Windows.Media.Imaging.FormatConvertedBitmap $rt, ([Windows.Media.PixelFormats]::Bgra32), $null, 0
    $stride = $px * 4
    $pixels = New-Object byte[] ($stride * $px)
    $bgra.CopyPixels($pixels, $stride, 0)
    $maskStride = [int]([Math]::Ceiling($px / 32.0) * 4)
    $bw = New-Object IO.BinaryWriter $ms
    $bw.Write([uint32]40); $bw.Write([int32]$px); $bw.Write([int32]($px * 2))   # BITMAPINFOHEADER
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]0)
    $bw.Write([uint32]($stride * $px + $maskStride * $px)); $bw.Write([int32]0); $bw.Write([int32]0)
    $bw.Write([uint32]0); $bw.Write([uint32]0)
    for ($y = $px - 1; $y -ge 0; $y--) { $bw.Write($pixels, $y * $stride, $stride) }   # bottom-up
    $bw.Write((New-Object byte[] ($maskStride * $px)))                                 # AND mask (alpha is used)
    $bw.Flush()
    return , $ms.ToArray()
}

$frames = foreach ($px in $sizes) { , (Render $px) }
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$fs = [IO.File]::Create($Out)
$w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)   # ICONDIR
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $px = $sizes[$i]; $data = $frames[$i]
    $w.Write([byte]($(if ($px -ge 256) { 0 } else { $px })))
    $w.Write([byte]($(if ($px -ge 256) { 0 } else { $px })))
    $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$data.Length); $w.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($data in $frames) { $w.Write($data) }
$w.Close()
if ($PreviewPng) { [IO.File]::WriteAllBytes($PreviewPng, $frames[-1]) }   # the 256 px PNG frame
"wrote $Out ($([Math]::Round((Get-Item $Out).Length / 1KB)) KB, sizes $($sizes -join ', '))"
