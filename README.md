# MoneyFlow

MoneyFlow 1.1.1 is an offline Windows x64 finance application built with .NET 10, WPF and SQLite. Double-entry accounting powers personal and business profiles, physical savings, account transfers, reconciliation, planning and reports.

## Windows setup

Get the [Windows x64 release](https://github.com/Shenith2003/MoneyFlow/releases/tag/v1.1.1). Verify the MSI against `SHA256SUMS.txt`, then run the installer and open **MoneyFlow** from Start. A portable ZIP is also available. The installer and executable carry timestamped self-signed signatures. Windows may show **Unknown publisher**. Check the release source and hashes, and leave the Windows trust store unchanged. The [installation guide](docs/Installation.md) covers testing, upgrades, repair and removal.

## Run from source

Install the .NET 10 SDK for Windows x64. Run these commands from the solution folder.

```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release --no-build
dotnet run --project MoneyFlow.Desktop -c Release --no-build
```

For a temporary workspace containing only fictional records, add `-- --demo` to the last command. A normal first launch opens onboarding with an empty ledger.

Read [development status](DEVELOPMENT_STATUS.md), [accounting rules](docs/Ledger.md), [planning](docs/Planning.md), [import and export](docs/Imports.md), and [backup and recovery](docs/Backup.md) before using this release. The encrypted live database is tied to the Windows user. **Create and verify a portable backup** before moving computers or changing profiles. Existing preview databases require a one-time upgrade. No independent accounting or security certification is implied.

## Start here

- [Installation and portable builds](docs/Installation.md)
- [User guide and Sinhala introduction](docs/UserGuide.md)
- [Architecture](ARCHITECTURE.md) and [release notes](CHANGELOG.md)
- [Windows Hello and app lock](docs/WindowsHello.md)
- [Third-party notices](THIRD_PARTY_NOTICES.md)

## GitHub updates

The primary development checkout uses a repository-local post-commit hook. It pushes new commits on a named branch to the same branch in the private Shenith2003/MoneyFlow repository. It never stages files or forces updates. Uncommitted edits remain local. A failed push leaves a local commit for retry. Other clones can opt in after reviewing the hook with `git config --local core.hooksPath .githooks`. Use `git status --short --branch` and `git ls-remote origin refs/heads/main` to confirm synchronization. Keep personal records and credentials outside the repository.
