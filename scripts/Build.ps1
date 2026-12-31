[CmdletBinding()]
param([ValidateSet("Debug","Release")][string]$Configuration="Release",[switch]$SkipSmoke)
$ErrorActionPreference="Stop"
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    dotnet restore MoneyFlow.sln
    if ($LASTEXITCODE -ne 0) { throw "Restore failed." }
    dotnet build MoneyFlow.sln -c $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
    dotnet test MoneyFlow.Tests -c $Configuration --no-build --logger "console;verbosity=minimal"
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
    if (!$SkipSmoke) {
        dotnet run --project MoneyFlow.Desktop -c $Configuration --no-build -- --smoke
        if ($LASTEXITCODE -ne 0) { throw "Windows UI smoke test failed. Check artifacts/smoke/result.txt and smoke-error.txt." }
        Get-Content -LiteralPath artifacts/smoke/result.txt -Encoding UTF8
    }
} finally { Pop-Location }
