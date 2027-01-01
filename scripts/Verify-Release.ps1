[CmdletBinding()]
param([switch]$SelfSigned,[switch]$ArtifactsOnly)
. "$PSScriptRoot/Signing.ps1"
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
$version=([xml](Get-Content -LiteralPath (Join-Path $root "Directory.Build.props") -Raw)).Project.PropertyGroup.Version
$name="MoneyFlow-$version-win-x64"
$artifacts=Join-Path $root "artifacts"
$folder=Join-Path $artifacts $name
$exe=Join-Path $folder "MoneyFlow.exe"
$msi=Join-Path $artifacts "$name.msi"
$zip=Join-Path $artifacts "$name.zip"
$head=(& git -C $root rev-parse HEAD)
if ($LASTEXITCODE -ne 0 -or (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -ne "$version+$head") {
    throw "Build version or Git commit mismatch."
}
$changes=& git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $changes) { throw "Release verification requires a clean checkout." }
$checks=Get-Content -LiteralPath (Join-Path $artifacts "SHA256SUMS.txt")
if ($checks.Count -ne (3+2*[int]$SelfSigned.IsPresent)) { throw "Invalid digest file or incorrect signing mode." }
if ($SelfSigned) {
    $feedHash=Get-MoneyFlowFileDigest (Join-Path $artifacts "MoneyFlow-update.txt")
    if ($checks -notcontains ($feedHash+"  MoneyFlow-update.txt")) { throw "Update file mismatch." }
    & pwsh.exe -NoProfile -File "$PSScriptRoot/Test-Update.ps1"
    if ($LASTEXITCODE -ne 0) { throw "The application update checks failed." }
}
if ($SelfSigned -and $checks -notcontains ($moneyFlowLocalHash+"  MoneyFlow-Signer.cer")) {
    throw "Missing or incorrect signer digest."
}
Assert-MoneyFlowSignature -File $exe -LocalSigner:$SelfSigned
Assert-MoneyFlowSignature -File $msi -LocalSigner:$SelfSigned
$scan=Join-Path $artifacts ("audit-"+[guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $scan | Out-Null
function Get-MoneyFlowStreamHash([IO.Stream]$Stream) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Stream)).Replace("-","") }
    finally { $Stream.Dispose(); $sha.Dispose() }
}
foreach ($file in @($exe,$zip,$msi)) {
    $target=Join-Path $scan ([IO.Path]::GetFileName($file))
    Copy-Item -LiteralPath $file -Destination $target
    $hash=Get-MoneyFlowStreamHash ([IO.File]::OpenRead($target))
    if ($checks -notcontains ($hash+"  "+[IO.Path]::GetFileName($file))) { throw "Digest mismatch $file" }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive=[IO.Compression.ZipFile]::OpenRead($zip)
try {
    if ($archive.Entries.Count -ne 18) { throw "Incorrect ZIP file count." }
    foreach($file in Get-ChildItem -LiteralPath $folder -File -Recurse) {
        $relative=$file.FullName.Substring($folder.Length+1).Replace('\','/')
        $item=$archive.GetEntry($relative)
        if (!$item -or (Get-MoneyFlowStreamHash ($item.Open())) -ne (Get-MoneyFlowStreamHash ([IO.File]::OpenRead($file.FullName)))) {
            throw "Archive mismatch $relative"
        }
    }
} finally { $archive.Dispose() }
Write-Output "Release digests and ZIP verified for commit $head."
& powershell.exe -NoProfile -File (Join-Path $PSScriptRoot "SecurityAudit.ps1") -Directory $scan
if ($LASTEXITCODE -ne 0) { throw "Release security checks failed." }
if ($ArtifactsOnly) {
    Write-Output "Artifact checks complete. No installer lifecycle tests were run by this command."
} else {
    & "$PSScriptRoot/Test-Installer.ps1"
    Write-Output "Installation and installed executable checks passed."
}
