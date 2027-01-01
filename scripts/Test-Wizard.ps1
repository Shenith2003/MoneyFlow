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
$ready=$events | Where-Object { $_[0] -eq 'MoneyFlowFolder' -and $_[3] -eq 'VerifyReadyDlg' }
if ($ready[4] -notmatch 'WIXUI_INSTALLDIR_VALID' -or $ready[4] -notmatch 'MoneyFlowDataRoot') {
    throw 'Folder checks are not enforced before confirmation.'
}
$actions=@{}
foreach ($row in Read-MoneyFlowTable 'InstallExecuteSequence' 3) { $actions[$row[0]]=[int]$row[2] }
if (!$actions.PreventDataFolderInstall -or $actions.PreventDataFolderInstall -ge $actions.InstallValidate -or
    $actions.PreventDataFolderInstall -le $actions.CostFinalize) {
    throw 'The silent installer must also guard the data directory before writing files.'
}
Write-Output 'Verified installer dialog wiring, path validation, data folder guard, repair and removal.'
