<p align="center">
  <img src=".github/assets/moneyflow.png" width="84" height="84" alt="MoneyFlow logo">
</p>

<h1 align="center">MoneyFlow</h1>

<p align="center">
  <strong>Personal and business finance for Windows</strong><br>
  Track what you can spend, what you’ve set aside and what you still owe.<br>
  English &nbsp;·&nbsp; සිංහල &nbsp;·&nbsp; Windows x64
</p>

<p align="center">
  <a href="https://github.com/Shenith2003/MoneyFlow/releases/latest"><strong>Download the latest stable release</strong></a>
  &nbsp;·&nbsp; <a href="docs/Installation.md">Install</a>
  &nbsp;·&nbsp; <a href="docs/UserGuide.md">User guide</a>
  &nbsp;·&nbsp; <a href="CHANGELOG.md">Release notes</a>
  &nbsp;·&nbsp; <a href="https://shenith2003.github.io/MoneyFlow/privacy.html">Privacy policy</a>
</p>

![MoneyFlow dashboard in English with available cash, net worth, monthly activity, account balances and upcoming bills](.github/assets/dashboard.png)

*Fictional records from the sample workspace. The dashboard shows Rs. 130,065 available to spend and Rs. 90,000 set aside. Both count toward the Rs. 220,065 net worth.*

## Get started

**MoneyFlow 1.6.0** keeps your existing local workspace on this PC. You can work offline. Optional Drive features require a [dedicated Desktop OAuth client](docs/GoogleDrive.md) and an authorized Google account. The installer contains no Google credentials.

