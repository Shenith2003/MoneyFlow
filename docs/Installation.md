# Installing MoneyFlow on Windows

MoneyFlow 1.0.0 is a preview for 64-bit Windows. It was tested on Windows 11 x64. Testing on a separate Windows 10 PC is pending.

## Portable package

1. Extract `MoneyFlow-1.0.0-win-x64.zip` to a folder you own. Compare the ZIP against its supplied SHA-256 file with `Get-FileHash .\MoneyFlow-1.0.0-win-x64.zip`. A matching hash detects damage in transit. This preview has no code-signing certificate. Only run a build from a source you trust.
2. Open `MoneyFlow.exe`. It includes the .NET desktop runtime and extracts native components into the Windows per-user temporary location at startup. No subscription, bank sign-in or network connection is required.
3. Select a language, personal or business profile and currency, then add a wallet. For instructions see [User Guide](UserGuide.md). To restore a previous installation choose **Restore from backup** on the welcome screen.
4. Secure your computer and set up [backups](Backup.md) before relying on the application. Keep a separate copy of linked receipts.

The working database is `%LOCALAPPDATA%\MoneyFlow\moneyflow.db`. Replacing a program file does not replace that data. Close MoneyFlow and make a verified backup before upgrading. Opening an older supported database applies migrations. Keep the old program and backup until you have verified the new installation. To uninstall, close the program and remove the program folder. Your local financial data remains in your Windows user profile.

## Try sample records

Run `.\MoneyFlow.exe --demo` in PowerShell from the extracted directory. Each session uses a new temporary database with fictional records. Check the **Sample workspace** title. Do not put real financial data into this mode. It does not open the regular database. Closing the sample window leaves its files under `%TEMP%\MoneyFlow-Sample-*` until cleaned up. Demo restore is disabled.

## Build and package

Install the .NET 10 SDK for Windows x64 and allow NuGet access during the first build. Run the scripts from the solution root on a Windows desktop.

```powershell
.\scripts\Build.ps1
.\scripts\Package.ps1
```

The build runs Release tests and launches a temporary UI session. Use `-SkipSmoke` on the build script for noninteractive build agents. The package script reruns the build and tests, publishes a self-contained executable, runs that executable with `--smoke`, and generates the folder, ZIP and SHA-256 file in `artifacts`. Older output folders are retained with a unique name. Before redistributing review current runtime patches and package license terms. Use `scripts/Make-Icon.ps1` only to regenerate the included app icon.

If opening the app fails, preserve the entire data directory. Check disk space and permissions. Do not replace or delete an existing database in an attempt to make it open. See [recovery options](Backup.md).
