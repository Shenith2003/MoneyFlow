# MoneyFlow

An offline Windows x64 finance application built with .NET 10, WPF and SQLite. Double-entry accounting powers personal and business profiles, physical savings, account transfers, reconciliation, planning and reports.

## Run from source

Install the .NET 10 SDK for Windows x64. Run these commands from the solution folder.

```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release --no-build
dotnet run --project MoneyFlow.Desktop -c Release --no-build
```

For a temporary workspace containing only fictional records, add `-- --demo` to the last command. A normal first launch opens onboarding with an empty ledger.

Read [development status](DEVELOPMENT_STATUS.md), [accounting rules](docs/Ledger.md), [planning](docs/Planning.md), [import and export](docs/Imports.md), and [backup and recovery](docs/Backup.md) before relying on this preview. The live SQLite database is unencrypted. Protect the Windows account and use encrypted storage. No independent production or security certification is implied.
