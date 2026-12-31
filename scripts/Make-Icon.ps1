# Render the original WPF brand mark into the Windows executable icon.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$visual=[Windows.Media.DrawingVisual]::new()
$dc=$visual.RenderOpen()
$dc.PushTransform([Windows.Media.ScaleTransform]::new(8,8))
$green=[Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(8,115,95))
$dc.DrawRoundedRectangle($green,$null,[Windows.Rect]::new(0,0,32,32),8,8)
$dc.PushTransform([Windows.Media.TranslateTransform]::new(3,4))
$dc.DrawGeometry([Windows.Media.Brushes]::White,$null,[Windows.Media.Geometry]::Parse("M2,22 L2,10 L8,5 L14,11 L24,1 L24,9 L14,19 L8,13 L8,22Z M14,23 L24,13 L24,20 L21,23Z"))
$dc.Close()
$bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new(256,256,96,96,[Windows.Media.PixelFormats]::Pbgra32)
$bitmap.Render($visual)
$png=[Windows.Media.Imaging.PngBitmapEncoder]::new()
$png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
$bytes=[IO.MemoryStream]::new()
$png.Save($bytes)
$icon=Join-Path (Split-Path $PSScriptRoot -Parent) "MoneyFlow.Desktop/MoneyFlow.ico"
$writer=[IO.BinaryWriter]::new([IO.File]::Create($icon))
try {
    $writer.Write([byte[]](0,0,1,0,1,0,0,0,0,0,1,0,32,0))
    $writer.Write([int]$bytes.Length)
    $writer.Write([int]22)
    $writer.Write($bytes.ToArray())
} finally { $writer.Dispose(); $bytes.Dispose() }
