[CmdletBinding()]
param()
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    & "$PSScriptRoot/Build.ps1"
    $name="MoneyFlow-1.0.0-win-x64"
    $out=Join-Path $root "artifacts/$name"
    $stage=Join-Path $root ("artifacts/staging-"+[guid]::NewGuid().ToString('N'))
    dotnet publish MoneyFlow.Desktop -c Release -r win-x64 --self-contained true -o $stage -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -p:RuntimeFrameworkVersion=10.0.10
    if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
    $proc=Start-Process -FilePath (Join-Path $stage "MoneyFlow.exe") -ArgumentList "--smoke" -WorkingDirectory $root -WindowStyle Hidden -PassThru -Wait
    if ($proc.ExitCode -ne 0) { throw "Published app smoke test failed." }
    Copy-Item -LiteralPath docs -Destination $stage -Recurse
    Copy-Item -LiteralPath README.md,DEVELOPMENT_STATUS.md,CHANGELOG.md,ARCHITECTURE.md -Destination $stage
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
} finally { Pop-Location }
