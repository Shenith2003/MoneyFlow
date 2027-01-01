[CmdletBinding()]
param()
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
$name="MoneyFlow-$(([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version)-win-x64"
$out=Join-Path $root "artifacts/$name"
$zip=Join-Path $root "artifacts/$name.zip"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Read-MoneyFlowDigest([System.IO.Stream]$Stream) {
    $sha=[System.Security.Cryptography.SHA256]::Create()
    try {
        return [BitConverter]::ToString($sha.ComputeHash($Stream)).Replace("-","")
    } finally { $sha.Dispose(); $Stream.Dispose() }
}

# Allow only the published program, user-facing documentation and schema references.
$allowed=@("MoneyFlow.exe","README.md","ARCHITECTURE.md","CHANGELOG.md","DEVELOPMENT_STATUS.md",
    "docs/WindowsHello.md","docs/GoogleDrive.md","THIRD_PARTY_NOTICES.md","docs/Backup.md","docs/Imports.md","docs/Installation.md","docs/Ledger.md","docs/Planning.md","docs/UserGuide.md",
    "MoneyFlow.Infrastructure/Migrations/001Ledger.sql","MoneyFlow.Infrastructure/Migrations/002Profiles.sql","MoneyFlow.Infrastructure/Migrations/003JournalTools.sql","MoneyFlow.Infrastructure/Plans.cs")
foreach ($entry in $allowed) {
    if (!(Test-Path -LiteralPath (Join-Path $out $entry) -PathType Leaf)) { throw "Missing file $entry" }
}
$temporary=Join-Path $root ("artifacts/checked-"+[guid]::NewGuid().ToString("N")+".zip")
$archive=[IO.Compression.ZipFile]::Open($temporary,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in $allowed) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $out $entry),$entry) | Out-Null
    }
} finally { $archive.Dispose() }

$check=[IO.Compression.ZipFile]::OpenRead($temporary)
try {
    if ($check.Entries.Count -ne $allowed.Count) { throw "Incorrect file count." }
    foreach ($entry in $allowed) {
        $item=$check.GetEntry($entry)
        $expected=Read-MoneyFlowDigest ([IO.File]::OpenRead((Join-Path $out $entry)))
        $actual=Read-MoneyFlowDigest ($item.Open())
        if ($expected -ne $actual) { throw "Verification failed for $entry." }
    }
} finally { $check.Dispose() }
$hash=Read-MoneyFlowDigest ([IO.File]::OpenRead($temporary))
Move-Item -LiteralPath $temporary -Destination $zip -Force
"$hash  $name.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ASCII
Write-Output "Verified all $($allowed.Count) files, including MoneyFlow.exe."
Write-Output $zip
Get-Content -LiteralPath "$zip.sha256"
