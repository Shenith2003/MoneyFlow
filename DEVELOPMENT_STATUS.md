# Development status

## 1.1.0 release candidate in development

- Added journal recovery with linked offsets and audited reposting, verified receipt storage, profile category paths, atomic settings, parent budget matching and recurrence projections. The focused journal integration tests pass. UI and packaged release verification are in progress.
- Encrypted SQLite storage and portable backups passed 31 focused tests including legacy migration, tamper detection and restore. The first desktop smoke launch used stale native dependencies and correctly refused to create a plaintext database. A fresh restore and Windows executable checks are required.
- A forced restore resolved the provider issue. The desktop now checks the local lock before opening the database, offers optional Windows Hello on supported devices and requires a verified safety backup to upgrade an older workspace. Session tests pass. Live biometric or PIN consent still needs a provisioned device and a human operator.
- Windows smoke passed on 17 pages and 22 reports in both English and Sinhala and 16 cancelled dialogs, including receipt actions and profile subcategories. Two A4 PDF pages rendered Sinhala and wrapped text correctly. PDF exports are unencrypted image-based documents, limited to 5,000 rows or 200 pages. Use CSV or XLSX for machine-readable data.
- Release passed 130 automated tests. Dashboard, register and report reads use matching period snapshots off the UI thread. A second smoke pass covered privacy mode while a register read was pending. The advisory check found no vulnerable packages among direct or transitive NuGet dependencies from the configured source.
- The expanded suite passed 133 tests after correcting register values, physical savings activity and matching of statement fees. Smoke also verified recovering a newer account's receipt from an older register period and reading a generated English receipt with Windows OCR.
- The previous preview results below are historical. They do not certify this candidate.

## 1.0.0 Windows preview

The portable Windows x64 preview is available for evaluation with separate test records. It has not been independently audited or approved for production accounting.

### Delivered scope

- Five .NET 10 projects, Windows x64 WPF app, SQLite schema and migrations, offline onboarding and an isolated sample workspace.
- Double-entry postings, splits, refunds, linked reversals, adjustments, historical balances, pending and foreign transfers, separate fees, credit cards and owner equity.
- Physical containers, count-only reconciliation, approved discrepancies, atomic split distributions, challenges and read-only closed history.
- Personal and business profiles, contact directory, historical share reporting, plans, loan servicing, subscription payments, budgets, multi-account goals, valuation history and calendar.
- Dashboard filters, balance masking, category and period charts, 22 report choices, reviewed imports, receipt linking, CSV and XLSX export, Windows printing and an offline rule-based assistant.
- Local lock, auto-lock, encrypted snapshots, verification and safety backup before restore. See [Backup and recovery](docs/Backup.md).

### Verification

The initial workspace contained no project files. The Windows development machine has .NET SDK 10.0.200 and a Windows x64 desktop runtime. The Release build passed with zero warnings and zero errors. The current automated run passed 85 tests with no failures. Tests cover financial invariants, migrations, rollback and persistence, backup integrity, schedule retries, allocations, imports, local assistant parsing, reporting, and a 10,000-journal workload. See [ledger measurements](docs/Ledger.md).

The interactive Windows smoke harness rendered 17 pages and 22 report choices, opened and cancelled six dialogs, checked the masked amount, and applied Sinhala and dark and light modes. Screenshots were inspected for onboarding, dashboard, transaction list, physical savings, reports and key dialogs. A sample-only self-contained executable launched and passed the smoke test. The NuGet direct and transitive advisory scan reported no vulnerable packages after upgrading the native SQLite bundle. These checks do not validate every UI interaction, data format, printing driver or operating system.

The packaging run rebuilt and retested the solution and ran the published executable in a separate temporary workspace. The first archive script encountered an unavailable PowerShell file-hash command after publishing. The replacement uses .NET streams to compare each ZIP entry with its source and creates a separate SHA-256 checksum. The archive is restricted to the program, guides and schema references.

### Limitations and next checks

- Run acceptance testing on clean Windows 10 and 11 machines, including non-English regional formats, accessibility, high display scaling, large imports, notification delivery, power interruption and removable backup drives. The binary is unsigned. Plan independent accounting, security and recovery reviews before real-world use.
- Sinhala covers navigation and many workflows. Several controls, exports, enum labels, validation messages and advanced forms still use English. System appearance is read at startup and when preferences are applied. Dialog forms rely partly on WPF event handlers. Further separate them into view models and move larger account and report reads off the UI thread.
- Amounts use hundredths. Totals stay separate per currency. Exchange variance compares the actual proceeds with the supplied quote. There is no historical cost-basis or tax calculation. Balance history follows effective dates, while editable account names and restrictions use current metadata. Shared allocation is a reporting view. It leaves the owner's actual statement and profit unchanged.
- Reversals and corrections preserve the register. There is no separate recycle bin or universal undo. Templates and recurring entries require manual review. Only the next saved occurrence is shown on the calendar. Installment interest is entered manually. Category paths are labels rather than a nested category tree. Count comparisons use the recorded balance at the time of counting. Imports flag candidates and require review.
- Privacy mode masks balances on display. Free text and editable fields can reveal sensitive information. The live SQLite file uses Windows user-directory access controls and is not encrypted by the app. No Windows Hello sign-in. Backups include attachment paths only. Use system disk encryption and secure separate copies of receipts. Scheduled backups and reminders run only while the app is open.
- Receipt OCR requires a separate local Tesseract installation. It was unavailable on this machine. Parsing was exercised with text fixtures. Windows printing and PDF output need a driver and were not physically printed. No generative AI, cloud sync, bank credentials or mandatory external services.
