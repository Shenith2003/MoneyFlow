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
    $zip=Join-Path $root "artifacts/$name.zip"
    dotnet publish MoneyFlow.Desktop -c Release -r win-x64 --self-contained true -o $stage -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -p:RuntimeFrameworkVersion=10.0.10
    if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
    $proc=Start-Process -FilePath (Join-Path $stage "MoneyFlow.exe") -ArgumentList "--smoke" -WorkingDirectory $root -WindowStyle Hidden -PassThru -Wait
    if ($proc.ExitCode -ne 0) { throw "Published app smoke test failed." }
    Copy-Item -LiteralPath docs -Destination $stage -Recurse
    Copy-Item -LiteralPath README.md,DEVELOPMENT_STATUS.md,CHANGELOG.md,ARCHITECTURE.md -Destination $stage
    New-Item -ItemType Directory -Force -Path "$stage/MoneyFlow.Infrastructure/Migrations" | Out-Null
    Copy-Item -Path "MoneyFlow.Infrastructure/Migrations/*.sql" -Destination "$stage/MoneyFlow.Infrastructure/Migrations"
    Copy-Item -LiteralPath MoneyFlow.Infrastructure/Plans.cs -Destination "$stage/MoneyFlow.Infrastructure"
    Compress-Archive -Path "$stage/*" -DestinationPath $zip -Force
    if (Test-Path -LiteralPath $out) {
        # Preserve the previous output and never mix files from different releases.
        Rename-Item -LiteralPath $out -NewName ("prior-"+[guid]::NewGuid().ToString("N"))
    }
    Rename-Item -LiteralPath $stage -NewName $name
    $hash=Get-FileHash -Algorithm SHA256 -LiteralPath $zip
    "$($hash.Hash)  $name.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ASCII
    Write-Output $out
    Write-Output $zip
    Get-Content -LiteralPath "$zip.sha256"
} finally { Pop-Location }
