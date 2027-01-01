# Installing MoneyFlow on Windows

## 1.5.0 test build

The locally packaged 1.5.0 preview includes [Google Drive setup](GoogleDrive.md). It has no bundled client credentials. Test on a separate Windows profile with synthetic records. The MSI upgrades the existing application, so use the portable ZIP for isolated testing. Both use the current Windows profile for local mode. The stable download instructions below refer to 1.4.1.

MoneyFlow 1.4.1 targets 64-bit Windows 10 build 17763 or later and Windows 11. It was tested on Windows 11 x64. Clean-machine testing on Windows 10 and 11 is pending. The installer checks the build number. For deployment, also check [Microsoft's .NET 10 support matrix](https://learn.microsoft.com/en-us/dotnet/core/install/windows) for the exact Windows edition and servicing status.

## Windows Installer

1. In the [GitHub release](https://github.com/Shenith2003/MoneyFlow/releases/tag/v1.4.1), download `MoneyFlow-1.4.1-win-x64.msi` and `SHA256SUMS.txt`. If you have a workspace, close the app and keep a verified encrypted backup before upgrading.
2. From the download folder run `certutil.exe -hashfile .\MoneyFlow-1.4.1-win-x64.msi SHA256` and compare the result to the MSI entry. Stop if the result differs. See the signature details below before opening the file.
3. Open the MSI, choose **Next**, review the destination, then select **Install**. Browse to a different writable program folder if needed. Keep it apart from your MoneyFlow data and backups. Open **MoneyFlow** from the Start menu. The default location is `%LOCALAPPDATA%\MoneyFlow Desktop` for your Windows account. It has no service and does not automatically open a ledger after setup.
4. To repair missing files, run the same MSI again and choose Repair. To remove the app use Windows **Settings → Apps → Installed apps → MoneyFlow → Uninstall**. Your financial data remains under `%LOCALAPPDATA%\MoneyFlow`. Preserve the complete data directory and any separately stored backups.

**Upgrading from 1.2.0, 1.3.0 or 1.4.0** can be done from **Settings → Check for updates**. Make a verified backup first. On first launch, payments from versions before 1.4.0 get a discount of zero. The upgraded planning database needs MoneyFlow 1.4.0 or later. Keep your verified backup until you have checked balances, bill schedules and receipts. To check a release without running the installer on a PC already using MoneyFlow, pass `-ArtifactsOnly` to the release verification script.

**Upgrading from v1.1.1 or RC2** requires one manual installation of 1.4.1. Close MoneyFlow first. Back up the workspace and verify the archive before upgrading. The installer reads the previous program folder. On first launch, the database upgrade preserves existing bills and connects existing loan plans to contacts. Keep the old backup and passphrase until you have compared your statements and receipts. Older versions cannot read the new planning schema.

## Update checks

Starting in 1.2.0, MoneyFlow requests a small signed file from the latest stable GitHub release on startup. No ledger, contact, credential or balance is sent. Like other web requests, GitHub receives the network address and client identification. The financial features remain available offline. Turn off **Settings → Software updates → Check GitHub on startup** and save changes to disable this request. **Check for updates** works independently. Sample and smoke runs skip network checks.

If a newer version is available, approve the download, choose a backup passphrase and keep it separately. MoneyFlow verifies the signed version, installer digest, ledger and encrypted backup before asking to close and install. Declining keeps the current version. Downloaded files are staged in `%LOCALAPPDATA%\MoneyFlow Updates`. After installation, start MoneyFlow from Start. A portable copy opens the regular MSI wizard and leaves the old portable folder intact.

## Signature and publisher

The installer and MoneyFlow.exe are signed with a self-signed code-signing certificate and a separate RFC 3161 timestamp. Windows may report **Unknown publisher** or display a SmartScreen warning. The signature allows comparison with a known certificate. It does not prove the publisher's identity to Windows. Only use downloads from a source you trust. Do not install the certificate as a trusted root or disable security controls.

The optional `MoneyFlow-Signer.cer` download contains only the public certificate. Compare the output of `certutil.exe -hashfile .\MoneyFlow-Signer.cer SHA256` to this SHA-256 fingerprint from a trusted copy of the documentation.

```text
cbbaf5b0b1b1f278cedb9307b768e9d714e63d166e93e4bb3ccc61cbdcd8852f
```

## Portable package

1. Compare the ZIP against its supplied SHA-256 file with `certutil.exe -hashfile .\MoneyFlow-1.4.1-win-x64.zip SHA256`. A matching hash detects damage in transit. Extract the ZIP to a folder you own. Verify the extracted executable against the MoneyFlow.exe entry in SHA256SUMS.txt.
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

Packaging without a signing option creates an unsigned local development build. The release verification script requires a signature. The installer uses WiX Toolset 5.0.2 and its UI extension. The script retrieves the pinned build tools under `artifacts` and verifies their hashes. WiX is not needed to run MoneyFlow. Windows Installer compares the first three version fields. The next MSI must have a greater numeric version and a new product code, while retaining the existing upgrade code.

The build runs Release tests and launches a temporary UI session. Use `-SkipSmoke` on the build script for noninteractive build agents. The package script reruns the build and tests, publishes a self-contained executable, runs that executable with `--smoke`, and generates the folder, MSI, ZIP and SHA-256 files in `artifacts`. Older output folders are retained with a unique name. Before redistributing review current runtime patches and package license terms. Use `scripts/Make-Icon.ps1` only to regenerate the included app icon.

After packaging a clean Git revision, run `.\scripts\Verify-Release.ps1` for a publicly trusted build or add `-SelfSigned` for the pinned local identity. Use a test profile without an existing MoneyFlow installation. It verifies the commit, digests, ZIP contents and Git file paths, scans the three assets using Microsoft Defender with the device's existing protection settings, and performs a temporary per-user installation. It tests the installed files, Start menu, repair, isolated desktop workflows and uninstall. It retains logs locally under `artifacts`. Test approval for an actual device's Windows Hello and a separate Windows 10 machine remains manual.

PowerShell 7 and the Windows SDK are needed for signing. The 1.4.1 release uses the following commands on the signing machine. The private key stays in the current user's Windows certificate store. The Windows SDK x64 signing tools and the Git for Windows CA bundle are required. The script checks the [osslsigncode 2.17](https://github.com/mtrojnar/osslsigncode/releases/tag/2.17) verifier against pinned hashes, checks the signer against the certificate above and checks the timestamp against the CA bundle. Timestamping sends a digest to DigiCert. The offline MoneyFlow application does not use this service.

```powershell
.\scripts\Package.ps1 -SelfSigned
.\scripts\Verify-Release.ps1 -SelfSigned
# The preview tests require the original 1.4.1 and RC2 installers in artifacts
.\scripts\Test-Installer.ps1 -UpgradeFromStable
.\scripts\Test-Installer.ps1 -UpgradeFromRC2
```

The self-signed packaging path also publishes a signed version and MSI SHA-256 in `MoneyFlow-update.txt` for the updater. Include it as a release asset. Run `pwsh -File scripts/Test-Update.ps1 -Published` after publication to verify the feed and download without installing anything.

Run `scripts/Test-InterruptedWrite.ps1` for isolated process recovery tests. On a machine with a local Microsoft Print to PDF queue, Windows PowerShell can run `scripts/Test-VirtualPrint.ps1` to verify a two-page synthetic statement. For the interactive Windows Hello test see [Windows Hello](WindowsHello.md).

To package with a trusted identity instead, install Windows SDK x64 SignTool and use a trusted certificate in the current user's store. Supply the real thumbprint and the timestamp provider's URL through the named environment variables. Signing and verification failures stop packaging.

```powershell
.\scripts\Package.ps1 -SigningThumbprint $env:MONEYFLOW_SIGNING_THUMBPRINT -TimestampUrl $env:MONEYFLOW_TIMESTAMP_URL
```

If opening the app fails, preserve the entire data directory. Check disk space and permissions. Do not replace or delete an existing database in an attempt to make it open. See [recovery options](Backup.md).
