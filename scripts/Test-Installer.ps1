[CmdletBinding()]
param([string]$Installer, [string]$SourceDirectory, [switch]$SkipSmoke)
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
$version=([xml](Get-Content -LiteralPath (Join-Path $root "Directory.Build.props") -Raw)).Project.PropertyGroup.Version
$name="MoneyFlow-$version-win-x64"
if (!$Installer) { $Installer=Join-Path $root "artifacts/$name.msi" }
if (!$SourceDirectory) { $SourceDirectory=Join-Path $root "artifacts/$name" }
$msi=(Resolve-Path -LiteralPath $Installer).Path
$source=(Resolve-Path -LiteralPath $SourceDirectory).Path
$artifacts=(Resolve-Path -LiteralPath (Join-Path $root 'artifacts')).Path
if (!$msi.StartsWith($artifacts+'\',[StringComparison]::OrdinalIgnoreCase)) { throw "Use a local MoneyFlow build in artifacts." }
$product="{77A69D7E-FE4D-424A-A270-9EFE9969B078}"
$upgrade="{FE8BB45C-E93D-4875-B2B3-E0A280FF0205}"
$menu=Join-Path ([Environment]::GetFolderPath("Programs")) "MoneyFlow.lnk"
$engine=New-Object -ComObject WindowsInstaller.Installer
$existing=$engine.RelatedProducts($upgrade)
if ($existing.Count -gt 0 -or $engine.ProductState($product) -ne -1 -or (Test-Path -LiteralPath $menu) -or
    (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA "MoneyFlow Desktop")) -or
    (Test-Path -LiteralPath 'HKCU:\Software\MoneyFlow\Installer')) { throw "Run in a test profile without a prior MoneyFlow installation." }
function Read-MoneyFlowMsiMetadata {
    $database=$engine.OpenDatabase($msi,0)
    $query=$database.OpenView("SELECT * FROM Property")
    $query.Execute()
    $metadata=@{}
    while($record=$query.Fetch()) { $metadata[$record.StringData(1)]=$record.StringData(2) }
    $query.Close()
    return $metadata
}
$metadata=Read-MoneyFlowMsiMetadata
if($metadata.ProductCode -ne $product -or $metadata.UpgradeCode -ne $upgrade -or $metadata.ProductName -ne "MoneyFlow" -or $metadata.ALLUSERS) {
    throw "Unexpected installer identity or scope."
}
$session=Join-Path $artifacts ("install-check-"+[guid]::NewGuid().ToString("N"))
$target=Join-Path $session "Program Files"
New-Item -ItemType Directory -Path $session | Out-Null
function Invoke-MoneyFlowMsi([string]$Operation,[string]$Options) {
    $log=Join-Path $session "$Operation.log"
    $proc=Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList "$Options /qn /norestart /l*v ""$log""" -WindowStyle Hidden -Wait -PassThru
    if ($proc.ExitCode -ne 0) { throw "$Operation failed ($($proc.ExitCode)). Review $log" }
    Write-Output "$Operation completed."
}
function Get-MoneyFlowHash([string]$Path) {
    $inputStream=[IO.File]::OpenRead($Path)
    $sha=[Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($inputStream)) } finally { $inputStream.Dispose(); $sha.Dispose() }
}
function Test-MoneyFlowInstalledFiles {
    $manifest=@(Get-ChildItem -LiteralPath $source -Recurse -File)
    if($manifest.Count -ne 17) { throw "Unexpected distribution manifest." }
    foreach($entry in $manifest) {
        $path=Join-Path $target $entry.FullName.Substring($source.Length+1)
        if((Get-MoneyFlowHash $path) -ne (Get-MoneyFlowHash $entry.FullName)) { throw "Installed file mismatch $path" }
    }
    if((New-Object -ComObject WScript.Shell).CreateShortcut($menu).TargetPath -ne (Join-Path $target "MoneyFlow.exe")) { throw "Start menu shortcut failed." }
    Write-Output "All $($manifest.Count) installed files and the Start menu shortcut verified."
}
$sentinel=Join-Path $target "User-created-test-note.txt"
try {
    Invoke-MoneyFlowMsi "Install" "/i ""$msi"" INSTALLFOLDER=""$target"""
    Test-MoneyFlowInstalledFiles
    [IO.File]::WriteAllText($sentinel,"retain")
    Remove-Item -LiteralPath (Join-Path $target "docs\UserGuide.md")
    Invoke-MoneyFlowMsi "Repair" "/fa ""$msi"""
    Test-MoneyFlowInstalledFiles
    if (!$SkipSmoke) { & "$PSScriptRoot/Smoke.ps1" -Executable (Join-Path $target "MoneyFlow.exe") }
}
finally {
    if($engine.ProductState($product) -eq 5) { Invoke-MoneyFlowMsi "Uninstall" "/x $product" }
}
if((Test-Path -LiteralPath $menu) -or (Test-Path -LiteralPath "HKCU:\Software\MoneyFlow\Installer") -or
   $engine.ProductState($product) -ne -1 -or @(Get-ChildItem -LiteralPath $target -Recurse -File).Count -ne 1 -or
   [IO.File]::ReadAllText($sentinel) -ne "retain") { throw "Uninstall or preservation of unrelated data failed." }
Remove-Item -LiteralPath $sentinel
Write-Output "Uninstall removed only the installed files, shortcut and registration. No live ledger was opened."
