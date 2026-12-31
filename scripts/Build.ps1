[CmdletBinding()]
param([ValidateSet("Debug","Release")][string]$Configuration="Release",[switch]$SkipSmoke)
$ErrorActionPreference="Stop"
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    dotnet restore MoneyFlow.sln --force
    if ($LASTEXITCODE -ne 0) { throw "Restore failed." }
    dotnet build MoneyFlow.sln -c $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
    dotnet test MoneyFlow.Tests -c $Configuration --no-build --logger "console;verbosity=minimal"
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
    if (!$SkipSmoke) {
        & "$PSScriptRoot/Smoke.ps1" -Executable "MoneyFlow.Desktop/bin/$Configuration/net10.0-windows10.0.22000.0/MoneyFlow.exe"
    }
} finally { Pop-Location }
