[CmdletBinding()]
param([string]$Installer, [string]$SourceDirectory, [switch]$SkipSmoke, [switch]$UpgradeFromRC2, [switch]$UpgradeFromStable)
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
$product="{0A534A46-CEDD-429A-A40B-7BC754446245}"
$rcProduct="{77A69D7E-FE4D-424A-A270-9EFE9969B078}"
$rcMsi=Join-Path $artifacts "MoneyFlow-1.1.0-rc.2-win-x64.msi"
$rcDigest="b2fc553e00416f91536de38b6387a04b748822a11272de0d411cf59cfbe7e284"
$previousVersion='1.1.0'
if($UpgradeFromStable) {
    if($UpgradeFromRC2){ throw 'Select only one prior version.' }
    $rcProduct="{E7188118-B2B5-4DCF-9E7D-90B4486484E4}"
    $rcMsi=Join-Path $artifacts "MoneyFlow-1.4.1-win-x64.msi"
    $rcDigest="DAE8130915219B66288333C2EC3A348505976876EBC0B549C0C00D2029913F40"
    $previousVersion='1.4.1'
}
$upgradeTest=$UpgradeFromStable -or $UpgradeFromRC2
$upgrade="{FE8BB45C-E93D-4875-B2B3-E0A280FF0205}"
$menu=Join-Path ([Environment]::GetFolderPath("Programs")) "MoneyFlow.lnk"
$registration='HKCU:\Software\MoneyFlow\Installer'
$defaultTarget=Join-Path $env:LOCALAPPDATA "MoneyFlow Desktop"
$engine=New-Object -ComObject WindowsInstaller.Installer
# The COM collection exposes a null Count for no matching products in Windows PowerShell.
$existing=@($engine.RelatedProducts($upgrade))
if ($existing.Count -gt 0 -or $engine.ProductState($product) -ne -1 -or $engine.ProductState($rcProduct) -ne -1 -or
    (Test-Path -LiteralPath $menu) -or (Test-Path -LiteralPath $defaultTarget) -or
    (Test-Path -LiteralPath $registration)) { throw "Run in a test profile without a prior MoneyFlow installation." }
