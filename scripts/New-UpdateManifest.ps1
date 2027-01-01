# PowerShell 7 on Windows. Only sign the final, verified release from this checkout.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
. "$PSScriptRoot/Signing.ps1"
$root=Split-Path $PSScriptRoot -Parent
$version=([xml](Get-Content -Raw -LiteralPath "$root/Directory.Build.props")).Project.PropertyGroup.Version
if($version -notmatch '^\d+\.\d+\.\d+$'){throw 'A stable three-part version is required.'}
$name="MoneyFlow-$version-win-x64"
$msi=Join-Path $moneyFlowArtifacts "$name.msi"
$exe=Join-Path $moneyFlowArtifacts "$name/MoneyFlow.exe"
$head=& git -C $root rev-parse HEAD
if($LASTEXITCODE -ne 0 -or (Get-Item $exe).VersionInfo.ProductVersion -ne "$version+$head"){throw 'Release commit mismatch.'}
$lines=Get-Content -LiteralPath (Join-Path $moneyFlowArtifacts 'SHA256SUMS.txt')
$hash=Get-MoneyFlowFileDigest $msi
if($lines -notcontains "$hash  $name.msi"){throw 'Unexpected MSI checksum.'}
Assert-MoneyFlowSignature -File $msi -LocalSigner
$cert=Get-Item -LiteralPath "Cert:\CurrentUser\My\$moneyFlowLocalThumbprint"
if($cert.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256) -ne $moneyFlowLocalHash){throw 'Unexpected signer.'}
$payload=@('MoneyFlow-win-x64-v1',$version,$hash) -join [char]10
$data=[Text.Encoding]::ASCII.GetBytes($payload)
$rsa=[Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
try {
    $signature=$rsa.SignData($data,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    if(!$rsa.VerifyData($data,$signature,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)){
        throw 'Failed signing the update descriptor.'
    }
} finally { $rsa.Dispose() }
$manifest=@($payload,[Convert]::ToBase64String($cert.RawData),[Convert]::ToBase64String($signature)) -join [char]10
[IO.File]::WriteAllText((Join-Path $moneyFlowArtifacts 'MoneyFlow-update.txt'),$manifest,[Text.Encoding]::ASCII)
$sums=Join-Path $moneyFlowArtifacts 'SHA256SUMS.txt'
$entry=(Get-MoneyFlowFileDigest (Join-Path $moneyFlowArtifacts 'MoneyFlow-update.txt'))+'  MoneyFlow-update.txt'
@($lines | Where-Object { $_ -notmatch '  MoneyFlow-update\.txt$' }) + $entry | Set-Content -LiteralPath $sums -Encoding ASCII
Write-Output "Signed update descriptor for $version"
