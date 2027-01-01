# Exercise the actual MoneyFlow client, without starting an installer or loading a ledger.
[CmdletBinding()]
param([switch]$Published)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$version=([xml](Get-Content -Raw -LiteralPath "$root/Directory.Build.props")).Project.PropertyGroup.Version
[void][Reflection.Assembly]::LoadFrom("$root/MoneyFlow.Infrastructure/bin/Release/net10.0/MoneyFlow.Infrastructure.dll")
$bytes=[IO.File]::ReadAllBytes("$root/artifacts/MoneyFlow-update.txt")
$release=[MoneyFlow.Infrastructure.ReleaseUpdate]::Parse($bytes)
if ($release.Version.ToString() -ne $version -or !$release.IsNewer([version]'1.3.0') -or
    $release.IsNewer([version]$version) -or $release.IsNewer([version]'999.1.1')) { throw 'Version gating failed.' }
$file=[IO.File]::OpenRead("$root/artifacts/$($release.InstallerName)")
try { $release.VerifyInstaller($file) } finally { $file.Dispose() }
$changed=[Text.Encoding]::ASCII.GetString($bytes).Split([char]10)
foreach ($i in 1,2,3,4) {
    $copy=$changed.Clone()
    if ($i -eq 1) { $copy[$i]='9.9.9' }
    else { $copy[$i]=$(if ($copy[$i][0] -ceq 'A'){'B'}else{'A'})+$copy[$i].Substring(1) }
    $accepted=$false
    try {
        [void][MoneyFlow.Infrastructure.ReleaseUpdate]::Parse([Text.Encoding]::ASCII.GetBytes(($copy -join [char]10)))
        $accepted=$true
    } catch [IO.InvalidDataException] { }
    if ($accepted){ throw "Accepted inconsistent update field $i." }
}
$accepted=$false
$invalid=[IO.MemoryStream]::new([byte[]](1,2,3))
try { $release.VerifyInstaller($invalid); $accepted=$true }
catch [IO.InvalidDataException] { }
finally { $invalid.Dispose() }
if ($accepted){throw 'Accepted an unrelated installer.'}
Write-Output 'PASS update signature, version policy, pinned certificate, MSI digest and rejection cases.'
if($Published) {
    $timeout=[Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(6))
    try {
        $response=[MoneyFlow.Infrastructure.ReleaseUpdate]::LatestAsync($timeout.Token).GetAwaiter().GetResult()
        if($response.Item1.Version -ne $release.Version -or
            [Convert]::ToBase64String($response.Item2) -cne [Convert]::ToBase64String($bytes)){ throw 'Unexpected published release.' }
        $folder=New-Item -ItemType Directory -Path "$root/artifacts/update-$([guid]::NewGuid().ToString('N'))"
        [void]$response.Item1.DownloadAsync($folder.FullName,$response.Item2,$timeout.Token).GetAwaiter().GetResult()
        Write-Output "PASS production feed and full verified download of $($release.InstallerName)."
    } finally { $timeout.Dispose() }
}
