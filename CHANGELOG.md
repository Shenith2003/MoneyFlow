# Changelog

## 1.6.0 • Automatic Drive backup and Windows Hello

- Keep working locally and opt in to encrypted Drive backups after each save. MoneyFlow verifies uploads, retries interrupted backups and keeps up to eight recent archives per setup after cleanup.
- Check the latest verified backup, download an encrypted archive or reconnect the same Google account in Backup & restore. Closing with an unconfirmed backup brings up a warning.
- Cloud Mode retries temporary failures while open and warns on restart if the last save was interrupted. Google manages passkeys in your browser. Windows Hello can unlock an existing Drive workspace on a supported Windows 11 device after setup.

## 1.5.0 • Google Drive

- Choose encrypted Google Drive storage on first run. Existing local workspaces stay local until you explicitly choose a different mode.
- Use Settings to connect, review migration, check storage and verify a save. Recover a version from Drive or a separately exported encrypted copy.
- Drive needs a dedicated desktop OAuth client. See the [setup guide](docs/GoogleDrive.md). The app blocks disconnect during an unconfirmed upload and helps existing users review migration before creating a blank Drive workspace.
- The installer protects the local data and cloud settings folders. Live sign-in, encrypted migration, sync and recovery passed with synthetic data on two clients on one Windows 11 PC. Testing across separate PCs remains open.

## 1.4.1 • Journal and backup checks

- Verify stored transaction details against the posted entries, including fees, splits, refunds, completed transfers, reversals, exchange rates and rounding.
- Stop an inconsistent archive before replacing a workspace. The same checks run from **Check integrity**. No account balances are rewritten.

## 1.4.0 • Bill credits and discounts

- Overpay a bill or subscription and see the negative balance roll into later cycles. Fully covered dates no longer generate reminders. Enter a net invoice when the provider has already deducted the credit.
- Enter the discount alongside the amount actually paid, or calculate it from the remaining gap. Edit a discount on an existing payment or link a previously posted expense. The wallet and expense reports reflect only actual payments.
- Review the incoming credit, payment, discount and signed balance in bill history and reports. Reversals remove the payment and its discount from the effective reversal date.
- Planning schema 3 assigns zero discount to existing payments. Back up before upgrading. Older applications cannot open the upgraded planning database.

## 1.3.0 • Profiles and data management

- Rename a profile, change its type or permanently delete an independent profile. Clear the entire active workspace separately in Settings. Both actions show the affected records and require typed confirmation.
- Edit eligible entries and transfers, update saved drafts and templates, and replace or detach receipts. Review standalone cash observations without changing the ledger.
- Delete unused accounts and contacts. Move linked debts to another contact before deletion. Edit or delete plans while keeping posted expenses, loan balances and payment history.
- The first launch updates receipt deletion rules and adds an index to prevent ID reuse. Upgrading the program does not invoke either clearing action.

## 1.2.0 • Variable bills, installments and updates

- Edit bills and subscriptions, enter an invoice amount separately from the current payment and correct a previously paid bill total. Track KOKO Pay, Mint Pay and PayZy schedules locally.
- Record multiple loans with the same contact and see separate debt and receivable totals. Reopen a deleted transaction from the recovery list. Press F11 for full screen.
- Choose a program folder in the installer. Check GitHub for signed updates on startup or on demand. An in-app upgrade requires confirmation and a verified encrypted backup.
- Fixed historical bill status, backdated bill and credit card overpayments, and refunds with repeated split categories. Strengthened validation of archived receipts, cash counts and contact links.
- Upgrade from 1.1.1 with the MSI once. Confirm a verified backup before upgrading. The new planning schema requires 1.2.0 or later.

## 1.1.1 • Windows x64

- Added timestamped self-signed signatures for the installer and application. Verification checks the public certificate fingerprint and the timestamp separately. Windows can still display an unknown publisher warning.
- Bumped the numeric Windows Installer version above RC2 and added upgrade, downgrade protection and location preservation checks.
- Improved navigation on small displays, added localized accessibility names and checked both languages at 125% and 150% logical scaling.
- Expanded lock, Windows Hello, process interruption, receipt recovery and virtual printing checks.

## 1.1.0-rc.2 • Windows Installer

- Added per-user MSI setup, a Start menu shortcut, repair, uninstall and a script to verify the installed package and scan release assets.
- Updated the x64 host, .NET runtime, SQLite provider and Windows data protection package to 10.0.16. Added build checks for package advisories and constant SQL text.
- Strengthened backup validation and local lock configuration handling. Added regression coverage for failed restores, external settings changes and financial statements under different regional settings.

## 1.1.0-rc.1 • Windows x64

- Encrypted the live workspace and added a verified backup before upgrading existing databases. Added archive version 2, legacy import, startup lock checks, idle protection and optional Windows Hello.
- Added embedded receipts, recoverable journal removal, subcategories, parent filters, recurrence projections and atomic preference updates.
- Added direct PDF export, optional offline Windows OCR, English and Sinhala workflow labels, system appearance refresh and privacy mode that hides the whole workspace.
- Fixed filtered amounts for exchange, split and fee entries, physical savings totals after cancellations, matching of combined fee debits and recovery in historical registers.
- Moved primary period reads off the UI thread. Added signed packaging support, dependency notices, bilingual smoke checks and packaging validation.

## 1.0.0 • Windows preview

- Introduced an offline WPF desktop application with English and Sinhala interface text, system, light and dark appearance, onboarding and isolated sample workspaces.
- Added double-entry SQLite journals, immutable corrections, fees, loans, cards, splits, transfers in transit and explicit currency exchange.
- Added physical savings containers, LKR denomination counting, reconciliation, opening and split distribution.
- Added profiles, management allocations, contacts, bills, budgets, savings plans, manual valuations, reports and calendar.
- Added statement mapping, reviewed offline assistant proposals, external receipts, spreadsheet and print exports, local app lock and encrypted backups.
- Added Release tests, Windows UI smoke mode and self-contained x64 packaging scripts.

See [development status](DEVELOPMENT_STATUS.md) for release limitations.
