# Isolated Windows virtual-printer test. No live MoneyFlow data or print dialog.
# This exercises Windows' built-in driver separately from MoneyFlow's PDF exporter.
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'This check requires Windows.' }
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    $hostPath = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    & $hostPath -NoProfile -NonInteractive -File $PSCommandPath
    if ($LASTEXITCODE -ne 0) { throw 'The Windows virtual-printer check failed.' }
    return
}

function Assert-LocalPdfQueue {
    $queues = @(Get-CimInstance -ClassName Win32_Printer -Filter "Name = 'Microsoft Print to PDF'")
    if ($queues.Count -ne 1 -or $queues[0].Name -ne 'Microsoft Print to PDF' -or
        $queues[0].DriverName -ne 'Microsoft Print To PDF' -or $queues[0].PortName -ne 'PORTPROMPT:' -or
        $queues[0].Local -ne $true -or $queues[0].Network -ne $false -or $queues[0].Shared -ne $false -or
        $queues[0].WorkOffline -ne $false -or $queues[0].SystemName -ne [Environment]::MachineName) {
        throw 'An unshared local Microsoft Print to PDF queue on PORTPROMPT: is required. No print job was submitted.'
    }
}

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$pdfType = [Windows.Data.Pdf.PdfDocument,Windows.Data.Pdf,ContentType=WindowsRuntime]
$fileType = [Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime]
$streamType = [Windows.Storage.Streams.InMemoryRandomAccessStream,Windows.Storage.Streams,ContentType=WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and
    $_.GetGenericArguments().Length -eq 1 -and $_.GetParameters().Length -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
}
$asActionTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and !$_.IsGenericMethod -and $_.GetParameters().Length -eq 1
}
$asStream = [IO.WindowsRuntimeStreamExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsStreamForRead' -and $_.GetParameters().Length -eq 1
}
function Wait-PdfResult($operation, [type]$type) {
    $task = $asTask.MakeGenericMethod([Type[]]@($type)).Invoke($null, @($operation))
    if (!$task.Wait(15000)) { throw 'Windows PDF verification timed out.' }
    return $task.GetAwaiter().GetResult()
}

Assert-LocalPdfQueue
$root = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
if ($root -notmatch '^[A-Za-z]:\\' -or [IO.DriveInfo]::new([IO.Path]::GetPathRoot($root)).DriveType -ne 'Fixed') {
    throw 'A local workspace on a fixed drive is required.'
}
$folder = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts'))
if ($folder.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'The artifacts directory must be local.' }
$path = Join-Path $folder.FullName ('virtual-print-' + [guid]::NewGuid().ToString('N') + '.pdf')
if ($path.Length -ge 248 -or (Test-Path -LiteralPath $path)) { throw 'Cannot create a unique local PDF path.' }

$job = [Drawing.Printing.PrintDocument]::new()
$font = [Drawing.Font]::new('Consolas', 12)
try {
    # StandardPrintController suppresses the status window. Set the file explicitly
    # so the port monitor never opens its Save As dialog.
    $job.PrintController = [Drawing.Printing.StandardPrintController]::new()
    $job.DocumentName = 'MoneyFlow synthetic statement'
    $settings = $job.PrinterSettings
    $settings.PrinterName = 'Microsoft Print to PDF'
    $settings.PrintToFile = $true
    $settings.PrintFileName = $path
    $settings.Copies = 1
    $state = @{ Page = 0 }
    $job.add_PrintPage({
        param($sender, $eventArgs)
        $state.Page++
        $text = "MoneyFlow    Sample statement    Page $($state.Page) of 2`n`n"
        $text += "Date         Description                   Amount`n"
        foreach ($row in 1..10) {
            $index = ($state.Page - 1) * 10 + $row
            $text += ("2025-03-{0:00}   Synthetic entry {0:00}             {1,6}.00`n" -f $index, ($index * 10))
        }
        $eventArgs.Graphics.DrawString($text, $font, [Drawing.Brushes]::Black, [single]55, [single]55)
        $eventArgs.HasMorePages = $state.Page -lt 2
    })
    Assert-LocalPdfQueue
    if (!$settings.IsValid -or $settings.PrinterName -ne 'Microsoft Print to PDF' -or
        !$settings.PrintToFile -or $settings.PrintFileName -cne $path) {
        throw 'The exact printer and file destination could not be confirmed.'
    }
    $job.Print()
}
finally {
    $font.Dispose()
    $job.Dispose()
}

# The spooler may finish writing after Print returns. Validate the file structure,
# then open and rasterize both pages using the Windows PDF reader.
$timer = [Diagnostics.Stopwatch]::StartNew()
do {
    if ($timer.Elapsed.TotalSeconds -gt 30) { throw 'No complete PDF was produced within 30 seconds.' }
    Start-Sleep -Milliseconds 200
    try { $bytes = [IO.File]::ReadAllBytes($path) }
    catch [IO.IOException] { continue }
    if ($bytes.Length -gt 1024 -and [Text.Encoding]::ASCII.GetString($bytes, 0, 5) -eq '%PDF-' -and
        [Text.Encoding]::ASCII.GetString($bytes, $bytes.Length - 64, 64).Contains('%%EOF')) { break }
} while ($true)

$file = Wait-PdfResult ($fileType::GetFileFromPathAsync($path)) $fileType
$pdf = Wait-PdfResult ($pdfType::LoadFromFileAsync($file)) $pdfType
if ($pdf.PageCount -ne 2) { throw "The virtual printer produced $($pdf.PageCount) pages instead of two." }
foreach ($index in 0, 1) {
    $page = $pdf.GetPage($index)
    $buffer = $streamType::new()
    try {
        $render = $asActionTask.Invoke($null, @($page.RenderToStreamAsync($buffer)))
        if (!$render.Wait(15000)) { throw 'Page rendering timed out.' }
        $buffer.Seek(0)
        $stream = $asStream.Invoke($null, @($buffer))
        $bitmap = [Drawing.Bitmap]::new($stream)
        try {
            $ink = 0
            for ($y = 0; $y -lt $bitmap.Height -and $ink -lt 50; $y += 4) {
                for ($x = 0; $x -lt $bitmap.Width; $x += 4) {
                    if ($bitmap.GetPixel($x, $y).GetBrightness() -lt 0.5) { $ink++ }
                }
            }
            if ($ink -lt 50) { throw "The virtual printer produced an empty page at index $index." }
        }
        finally { $bitmap.Dispose(); $stream.Dispose() }
    }
    finally { $buffer.Dispose(); $page.Dispose() }
}
Write-Output "PASS Microsoft Print to PDF produced two readable nonblank pages ($($bytes.Length) bytes)."
Write-Output $path
