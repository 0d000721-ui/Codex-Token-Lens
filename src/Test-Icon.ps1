$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore
$source=Get-Content -LiteralPath "$PSScriptRoot\installer\manage.html" -Raw -Encoding UTF8
$dashboard=Get-Content -LiteralPath "$PSScriptRoot\index.html" -Raw -Encoding UTF8
$mark=[regex]::Match($source,'<svg class="mark".*?</svg>').Value
if (!$mark -or !$dashboard.Contains($mark.Replace('class="mark"','class="logo"'))) {throw 'Header icons differ'}

$temp=[IO.Path]::GetTempFileName()
try {
    & "$PSScriptRoot\New-Icon.ps1" -Destination $temp
    if ((Get-FileHash -LiteralPath $temp).Hash -ne (Get-FileHash -LiteralPath "$PSScriptRoot\meter.ico").Hash) {
        throw 'Stale meter.ico, rebuild with New-Icon.ps1'
    }
    $stream=[IO.File]::OpenRead($temp)
    try {
        $decoder=[Windows.Media.Imaging.IconBitmapDecoder]::new($stream,'PreservePixelFormat','OnLoad')
        $sizes=foreach($frame in $decoder.Frames) {
            if ($frame.PixelWidth -ne $frame.PixelHeight) {throw 'Non-square icon frame'}
            $frame.PixelWidth
        }
        if (($sizes -join ',') -ne '16,20,24,32,48,64,128,256') {throw "Unexpected sizes: $sizes"}
    } finally {$stream.Dispose()}
} finally {Remove-Item -LiteralPath $temp}
"Verified both headers and meter.ico sizes: $sizes"
