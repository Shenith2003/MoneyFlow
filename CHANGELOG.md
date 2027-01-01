# Changelog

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