function Get-MoneyFlowHash([string]$Path) {
    $inputStream=[IO.File]::OpenRead($Path)
    $sha=[Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($inputStream)).Replace("-","") }
    finally { $inputStream.Dispose(); $sha.Dispose() }
}
function Test-MoneyFlowPriorDigest {
    if (!(Test-Path -LiteralPath $rcMsi -PathType Leaf) -or
        ((Get-Item -LiteralPath $rcMsi).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-MoneyFlowHash $rcMsi) -ne $rcDigest) {
        throw "Expected the original $previousVersion MSI in artifacts with SHA-256 $rcDigest."
    }
}
function Test-MoneyFlowMsiMetadata([string]$Package,[string]$Code,[string]$ExpectedVersion) {
    $database=$engine.OpenDatabase($Package,0)
    $query=$database.OpenView("SELECT * FROM Property")
    $query.Execute()
    $metadata=@{}
    while($record=$query.Fetch()) { $metadata[$record.StringData(1)]=$record.StringData(2) }
    $query.Close()
    if($metadata.ProductCode -ne $Code -or $metadata.UpgradeCode -ne $upgrade -or $metadata.ProductName -ne "MoneyFlow" -or
        $metadata.ProductVersion -ne $ExpectedVersion -or $metadata.ALLUSERS) {
        throw "Unexpected installer identity, version or scope in $Package."
    }
}
Test-MoneyFlowMsiMetadata $msi $product "1.5.0"
if ($upgradeTest) {
    Test-MoneyFlowPriorDigest
    Test-MoneyFlowMsiMetadata $rcMsi $rcProduct $previousVersion
}
$session=Join-Path $artifacts ("install-check-"+[guid]::NewGuid().ToString("N"))
$target=Join-Path $session "Program Files"
New-Item -ItemType Directory -Path $session | Out-Null
function Invoke-MoneyFlowMsi([string]$Operation,[string]$Options,[switch]$ExpectDowngradeBlock) {
    $log=Join-Path $session "$Operation.log"
    $proc=Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList "$Options /qn /norestart /l*v ""$log""" -WindowStyle Hidden -Wait -PassThru
    if ($ExpectDowngradeBlock) {
        # Error 1603 alone could also mean an unrelated failure. Require the prior MSI's
        # launch condition message and then re-check the active installation.
        if ($proc.ExitCode -ne 1603 -or
            !(Select-String -LiteralPath $log -SimpleMatch "A newer MoneyFlow is already installed." -Quiet)) {
            throw "Older version downgrade block was not confirmed ($($proc.ExitCode)). Review $log"
        }
        Write-Output "$previousVersion rejected the downgrade because the newer release is installed."
        return
    }
    if ($proc.ExitCode -ne 0) { throw "$Operation failed ($($proc.ExitCode)). Review $log" }
    Write-Output "$Operation completed."
}
function Test-MoneyFlowRegistration([string]$Active,[string]$Absent) {
    $installed=Get-ItemProperty -LiteralPath $registration
    if ($engine.ProductState($Active) -ne 5 -or $engine.ProductState($Absent) -ne -1 -or
        @($engine.RelatedProducts($upgrade)).Count -ne 1 -or $installed.Launcher -ne $Active -or
        $installed.Directory.TrimEnd('\') -ne $target -or (Test-Path -LiteralPath $defaultTarget) -or
        !(Test-Path -LiteralPath (Join-Path $target "MoneyFlow.exe") -PathType Leaf)) {
        throw "Unexpected product registration or installation folder for $Active."
    }
    if((New-Object -ComObject WScript.Shell).CreateShortcut($menu).TargetPath -ne (Join-Path $target "MoneyFlow.exe")) {
        throw "Start menu shortcut failed."
    }
}
function Test-MoneyFlowInstalledFiles {
    Test-MoneyFlowRegistration $product $rcProduct
    if ([IO.File]::ReadAllText($sentinel) -ne "retain") { throw "An unrelated user file changed." }
    $manifest=@(Get-ChildItem -LiteralPath $source -Recurse -File)
    if($manifest.Count -ne 18) { throw "Unexpected distribution manifest." }
    foreach($entry in $manifest) {
        $path=Join-Path $target $entry.FullName.Substring($source.Length+1)
        if((Get-MoneyFlowHash $path) -ne (Get-MoneyFlowHash $entry.FullName)) { throw "Installed file mismatch $path" }
    }
    Write-Output "All $($manifest.Count) installed files, registration, custom location, user file and Start menu shortcut verified."
}
$sentinel=Join-Path $target "User-created-test-note.txt"
try {
    if ($upgradeTest) {
        Invoke-MoneyFlowMsi "InstallPrior" "/i ""$rcMsi"" INSTALLFOLDER=""$target"""
        Test-MoneyFlowRegistration $rcProduct $product
    } else {
        Invoke-MoneyFlowMsi "Install" "/i ""$msi"" INSTALLFOLDER=""$target"""
        Test-MoneyFlowRegistration $product $rcProduct
    }
    [IO.File]::WriteAllText($sentinel,"retain")
    if ($upgradeTest) {
        # The upgrade must discover the prior MSI's custom location from its registry entry.
        Invoke-MoneyFlowMsi "Upgrade" "/i ""$msi"""
        Test-MoneyFlowInstalledFiles
        Test-MoneyFlowPriorDigest
        Invoke-MoneyFlowMsi "Downgrade" "/i ""$rcMsi""" -ExpectDowngradeBlock
    }
    Test-MoneyFlowInstalledFiles
    Remove-Item -LiteralPath (Join-Path $target "docs\UserGuide.md")
    Invoke-MoneyFlowMsi "Repair" "/fa ""$msi"""
    Test-MoneyFlowInstalledFiles
    if (!$SkipSmoke) { & "$PSScriptRoot/Smoke.ps1" -Executable (Join-Path $target "MoneyFlow.exe") }
}
finally {
    try {
        if($engine.ProductState($product) -eq 5) { Invoke-MoneyFlowMsi "Uninstall" "/x $product" }
    } finally {
        # An interrupted upgrade can roll back to the prior MSI. Both product codes
        # were verified absent before this test created its temporary install.
        if ($upgradeTest -and $engine.ProductState($rcProduct) -eq 5) {
            Invoke-MoneyFlowMsi "UninstallPrior" "/x $rcProduct"
        }
    }
}
if((Test-Path -LiteralPath $menu) -or (Test-Path -LiteralPath $registration) -or (Test-Path -LiteralPath $defaultTarget) -or
   $engine.ProductState($product) -ne -1 -or $engine.ProductState($rcProduct) -ne -1 -or
   @($engine.RelatedProducts($upgrade)).Count -ne 0 -or @(Get-ChildItem -LiteralPath $target -Recurse -File -Force).Count -ne 1 -or
   [IO.File]::ReadAllText($sentinel) -ne "retain") { throw "Uninstall or preservation of unrelated data failed." }
Remove-Item -LiteralPath $sentinel
if (!(Get-ChildItem -LiteralPath $target -Force)) { [IO.Directory]::Delete($target) }
Write-Output "Uninstall removed only the installed files, shortcut and registration. No live ledger was opened."
