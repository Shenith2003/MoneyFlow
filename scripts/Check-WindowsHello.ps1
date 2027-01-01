# Check the Windows API used by MoneyFlow, without opening a ledger or asking
# anyone to authenticate. Run with Windows PowerShell 5.1 on this device.
# https://learn.microsoft.com/en-us/uwp/api/windows.security.credentials.ui.userconsentverifier.checkavailabilityasync
# A successful check reports device availability only. It never proves identity.
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($env:OS -ne 'Windows_NT') { throw 'This check requires Windows.' }
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    # The .NET Framework in Windows PowerShell provides the WinRT projection.
    $hostPath = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    & $hostPath -NoProfile -NonInteractive -File $PSCommandPath
    if ($LASTEXITCODE -ne 0) { throw 'The Windows PowerShell availability check failed.' }
    return
}

$build = [Environment]::OSVersion.Version.Build
if ($build -lt 22000) {
    Write-Output "Windows build $build uses the MoneyFlow password or PIN fallback."
    return
}

Add-Type -AssemblyName System.Runtime.WindowsRuntime
$verifier = [Windows.Security.Credentials.UI.UserConsentVerifier,Windows.Security.Credentials.UI,ContentType=WindowsRuntime]
$resultType = [Windows.Security.Credentials.UI.UserConsentVerifierAvailability,Windows.Security.Credentials.UI,ContentType=WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and
    $_.GetGenericArguments().Length -eq 1 -and $_.GetParameters().Length -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
}
if (@($asTask).Count -ne 1) { throw 'The WinRT task adapter is unavailable.' }
$operation = $verifier::CheckAvailabilityAsync()
$task = $asTask.MakeGenericMethod([Type[]]@($resultType)).Invoke($null, @($operation))
if (!$task.Wait(15000)) { throw 'Windows Hello availability did not respond within 15 seconds.' }
$result = $task.GetAwaiter().GetResult().ToString()
if ($result -notin @('Available','DeviceNotPresent','NotConfiguredForUser','DisabledByPolicy','DeviceBusy')) {
    throw 'Windows reported an unknown verification capability.'
}
Write-Output "Windows build $build reported Windows Hello availability $result."
Write-Output 'Availability only. No sign-in, enrollment or MoneyFlow unlock was attempted.'
