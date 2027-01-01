# Installing MoneyFlow on Windows

MoneyFlow 1.1.0 RC2 targets 64-bit Windows 10 build 17763 or later and Windows 11. It was tested on Windows 11 x64. Testing on a separate Windows 10 PC is pending.

## Windows Installer

1. In the [private GitHub release](https://github.com/Shenith2003/MoneyFlow/releases/tag/v1.1.0-rc.2), download `MoneyFlow-1.1.0-rc.2-win-x64.msi` and `SHA256SUMS.txt`. If you have a workspace, close the app and keep a verified encrypted backup before upgrading.
2. From the download folder run `certutil.exe -hashfile .\MoneyFlow-1.1.0-rc.2-win-x64.msi SHA256` and compare the result to the MSI entry. This release is unsigned. The hash checks the file against the published copy and does not establish publisher identity.
3. Double-click the MSI and choose **Install**. Open **MoneyFlow** from the Start menu. It installs in `%LOCALAPPDATA%\MoneyFlow Desktop` for your Windows account. It has no service and does not automatically open a ledger after setup.
4. To repair missing files, run the same MSI again and choose Repair. To remove the app use Windows **Settings → Apps → Installed apps → MoneyFlow → Uninstall**. Your financial data remains under `%LOCALAPPDATA%\MoneyFlow`. Preserve the complete data directory and any separately stored backups.

## Portable package

1. Compare the ZIP against its supplied SHA-256 file with `certutil.exe -hashfile .\MoneyFlow-1.1.0-rc.2-win-x64.zip SHA256`. A matching hash detects damage in transit. Extract the ZIP to a folder you own. The evaluation build is unsigned. Only run a build from a source you trust.
2. Open `MoneyFlow.exe`. It includes the .NET desktop runtime and extracts native components into the Windows per-user temporary location at startup. No subscription, bank sign-in or network connection is required.
3. Select a language, personal or business profile and currency, then add a wallet. For instructions see [User Guide](UserGuide.md). To restore a previous installation choose **Restore from backup** on the welcome screen.
4. Secure your computer and set up [backups](Backup.md) before relying on the application. Keep a separate copy of any receipts linked with an older release. New embedded files travel with the backup.

The working database is `%LOCALAPPDATA%\MoneyFlow\moneyflow.db`. Replacing a program file does not replace that data. Close MoneyFlow and make a verified backup before upgrading. The encrypted workspace requires its adjacent key and settings files. When upgrading a plaintext ledger, choose a backup folder and new backup passphrase when prompted. The app verifies that backup before replacing the working database. Earlier programs cannot open the encrypted file. Keep the old program and backup until you have verified the new installation. To uninstall, close the program and remove the program folder. Your local financial data remains in your Windows user profile.

## Try sample records

Run `.\MoneyFlow.exe --demo` in PowerShell from the extracted directory. Each session uses a new temporary database with fictional records. Check the **Sample workspace** title. Do not put real financial data into this mode. It does not open the regular database. Closing the sample window leaves its files under `%TEMP%\MoneyFlow-Sample-*` until cleaned up. Demo restore is disabled.

## Build and package

Install the .NET 10 SDK for Windows x64 and allow NuGet access during the first build. Run the scripts from the solution root on a Windows desktop.

```powershell
.\scripts\Build.ps1
.\scripts\Package.ps1
```

The installer uses WiX Toolset 5.0.2 and its UI extension. The script retrieves the pinned build tools under `artifacts` and verifies their hashes. WiX is not needed to run MoneyFlow. Windows Installer compares the first three version fields. The next MSI must have a greater numeric version and a new product code, while retaining the existing upgrade code.

The build runs Release tests and launches a temporary UI session. Use `-SkipSmoke` on the build script for noninteractive build agents. The package script reruns the build and tests, publishes a self-contained executable, runs that executable with `--smoke`, and generates the folder, MSI, ZIP and SHA-256 files in `artifacts`. Older output folders are retained with a unique name. Before redistributing review current runtime patches and package license terms. Use `scripts/Make-Icon.ps1` only to regenerate the included app icon.

After packaging a clean Git revision, run `.\scripts\Verify-Release.ps1` in a test profile without an existing MoneyFlow installation. It verifies the commit, digests, ZIP contents and Git file paths, scans the three assets using Microsoft Defender with the device's existing protection settings, and performs a temporary per-user installation. It tests the installed files, Start menu, repair, isolated desktop workflows and uninstall. It retains logs locally under `artifacts`. Test approval for an actual device's Windows Hello and a separate Windows 10 machine remains manual.

For a signed package, install the Windows SDK signing tools, use a trusted certificate in the current user's store and run the command below from a developer PowerShell with SignTool on PATH. Supply the real thumbprint and the timestamp provider's URL through the named environment variables. Signing and verification failures stop packaging.

```powershell
.\scripts\Package.ps1 -SigningThumbprint $env:MONEYFLOW_SIGNING_THUMBPRINT -TimestampUrl $env:MONEYFLOW_TIMESTAMP_URL
```

If opening the app fails, preserve the entire data directory. Check disk space and permissions. Do not replace or delete an existing database in an attempt to make it open. See [recovery options](Backup.md).
