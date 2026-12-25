param([string]$Destination = (Join-Path $PSScriptRoot 'meter.ico'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore

# Both SVG headers use a 32-unit viewBox.
$html=Get-Content -LiteralPath "$PSScriptRoot\installer\manage.html" -Raw -Encoding UTF8
$mark=[regex]::Match($html,'<svg class="mark".*?</svg>').Value
$paths=[regex]::Matches($mark,'<path fill="([^"]+)" d="([^"]+)"/>')
if ($paths.Count -ne 2) {throw 'Missing bubble or bars in manager logo'}
$sizes=16,20,24,32,48,64,128,256
$frames=foreach($size in $sizes) {
    $visual=[Windows.Media.DrawingVisual]::new()
    $dc=$visual.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($size/32,$size/32))
    foreach($path in $paths) {
        $dc.DrawGeometry([Windows.Media.Brush]$path.Groups[1].Value,$null,[Windows.Media.Geometry]::Parse($path.Groups[2].Value))
    }
    $dc.Close()
    $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    $png=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $frame=[IO.MemoryStream]::new()
    $png.Save($frame)
    ,$frame.ToArray()
    $frame.Dispose()
}

$icon=[IO.MemoryStream]::new()
$writer=[IO.BinaryWriter]::new($icon)
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Count)
$offset=6+16*$sizes.Count
for($i=0; $i -lt $sizes.Count; $i++) {
    # ICO uses 0 for 256 pixels, then two reserved/palette bytes.
    $writer.Write([byte]($sizes[$i] % 256))
    $writer.Write([byte]($sizes[$i] % 256))
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([int32]$frames[$i].Length)
    $writer.Write([int32]$offset)
    $offset+=$frames[$i].Length
}
foreach($frame in $frames) {$writer.Write($frame)}
[IO.File]::WriteAllBytes($Destination,$icon.ToArray())
$writer.Dispose()
