[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Executable)
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
$result=Join-Path $root "artifacts/smoke/result.txt"
if (Test-Path -LiteralPath $result) { Remove-Item -LiteralPath $result }
$failure=Join-Path $root "smoke-error.txt"
if (Test-Path -LiteralPath $failure) { Remove-Item -LiteralPath $failure }
$binary=(Resolve-Path -LiteralPath $Executable).Path
$proc=Start-Process -FilePath $binary -ArgumentList "--smoke" -WorkingDirectory $root -WindowStyle Hidden -PassThru
if (!$proc.WaitForExit(900000)) {
    $proc.Kill()
    throw "MoneyFlow sample test exceeded fifteen minutes."
}
$proc.Refresh()
if ($proc.ExitCode -ne 0 -or !(Test-Path -LiteralPath $result)) {
    throw "MoneyFlow sample failed. Check artifacts/smoke/result.txt and smoke-error.txt."
}
$report=Get-Content -LiteralPath $result -Raw -Encoding UTF8
if (!$report.StartsWith("PASS ")) { throw $report }
Write-Output $report
