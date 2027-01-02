# Open the built package read-only. This never starts the installer.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Installer)
$ErrorActionPreference='Stop'
$source=(Resolve-Path -LiteralPath $Installer).ProviderPath
$engine=New-Object -ComObject WindowsInstaller.Installer
$database=$engine.OpenDatabase($source,0)
function Read-MoneyFlowTable([string]$Table,[int]$Columns) {
    $view=$database.OpenView("SELECT * FROM $Table")
    try {
        [void]$view.Execute()
        while ($record=$view.Fetch()) {
            $cells=for ($column=1;$column -le $Columns;$column++) { $record.StringData($column) }
            ,$cells
        }
    } finally { [void]$view.Close() }
}

$props=@{}
foreach ($row in Read-MoneyFlowTable 'Property' 2) { $props[$row[0]]=$row[1] }
if ($props.WIXUI_INSTALLDIR -ne 'INSTALLFOLDER' -or $props.ALLUSERS -or
    ($props.SecureCustomProperties -split ';') -notcontains 'INSTALLFOLDER') {
    throw 'Expected a secure per-user installation folder.'
}
$controls=@(Read-MoneyFlowTable 'Control' 10)
$paths=@($controls | Where-Object { $_[0] -eq 'MoneyFlowFolder' -and $_[2] -eq 'PathEdit' })
if ($paths.Count -ne 1 -or $paths[0][8] -ne 'WIXUI_INSTALLDIR' -or !([int]$paths[0][7] -band 8)) {
    throw 'The folder picker must edit the real target directory through WIXUI_INSTALLDIR.'
}
$events=@(Read-MoneyFlowTable 'ControlEvent' 6)
function Assert-MoneyFlowEvent([string]$Dialog,[string]$Control,[string]$Event,[string]$Argument,[int]$Order=0) {
    $found=@($events | Where-Object {
        $_[0] -eq $Dialog -and $_[1] -eq $Control -and $_[2] -eq $Event -and
        $_[3] -eq $Argument -and (!$Order -or [int]$_[5] -eq $Order)
    })
    if ($found.Count -ne 1) { throw "Missing wizard action $Dialog/$Control -> $Event $Argument." }
}
Assert-MoneyFlowEvent InstallMoneyFlow Next NewDialog MoneyFlowFolder
Assert-MoneyFlowEvent MoneyFlowFolder Change '[_BrowseProperty]' '[WIXUI_INSTALLDIR]' 1
Assert-MoneyFlowEvent MoneyFlowFolder Change SpawnDialog BrowseDlg 2
Assert-MoneyFlowEvent BrowseDlg OK DoAction WixUIValidatePath_X64 3
Assert-MoneyFlowEvent MoneyFlowFolder Next SetTargetPath '[WIXUI_INSTALLDIR]' 1
Assert-MoneyFlowEvent MoneyFlowFolder Next DoAction WixUIValidatePath_X64 2
Assert-MoneyFlowEvent MoneyFlowFolder Next SpawnDialog InvalidDirDlg 3
Assert-MoneyFlowEvent MoneyFlowFolder Next SpawnDialog MoneyFlowDataWarning 4
Assert-MoneyFlowEvent MoneyFlowFolder Next NewDialog VerifyReadyDlg 5
Assert-MoneyFlowEvent VerifyReadyDlg Back NewDialog MoneyFlowFolder
Assert-MoneyFlowEvent VerifyReadyDlg Back NewDialog MaintenanceTypeDlg
Assert-MoneyFlowEvent MaintenanceTypeDlg RepairButton NewDialog VerifyReadyDlg
Assert-MoneyFlowEvent MaintenanceTypeDlg RemoveButton NewDialog VerifyReadyDlg
$guard='((MoneyFlowDataRoot AND INSTALLFOLDER ~<< MoneyFlowDataRoot) OR (MoneyFlowCloudRoot AND INSTALLFOLDER ~<< MoneyFlowCloudRoot))'
$valid='WIXUI_INSTALLDIR_VALID = "1"'
$warning=$events | Where-Object { $_[0] -eq 'MoneyFlowFolder' -and $_[3] -eq 'MoneyFlowDataWarning' }
$ready=$events | Where-Object { $_[0] -eq 'MoneyFlowFolder' -and $_[3] -eq 'VerifyReadyDlg' }
if ($warning[4] -cne "$valid AND $guard" -or $ready[4] -cne "$valid AND NOT $guard") {
    throw 'The wizard must block both local data and cloud settings folders before confirmation.'
}
$setters=@{}
foreach ($row in Read-MoneyFlowTable 'CustomAction' 4) { $setters[$row[0]]=$row }
$roots=@{MoneyFlowDataRoot='[LocalAppDataFolder]MoneyFlow\'; MoneyFlowCloudRoot='[LocalAppDataFolder]MoneyFlow Cloud\'}
foreach ($key in $roots.Keys) {
    $setter=$setters["Set$key"]
    if (!$setter -or $setter[1] -ne '51' -or $setter[2] -cne $key -or $setter[3] -cne $roots[$key]) {
        throw "Unexpected installer path for $key."
    }
}
foreach ($sequence in 'InstallExecuteSequence','InstallUISequence') {
    $actions=@{}
    foreach ($row in Read-MoneyFlowTable $sequence 3) { $actions[$row[0]]=$row }
    $before=$actions.InstallMoneyFlow
    if ($sequence -eq 'InstallExecuteSequence') {
        $before=$actions.PreventDataFolderInstall
        if (!$before -or $before[1] -cne "NOT Installed AND $guard" -or [int]$before[2] -ge [int]$actions.InstallValidate[2]) {
            throw 'The silent installer must check both protected folders before writing files.'
        }
    }
    foreach ($key in $roots.Keys) {
        $setter=$actions["Set$key"]
        if (!$setter -or !$before -or [int]$setter[2] -le [int]$actions.CostFinalize[2] -or [int]$setter[2] -ge [int]$before[2]) {
            throw "$sequence must initialize $key after costing and before the folder check."
        }
    }
}
Write-Output 'Verified installer dialog wiring, path validation, local data and cloud settings guards, repair and removal.'