- **Back up this PC.** Choose **Backup & restore → Enable Drive backup**, check your account and save a separate backup passphrase. Each save queues an encrypted backup. Wait for **Backed up** or follow the close warning to retry later. [Recover a backup](docs/Backup.md#automatic-google-drive-backups)
- **Work in Cloud Mode.** To move an existing ledger, use **Settings → Cloud & account → Review migration** before creating a blank Drive workspace. Keep your recovery key separately. Google manages browser passkeys. [Windows Hello](docs/WindowsHello.md#google-sign-in-and-drive-unlock) can unlock your encrypted Drive workspace on this PC.

1. Open the [latest release](https://github.com/Shenith2003/MoneyFlow/releases/latest). Choose the **MSI** for a Start menu shortcut or the **ZIP** for a portable copy. Both include the .NET runtime.
2. Compare the downloaded file’s SHA-256 digest with its entry in `SHA256SUMS.txt`. Follow the [installation guide](docs/Installation.md) to install or extract the app.
3. Open **MoneyFlow**, select your language and create a personal or business profile. Add a wallet or bank account with its opening balance. A new workspace starts empty.

**Try the sample first.** From the folder containing the executable, run `.\MoneyFlow.exe --demo` in PowerShell. Look for **Sample workspace** in the title. This opens fictional records in a separate temporary folder.

> [!IMPORTANT]
> The Windows installer and executable use timestamped self-signed certificates. Windows may show **Unknown publisher**. Check the download source and hashes. Leave your Windows trust settings unchanged.

### සිංහලෙන් පටන් ගන්න

[නවතම අනුවාදය බාගන්න](https://github.com/Shenith2003/MoneyFlow/releases/latest). MoneyFlow විවෘත කර **සිංහල** තෝරන්න. පුද්ගලික හෝ ව්‍යාපාරික පැතිකඩක් සාදා පසුම්බියේ හෝ බැංකු ගිණුමේ දැනට ඇති මුදල ආරම්භක ශේෂය ලෙස ඇතුළත් කරන්න.

කැටයකට මුදල් දැමූ විට **මුදල් මාරු** හරහා එය සටහන් කරන්න. පරිගණකය මාරු කිරීමට පෙර [උපස්ථයක් සාදා එය තහවුරු කරගන්න](docs/Backup.md). මුරපදය වෙනම ආරක්ෂිත තැනක තබාගන්න.

මේ පරිගණකයේම වැඩ කරමින් Google Drive වෙත පිටපත් යවන්න **Backup & restore → Enable Drive backup** තෝරන්න. Google ගිණුම තහවුරු කර උපස්ථ මුරපදය ආරක්ෂිතව තබාගන්න. යෙදුම වසන විට උපස්ථය තවමත් තහවුරු වී නැත්නම් අනතුරු ඇඟවීමක් පෙන්වයි.

## Everyday money

| Physical savings in English | Dashboard in Sinhala |
|:---:|:---:|
| [![Two savings containers with separate balances, restrictions and progress toward their targets](.github/assets/savings.png)](.github/assets/savings.png) | [![සිංහලෙන් ශේෂ, ආදායම් සහ වියදම් පෙන්වන අඳුරු තේමාව](.github/assets/dashboard-si.png)](.github/assets/dashboard-si.png) |

- **Cash and savings.** Move money between a wallet, bank account and piggy bank. Count notes and coins, compare them with the recorded balance and approve any adjustment.
- **Personal and business accounts.** Track income, expenses, transfers, card purchases and repayments across profiles. MoneyFlow balances each journal separately in each currency.
- **Statements and reports.** Review CSV or Excel imports before posting, check for duplicate entries and reconcile balances. Export reports as PDF, XLSX or CSV.

## Bill credits and discounts in 1.4.0

Pay Rs. 6,000 on a Rs. 5,401 router bill and the balance becomes **−Rs. 599**. Another Rs. 5,401 charge would need Rs. 4,802. If your provider has already applied the credit, tick the corresponding option before entering the reduced invoice.

රු. 5,401ක බිලකට රු. 4,025ක් ගෙවා ඉතිරිය වට්ටමක් ලෙස ලැබුණා නම් **වෙනස වට්ටමක් ලෙස යොදන්න** තෝරන්න. රු. 1,376 වට්ටම වෙනම පෙන්වන අතර වියදම රු. 4,025යි. [See examples and payment history](docs/Planning.md#discounts-and-advance-payments).

## Manage your records

Open **Profiles** to rename a profile, switch between personal and business, or delete one profile. **Settings → Manage data → Clear all data** starts a new workspace. Make a [verified backup](docs/Backup.md) first if you may need these records again.

**පැතිකඩ** තුළ නම සහ වර්ගය වෙනස් කළ හැකියි. එක් පැතිකඩක් මැකීමට `DELETE` ටයිප් කරන්න. **සැකසුම් → දත්ත කළමනාකරණය → සියලු දත්ත මකන්න** තුළ `CLEAR ALL` ටයිප් කළ විට සියලු පැතිකඩ මැකීමට තහවුරු කළ හැකියි. කලින් ගත් උපස්ථ සහ යෙදුම් අගුල ඉවත් නොවේ.

Upgrading from 1.2.0, 1.3.0 or 1.4.0? Use **Settings → Check for updates**. Earlier releases need the [Windows installer](https://github.com/Shenith2003/MoneyFlow/releases/latest). [Read the release notes](CHANGELOG.md).

| Workflow | What you can do |
|---|---|
| Bills and subscriptions | Edit a plan and enter the actual bill total separately from the payment each cycle. A Rs. 5,650 bill with Rs. 4,000 paid leaves Rs. 1,650 outstanding. |
| Installments | Track KOKO Pay, Mint Pay and PayZy installments locally. You record each payment yourself. |
| Loans and debts | Keep separate loans for the same person and review them together under that person’s name. |
| Corrections | Edit transactions, transfers, drafts, recurring entries and templates. Restore eligible deleted transactions with their receipts. |
| Accounts and people | Delete unused accounts, archive ones with history, and reassign linked loans before removing a contact. |
| Plans | Update or remove bills, goals, budgets and loan schedules while preserving posted money movements. |
| Windows setup | Choose the program folder during setup. Press <kbd>F11</kbd> to enter or leave full screen. |
| Updates | MoneyFlow checks GitHub at startup unless you disable this in Settings. Installing an update requires your confirmation, a verified backup and a signature check. |

## Protect your records

Your encrypted workspace is tied to your Windows account. **Create and verify an encrypted backup** before upgrading, moving to another computer or changing Windows profiles. Keep the passphrase separately. Exported reports and extracted receipts are unencrypted.

- [Backup and recovery](docs/Backup.md) · [Windows Hello and the app lock](docs/WindowsHello.md)
- [Accounting rules](docs/Ledger.md) · [Planning](docs/Planning.md) · [Imports and exports](docs/Imports.md)
- [Test coverage and known limits](DEVELOPMENT_STATUS.md) · [Architecture](ARCHITECTURE.md) · [Third-party notices](THIRD_PARTY_NOTICES.md)

## Build from source

MoneyFlow uses .NET 10, WPF and SQLite. Install the .NET 10 SDK for Windows x64 and run these commands from the solution folder.

```powershell
dotnet restore MoneyFlow.sln
dotnet build MoneyFlow.sln -c Release --no-restore
dotnet test MoneyFlow.Tests -c Release --no-build
dotnet run --project MoneyFlow.Desktop -c Release --no-build -- --demo
```

For the desktop smoke checks and self-contained packages, see [Build and package](docs/Installation.md#build-and-package).

<details>
<summary>GitHub updates for contributors</summary>

The primary development checkout uses a repository-local post-commit hook to push a named branch to the matching branch in `Shenith2003/MoneyFlow`. It never stages files or forces updates. A failed push leaves a local commit for retry. Other clones can opt in after reviewing the hook with `git config --local core.hooksPath .githooks`. Use `git status --short --branch` and `git ls-remote origin refs/heads/main` to confirm synchronization.

Keep personal financial records, receipts, backups and credentials outside the repository.

</details>
