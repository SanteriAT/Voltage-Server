param(
    [string]$Icns = "$PSScriptRoot\..\..\server-mac\VoltageServer.Mac\Assets\VoltageServer.icns",
    # The iPhone app is a separate project: pass its ios\Voltage\Assets.xcassets\AppIcon.appiconset\AppIcon-1024.png to make that icon too.
    [string]$IosIcon = ''
)
# The Apple icons, with the same design as the Android and Windows icons (gold bolt #D4AF6A on #141416):
#  - VoltageServer.icns for the Mac server: a rounded tile with macOS's standard margin (824 of 1024 px).
#  - AppIcon-1024.png for the iOS app (only with -IosIcon): a full, opaque square (iOS rounds the corners itself).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$bolt = 'M58,30 L40,58 L52,58 L48,78 L68,48 L56,48 Z'   # same path as the Android icon
$gold = [Windows.Media.Color]::FromRgb(0xD4, 0xAF, 0x6A)
$bg = [Windows.Media.Color]::FromRgb(0x14, 0x14, 0x16)

function Render-Png([int]$px, [bool]$macTile) {
    $dv = New-Object Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    if ($macTile) {
        $inset = $px * 100.0 / 1024
        $size = $px - 2 * $inset
        $radius = $size * 0.225
        $dc.DrawRoundedRectangle((New-Object Windows.Media.SolidColorBrush $bg), $null, (New-Object Windows.Rect $inset, $inset, $size, $size), $radius, $radius)
    } else {
        $inset = 0.0; $size = $px
        $dc.DrawRectangle((New-Object Windows.Media.SolidColorBrush $bg), $null, (New-Object Windows.Rect 0, 0, $px, $px))
    }
    # Show the Android viewport's 22..86 area, like the Windows icon.
    $s = $size / 64.0
    $geo = [Windows.Media.Geometry]::Parse($bolt).Clone()
    $g = New-Object Windows.Media.TransformGroup
    $g.Children.Add((New-Object Windows.Media.TranslateTransform -22, -22))
    $g.Children.Add((New-Object Windows.Media.ScaleTransform $s, $s))
    $g.Children.Add((New-Object Windows.Media.TranslateTransform $inset, $inset))
    $geo.Transform = $g
    $brush = New-Object Windows.Media.SolidColorBrush $gold
    $pen = if ($px -le 32) { New-Object Windows.Media.Pen $brush, ([Math]::Max(0.6, $px / 32.0)) } else { $null }
    if ($pen) { $pen.LineJoin = [Windows.Media.PenLineJoin]::Round }
    $dc.DrawGeometry($brush, $pen, $geo)
    $dc.Close()
    $rt = New-Object Windows.Media.Imaging.RenderTargetBitmap $px, $px, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $rt.Render($dv)
    $src = if ($macTile) { $rt } else { New-Object Windows.Media.Imaging.FormatConvertedBitmap $rt, ([Windows.Media.PixelFormats]::Bgr24), $null, 0 }  # iOS: no alpha
    $enc = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($src))
    $ms = New-Object IO.MemoryStream
    $enc.Save($ms)
    return , $ms.ToArray()
}

# .icns: "icns" + total length, then entries of type + length + PNG data (big-endian lengths).
$types = [ordered]@{ icp4 = 16; icp5 = 32; icp6 = 64; ic07 = 128; ic08 = 256; ic09 = 512; ic10 = 1024; ic11 = 32; ic12 = 64; ic13 = 256; ic14 = 512 }
function BE([int]$v) { $b = [BitConverter]::GetBytes([uint32]$v); [Array]::Reverse($b); return , $b }
$body = New-Object IO.MemoryStream
$cache = @{}
foreach ($t in $types.Keys) {
    $px = $types[$t]
    if (-not $cache.ContainsKey($px)) { $cache[$px] = Render-Png $px $true }
    $data = $cache[$px]
    $tb = [Text.Encoding]::ASCII.GetBytes($t); $body.Write($tb, 0, 4)
    $len = BE ($data.Length + 8); $body.Write($len, 0, 4)
    $body.Write($data, 0, $data.Length)
}
New-Item -ItemType Directory -Force (Split-Path $Icns) | Out-Null
$out = New-Object IO.MemoryStream
$out.Write([Text.Encoding]::ASCII.GetBytes('icns'), 0, 4)
$tot = BE ($body.Length + 8); $out.Write($tot, 0, 4)
$body.WriteTo($out)
[IO.File]::WriteAllBytes($Icns, $out.ToArray())
"wrote $Icns ($([Math]::Round($out.Length / 1KB)) KB)"

if ($IosIcon) {
    New-Item -ItemType Directory -Force (Split-Path $IosIcon) | Out-Null
    [IO.File]::WriteAllBytes($IosIcon, (Render-Png 1024 $false))
    "wrote $IosIcon"
}
