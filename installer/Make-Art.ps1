# Rebuild the two 24-bit Windows Installer bitmaps from the app's vector mark.
# The text is provided by native controls so Windows can scale it independently.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

function New-ArtBrush([string]$Color) {
    [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($Color))
}
function New-ArtGradient([string]$Start, [string]$End, [double]$Angle) {
    [Windows.Media.LinearGradientBrush]::new(
        [Windows.Media.ColorConverter]::ConvertFromString($Start),
        [Windows.Media.ColorConverter]::ConvertFromString($End), $Angle)
}
function Add-ArtPath([string]$Color, [string]$Data) {
    $dc.DrawGeometry((New-ArtBrush $Color), $null, [Windows.Media.Geometry]::Parse($Data))
}
function Add-ArtLogo([double]$X, [double]$Y, [double]$Size) {
    $dc.PushTransform([Windows.Media.TranslateTransform]::new($X,$Y))
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($Size/32,$Size/32))
    $dc.DrawRoundedRectangle([Windows.Media.Brushes]::White,$null,[Windows.Rect]::new(0,0,32,32),8,8)
    $dc.PushTransform([Windows.Media.TranslateTransform]::new(3,4))
    Add-ArtPath '#08735F' 'M2,22 L2,10 L8,5 L14,11 L24,1 L24,9 L14,19 L8,13 L8,22Z M14,23 L24,13 L24,20 L21,23Z'
    $dc.Pop()
    $dc.Pop()
    $dc.Pop()
}

foreach ($kind in 'Dialog','Banner') {
    # WixUI's 370 x 234 and 370 x 44 dialog units correspond to 493 x 312 and 493 x 58 pixels.
    $height = if ($kind -eq 'Dialog') { 312 } else { 58 }
    $visual = [Windows.Media.DrawingVisual]::new()
    $dc = $visual.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new(2,2))
    $dc.DrawRectangle([Windows.Media.Brushes]::White, $null, [Windows.Rect]::new(0,0,493,$height))
    if ($kind -eq 'Dialog') {
        $dc.DrawRectangle((New-ArtGradient '#0A826F' '#063D3A' 68), $null, [Windows.Rect]::new(0,0,155,312))
        $dc.PushClip([Windows.Media.RectangleGeometry]::new([Windows.Rect]::new(0,0,155,312)))
        Add-ArtPath '#244DDCB4' 'M0,0 H155 V12 C103,18 63,62 0,51Z'
        Add-ArtPath '#2114CDB3' 'M0,192 C61,199 85,169 155,137 V312 H0Z'
        Add-ArtPath '#20ABF4D2' 'M0,215 C76,194 90,247 155,169 V312 H0Z'
        Add-ArtPath '#BC08735F' 'M0,220 C67,235 76,265 155,219 V312 H0Z'
        Add-ArtPath '#70062F38' 'M0,259 C40,290 102,244 155,251 V312 H0Z'
        foreach ($i in 0..18) {
            $dc.PushTransform([Windows.Media.TranslateTransform]::new(0,$i*4.5))
            $dc.DrawGeometry($null,[Windows.Media.Pen]::new((New-ArtBrush '#3EBEF9E4'),0.7),
                [Windows.Media.Geometry]::Parse('M-5,211 C58,238 121,204 167,133'))
            $dc.Pop()
        }
        $dc.PushTransform([Windows.Media.RotateTransform]::new(-12,77,117))
        $dc.DrawRoundedRectangle((New-ArtBrush '#2E9AF8D6'),$null,[Windows.Rect]::new(34,73,77,77),19,19)
        $dc.Pop()
        Add-ArtLogo 42 81 70
        $dc.Pop()
    } else {
        Add-ArtPath '#E1F5EF' 'M367,58 C408,49 403,11 446,0 H493 V58Z'
        Add-ArtPath '#B2EDDB' 'M384,58 C425,46 413,23 459,0 H493 V58Z'
        Add-ArtPath '#08735F' 'M402,58 C437,40 423,16 470,0 H493 V58Z'
        Add-ArtLogo 447 12 34
    }
    $dc.Close()
    $render = [Windows.Media.Imaging.RenderTargetBitmap]::new(986,$height*2,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $render.Render($visual)
    $rgb = [Windows.Media.Imaging.FormatConvertedBitmap]::new($render,[Windows.Media.PixelFormats]::Bgr24,$null,0)
    $encoder = [Windows.Media.Imaging.BmpBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($rgb))
    $out = [IO.File]::Create((Join-Path $PSScriptRoot "MoneyFlow$kind.bmp"))
    try { $encoder.Save($out) } finally { $out.Dispose() }
}
