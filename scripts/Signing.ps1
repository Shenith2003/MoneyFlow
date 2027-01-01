# Shared by packaging and verification. Pin the DER bytes, never change Windows trust.
$moneyFlowArtifacts=Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts'
$moneyFlowCertificate=Join-Path $moneyFlowArtifacts 'MoneyFlow-Signer.cer'
$moneyFlowLocalThumbprint='0F98A0F48E26B0DD405B809D783171D82BFB0D15'
$moneyFlowLocalHash='cbbaf5b0b1b1f278cedb9307b768e9d714e63d166e93e4bb3ccc61cbdcd8852f'

function Get-MoneyFlowFileDigest([string]$File) {
    $sha=[Security.Cryptography.SHA256]::Create()
    $handle=[IO.File]::OpenRead($File)
    try { return [BitConverter]::ToString($sha.ComputeHash($handle)).Replace("-","") }
    finally { $handle.Dispose(); $sha.Dispose() }
}

function Resolve-MoneyFlowSignTool {
    $pattern=[IO.Path]::Combine([Environment]::GetFolderPath("ProgramFilesX86"),'Windows Kits\10\bin','*\x64\signtool.exe')
    $tool=Get-ChildItem -Path $pattern -File | Sort-Object FullName -Descending | Select-Object -First 1
    if (!$tool) { throw 'Install Windows SDK x64 SignTool.' }
    return $tool.FullName
}

function Resolve-MoneyFlowVerifier {
    $tools=Join-Path $moneyFlowArtifacts 'signing-tools'
    $name='osslsigncode-2.17-windows-amd64'
    $archive=Join-Path $tools "$name.zip"
    $verifier=Join-Path $tools "bin\$name\osslsigncode.exe"
    if (!(Test-Path -LiteralPath $verifier -PathType Leaf)) {
        New-Item -ItemType Directory -Path $tools -Force | Out-Null
        if (!(Test-Path -LiteralPath $archive -PathType Leaf)) {
            $client=New-Object Net.WebClient
            try { $client.DownloadFile("https://github.com/mtrojnar/osslsigncode/releases/download/2.17/$name.zip",$archive) }
            finally { $client.Dispose() }
        }
        if ((Get-MoneyFlowFileDigest $archive) -ne '56033c86141ecca9d27dd73d88980a8fea7232d19b01f32001128866b806c492') {
            throw 'Unexpected osslsigncode package.'
        }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($archive,(Join-Path $tools 'bin'))
    }
    if ((Get-MoneyFlowFileDigest $verifier) -ne 'd5894058ea9600c894ad7558188b5fe4dcb8c0afa9436c0e03f33ea1eb127dad') {
        throw 'Unexpected signature verifier.'
    }
    return $verifier
}

function Assert-MoneyFlowSignature([string]$File,[switch]$LocalSigner) {
    if (!$LocalSigner) {
        $tool=Resolve-MoneyFlowSignTool
        & $tool verify /pa /all /tw $File
        if ($LASTEXITCODE -ne 0) { throw "Trusted signature verification failed for $File." }
        return
    }
    if ((Get-MoneyFlowFileDigest $moneyFlowCertificate) -ne $moneyFlowLocalHash) {
        throw 'Unexpected MoneyFlow signing certificate.'
    }
    $verifier=Resolve-MoneyFlowVerifier
    $roots=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Git\mingw64\etc\ssl\certs\ca-bundle.crt'
    if (!(Test-Path -LiteralPath $roots -PathType Leaf)) { throw 'Git for Windows CA bundle required for timestamp verification.' }
    $pem=Join-Path $moneyFlowArtifacts 'signing-tools\signer.pem'
    $body=[Convert]::ToBase64String([IO.File]::ReadAllBytes($moneyFlowCertificate),[Base64FormattingOptions]::InsertLineBreaks)
    [IO.File]::WriteAllLines($pem,@('-----BEGIN CERTIFICATE-----',$body,'-----END CERTIFICATE-----'),[Text.Encoding]::ASCII)
    $result=& $verifier verify -CAfile $pem -TSA-CAfile $roots -require-leaf-hash "sha256:$moneyFlowLocalHash" -in $File
    if ($LASTEXITCODE -ne 0 -or $result -notcontains 'Leaf hash match: ok' -or
        $result -notcontains 'Timestamp Server Signature verification: ok' -or
        $result -notcontains 'Signature verification: ok' -or $result -notcontains 'Number of verified signatures: 1') {
        throw "Pinned signature or timestamp failed for $File."
    }
    Write-Output "Verified pinned self-signed certificate, signature and timestamp for $([IO.Path]::GetFileName($File))."
}

function Set-MoneyFlowSignature([string]$File,[string]$Thumbprint,[string]$Timestamp,[switch]$LocalSigner) {
    if ($LocalSigner) {
        $Thumbprint=$moneyFlowLocalThumbprint
        $Timestamp='http://timestamp.digicert.com'
        $store=[Security.Cryptography.X509Certificates.X509Store]::new('My','CurrentUser')
        try {
            $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
            $matchesById=$store.Certificates.Find('FindByThumbprint',$Thumbprint,$false)
            if ($matchesById.Count -ne 1 -or !$matchesById[0].HasPrivateKey) {
                throw 'The local MoneyFlow signing identity is unavailable in CurrentUser\My.'
            }
            # RawData is the public DER certificate alone.
            [IO.File]::WriteAllBytes($moneyFlowCertificate,$matchesById[0].RawData)
        } finally { $store.Close() }
        if ((Get-MoneyFlowFileDigest $moneyFlowCertificate) -ne $moneyFlowLocalHash) {
            throw 'Incorrect certificate in the local signing store.'
        }
    }
    $tool=Resolve-MoneyFlowSignTool
    & $tool sign /sha1 $Thumbprint /fd SHA256 /tr $Timestamp /td SHA256 /d MoneyFlow $File
    if ($LASTEXITCODE -ne 0) { throw "Signing failed for $File." }
    Assert-MoneyFlowSignature -File $File -LocalSigner:$LocalSigner
}
