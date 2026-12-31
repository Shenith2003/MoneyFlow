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

## Start here

- [Installation and portable builds](docs/Installation.md)
- [User guide and Sinhala introduction](docs/UserGuide.md)
- [Architecture](ARCHITECTURE.md) and [release notes](CHANGELOG.md)

## GitHub updates

The primary development checkout uses a repository-local post-commit hook. It pushes new commits on a named branch to the same branch in the private Shenith2003/MoneyFlow repository. It never stages files or forces updates. Uncommitted edits remain local. A failed push leaves a local commit for retry. Other clones can opt in after reviewing the hook with `git config --local core.hooksPath .githooks`. Use `git status --short --branch` and `git ls-remote origin refs/heads/main` to confirm synchronization. Keep personal records and credentials outside the repository.
