[CmdletBinding()]
param([string]$SigningThumbprint,[string]$TimestampUrl,[switch]$SelfSigned)
$ErrorActionPreference="Stop"
. "$PSScriptRoot/Signing.ps1"
if ($SelfSigned -and ($PSBoundParameters.ContainsKey("SigningThumbprint") -or $PSBoundParameters.ContainsKey("TimestampUrl"))) {
    throw "Choose one signing mode."
}
if (($PSBoundParameters.ContainsKey("SigningThumbprint") -or $PSBoundParameters.ContainsKey("TimestampUrl")) -and
    ($SigningThumbprint -notmatch '^[0-9a-fA-F]{40}$' -or $TimestampUrl -notmatch '^https?://')) {
    throw "Supply a signing certificate thumbprint and timestamp service URL."
}
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    & "$PSScriptRoot/Build.ps1"
    $name="MoneyFlow-$(([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version)-win-x64"
    $out=Join-Path $root "artifacts/$name"
    $stage=Join-Path $root ("artifacts/staging-"+[guid]::NewGuid().ToString('N'))
    dotnet publish MoneyFlow.Desktop -c Release -r win-x64 --self-contained true -o $stage -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
    $exe=Join-Path $stage "MoneyFlow.exe"
    $extras=Get-ChildItem -LiteralPath $stage -Recurse -File | Where-Object { $_.FullName -ne $exe }
    if ($extras) { throw "Unexpected files in self-contained publish. Review before archiving." }
    if ($SelfSigned -or $SigningThumbprint) {
        Set-MoneyFlowSignature -File $exe -Thumbprint $SigningThumbprint -Timestamp $TimestampUrl -LocalSigner:$SelfSigned
    } else { Write-Warning "Unsigned developer build." }
    & "$PSScriptRoot/Smoke.ps1" -Executable $exe
    Copy-Item -LiteralPath docs -Destination $stage -Recurse
    Copy-Item -LiteralPath README.md,DEVELOPMENT_STATUS.md,CHANGELOG.md,ARCHITECTURE.md,THIRD_PARTY_NOTICES.md -Destination $stage
    # The screenshots live only in the repository. Keep the installed guide offline.
    $guide=Join-Path $stage "README.md"
    $readme=[IO.File]::ReadAllText($guide)
    $readme=$readme -replace '(?s)^.*?## Get started', "# MoneyFlow`r`n`r`n## Get started"
    $readme=$readme -replace '(?ms)^\| Physical savings in English.*?^\- \*\*Cash and savings','- **Cash and savings'
    [IO.File]::WriteAllText($guide,$readme)
    New-Item -ItemType Directory -Force -Path "$stage/MoneyFlow.Infrastructure/Migrations" | Out-Null
    Copy-Item -Path "MoneyFlow.Infrastructure/Migrations/*.sql" -Destination "$stage/MoneyFlow.Infrastructure/Migrations"
    Copy-Item -LiteralPath MoneyFlow.Infrastructure/Plans.cs -Destination "$stage/MoneyFlow.Infrastructure"
    if (Test-Path -LiteralPath $out) {
        # Preserve the previous output and never mix files from different releases.
        Rename-Item -LiteralPath $out -NewName ("prior-"+[guid]::NewGuid().ToString("N"))
    }
    Rename-Item -LiteralPath $stage -NewName $name
    Write-Output $out
    & "$PSScriptRoot/Archive.ps1"
    & "$PSScriptRoot/Installer.ps1" @PSBoundParameters
    if ($SelfSigned) {
        & pwsh.exe -NoProfile -File "$PSScriptRoot/New-UpdateManifest.ps1"
        if ($LASTEXITCODE -ne 0) { throw "Update descriptor signing failed." }
    }
} finally { Pop-Location }
