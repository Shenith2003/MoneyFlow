[CmdletBinding()]
param([string]$SigningThumbprint,[string]$TimestampUrl,[switch]$SelfSigned)
$ErrorActionPreference="Stop"
. "$PSScriptRoot/Signing.ps1"
if ($SelfSigned -and ($PSBoundParameters.ContainsKey("SigningThumbprint") -or $PSBoundParameters.ContainsKey("TimestampUrl"))) {
    throw "Choose one signing mode."
}
$root=Split-Path $PSScriptRoot -Parent
$version=([xml](Get-Content -LiteralPath (Join-Path $root "Directory.Build.props") -Raw)).Project.PropertyGroup.Version
if ($version -ne "1.2.0") { throw "Set a unique product code and increasing Windows Installer version before packaging a new release." }
$name="MoneyFlow-$version-win-x64"
$folder=Join-Path $root "artifacts/$name"
$tools=Join-Path $root "artifacts/installer-tools"
$exe=Join-Path $folder 'MoneyFlow.exe'
$msi=Join-Path $root "artifacts/$name.msi"
$ui=Join-Path $tools ".wix/extensions/WixToolset.UI.wixext/5.0.2/wixext5/WixToolset.UI.wixext.dll"
$wix=Join-Path $tools 'wix.exe'
$kit=Join-Path $tools '.store/wix/5.0.2/wix/5.0.2'
$icon=Join-Path $root "MoneyFlow.Desktop/MoneyFlow.ico"
if (($PSBoundParameters.ContainsKey("SigningThumbprint") -or $PSBoundParameters.ContainsKey("TimestampUrl")) -and
    ($SigningThumbprint -notmatch '^[0-9a-fA-F]{40}$' -or $TimestampUrl -notmatch '^https?://')) {
    throw "Supply both a trusted certificate thumbprint and timestamp service URL."
}
$head=(& git -C $root rev-parse HEAD)
if ($LASTEXITCODE -ne 0 -or (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -ne "$version+$head") {
    throw "The application must be built from the current release commit."
}
if (!(Test-Path -LiteralPath $wix)) {
    & dotnet tool install wix --version 5.0.2 --tool-path $tools --allow-roll-forward --source https://api.nuget.org/v3/index.json
    if ($LASTEXITCODE -ne 0) { throw "WiX restore failed." }
}
if ((Get-MoneyFlowFileDigest "$kit/wix.5.0.2.nupkg") -ne 'F30EF0C74E2A986126539C5780BE93AC24E8136EAF723B1937B26272703AE173' -or
    (Get-MoneyFlowFileDigest "$kit/tools/net6.0/any/wix.dll") -ne '3E7E0BB70C7D945F2ADA2E902DDB5F36E99075A7B065DE5499B9CD92AA6DB117') {
    throw "Unexpected WiX package or tool."
}
if (!(Test-Path -LiteralPath $ui)) {
    Push-Location $tools
    try {
        & $wix extension add WixToolset.UI.wixext/5.0.2
        if ($LASTEXITCODE -ne 0) { throw "WiX UI restore failed." }
    } finally { Pop-Location }
}
if ((Get-MoneyFlowFileDigest $ui) -ne '5CE7F958B6A2B57BCB98C19615C5A3DA46976A6E78A6AF055FDEF99E9E9E8F06') {
    throw "Unexpected WiX UI extension."
}
$stage=Join-Path $tools ("build-"+[guid]::NewGuid().ToString('N')+".msi")
& $wix build -arch x64 -ext $ui -d "AppFolder=$folder" -d "IconFile=$icon" -d "ReleaseName=$version" -d "ProductCode=53079F0E-11BD-457B-B6B5-ECF57E72B96E" -d "ProductVersion=$version" -pdbtype none -out $stage (Join-Path $root "installer/MoneyFlow.wxs")
if ($LASTEXITCODE -ne 0) { throw "Windows Installer build or validation failed." }
# Windows Installer COM can hold a read handle until its host exits.
# Finish the read-only checks in a child process before SignTool opens the MSI.
& powershell.exe -NoProfile -File "$PSScriptRoot/Test-Wizard.ps1" -Installer $stage
if ($LASTEXITCODE -ne 0) { throw "Installer wizard verification failed." }
if ($SelfSigned -or $SigningThumbprint) {
    Assert-MoneyFlowSignature -File $exe -LocalSigner:$SelfSigned
    Set-MoneyFlowSignature -File $stage -Thumbprint $SigningThumbprint -Timestamp $TimestampUrl -LocalSigner:$SelfSigned
} else { Write-Warning "Unsigned installer." }
Move-Item -LiteralPath $stage -Destination $msi -Force
$files=@($msi,"$folder.zip",$exe)
if ($SelfSigned) { $files+=$moneyFlowCertificate }
$digests=foreach($file in $files) {
    $line=(Get-MoneyFlowFileDigest $file)+"  "+[IO.Path]::GetFileName($file)
    if ($file -eq $msi) { $line | Set-Content -LiteralPath "$msi.sha256" -Encoding ASCII }
    $line
}
$digests | Set-Content -LiteralPath (Join-Path $root "artifacts/SHA256SUMS.txt") -Encoding ASCII
$digests
