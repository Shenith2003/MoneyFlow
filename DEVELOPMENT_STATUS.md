# Development status

## MoneyFlow 1.6.0

### Published Stable

[v1.6.0](https://github.com/Shenith2003/MoneyFlow/releases/tag/v1.6.0) was published as Latest Stable on 2 January 2027 from `7fc125f15f86238a2417d2b8be662ea24e73b1c9`. The public tag, asset sizes and SHA-256 digests of all five downloads matched the release. The production updater verified the signed feed and downloaded and validated the complete MSI. The published homepage and privacy policy matched the site sources.

- Release build passed with zero warnings and errors. All 359 tests passed without skips. The development, signed standalone and installed desktop checks passed in English and Sinhala. Virtual printing produced two readable pages. Forced interruption and recovery preserved the expected balance, six journals and five receipts without duplicates. Both recovery archives restored.
- The MSI and executable passed pinned self-signature and timestamp verification. Windows reports an untrusted root for this self-signed publisher. No trust settings changed. Defender reported no threats in the EXE, MSI or ZIP. Archive checks and all 18 files extracted from the signed installer matched the release.
- Separate test identities covered fresh installation, upgrade from 1.5.0 and upgrade from RC2, including custom location, repair, downgrade prevention, shortcut, file preservation, uninstall and four protected folder checks. These tests ran on Windows 11 x64. Windows 10 and clean-machine checks remain outstanding.
- The approved in-place 1.5.0 upgrade preserved the installation location and verified all 18 installed files, registration and shortcut. A metadata-only comparison found unchanged file names, sizes and modification times in the local data and cloud settings directories. The installed application passed the isolated sample smoke suite.

### Release preparation

The MSI has a new product code and targets upgrades from 1.5.0. The documentation and privacy notice cover opt-in Drive archives, interrupted saves, account-specific reconnection and optional Windows Hello unlock. NuGet reported no known vulnerable packages across the five projects, including transitive dependencies.

### Desktop integration

- Added opt-in setup, backup status, encrypted download, same-account reconnect, manual retry and close protection. An interrupted local session schedules a fresh backup on reopen. Cloud Mode keeps a failed candidate in memory, warns on close and records possible interruptions without storing the ledger.
- The Windows 11 debug desktop smoke passed 17 pages and 22 reports in both languages, 136 layout checks and 28 dialog cancellations. Scripted cloud edits exercised an outage before file ID allocation and a lost upload acknowledgment. Each retry produced exactly one confirmed posting and cleared the interruption marker.
- Google handles passkeys in the system browser. The tests did not create a Google passkey, enroll a real Drive unlock key, enable financial backup or upload any personal records.

### Drive backup and device unlock

- Opt-in local backup listens for committed changes and restores. It keeps the local ledger authoritative and retries encrypted archives with the same Drive ID after an ambiguous delivery. Confirmation requires read-back. Retention is eight verified copies per setup, separate from Cloud Mode.
- Windows protects the backup secret and optional account-specific Drive unlock key for the current Windows user. MoneyFlow checks Windows Hello consent before saving or retrieving that key. The device shortcut is a convenience feature. Keep the recovery key separately.
- All 25 focused infrastructure tests passed, including wrong-account reauthorization, concurrent writes, interrupted upload and exact restored balances. On this Windows 11 PC the interactive Windows Hello check passed with a temporary test key. The production Drive adapter uploaded a synthetic encrypted archive, downloaded and restored the expected sample ledger and balance, and confirmed deletion of that test object. No personal ledger was opened for these checks.

## Google OAuth publishing

All 348 tests passed in the Windows Debug build, including 15 Google account checks. A synthetic test advances the clock to days 8 and 35, refreshes a valid grant across restart without interactive consent, and rejects a subsequent `invalid_grant` response. The simulated dates test MoneyFlow's behavior. Actual grant lifetimes are controlled by Google.

Google Auth Platform reports **External / In production**. Verification Center requires no data access review for the current scopes. A fresh production sign-in matched the previous Google account and the three expected permissions. Refresh succeeded before and after replacing the protected Windows session. The configured Desktop client and storage mode were preserved. The check did not open a ledger or read Drive snapshots.

Google Search Console confirmed HTML tag ownership of both the [HTTPS root](https://shenith2003.github.io/) and the [MoneyFlow homepage](https://shenith2003.github.io/MoneyFlow/). The root link and tag live in the [separate GitHub Pages repository](https://github.com/Shenith2003/Shenith2003.github.io). All five public MoneyFlow files matched the published source. The first automated Google brand check could not yet confirm homepage ownership. Google requested a 24-hour wait before re-verification. Publishing the verified name on the consent screen remains pending. This is separate from the production audience setting.

GitHub Pages serves both pages and all three assets over HTTPS. Google Auth Platform saved the homepage, privacy link and the authorized host `shenith2003.github.io`. Preserve the public Search Console ownership tag in the homepage head across deployments.

The [product homepage](https://shenith2003.github.io/MoneyFlow/) and [privacy policy](https://shenith2003.github.io/MoneyFlow/privacy.html) describe the Windows app, optional Google access and data handling. The GitHub Pages branch contains only the static files in `site/`. Publish site updates with `git subtree push --prefix=site origin gh-pages` after committing on main. Keep the Google client, user sessions and account details outside the site.

## MoneyFlow 1.5.0

### Published Stable

[MoneyFlow 1.5.0 for Windows x64](https://github.com/Shenith2003/MoneyFlow/releases/tag/v1.5.0) was published as GitHub Latest from [18a9689](https://github.com/Shenith2003/MoneyFlow/commit/18a96897388c147db24f5e3263ceaa8cdd257fa6). The tag matches the executable's build commit. GitHub's sizes and SHA-256 digests matched all five uploaded assets. The production updater verified the signed feed and downloaded and verified the complete MSI.

- The pinned self-signed certificate and DigiCert timestamps verified for the MSI and EXE. Windows does not trust the certificate chain by default. Microsoft Defender reported no detections in the MSI, EXE or ZIP. Both the signed MSI and ZIP contained the same 18 files as the release folder.
- Separate test installer identities passed fresh installation, upgrades from 1.4.1 and RC2, custom location, downgrade rejection, repair, Start menu and uninstall checks. The installer rejected four protected paths covering data and cloud settings roots and subfolders.
- The in-place upgrade from 1.4.1 preserved the existing program location and the file names, sizes and modification times under the local data and cloud settings folders. All 18 installed files matched, along with the MSI registration and shortcut. The installed executable passed the isolated English and Sinhala sample checks across 17 pages, 22 reports and 136 simulated layouts. No live ledger was opened or migrated.

### 1.5.0 release checks

- The Windows 11 x64 Release build passed 347 tests with zero failures, skips, warnings or errors. Two new synthetic tests cover migration of a discounted bill, credit carryover after a lost acknowledgement, and account-bound export recovery into a new encrypted workspace.
- On one PC, two independent Google clients used the same authorized account and an isolated test workspace. Live Drive migration, second-client reopen, bill settlement, stale-write rejection, recovery key, wrong passphrase, encrypted export and previous-version restore passed. The test simulated a lost acknowledgement immediately after a successful upload. The retry confirmed the original payment without duplicating it. All three synthetic snapshots were removed and absence verified. No personal ledger was used.
- The desktop now prevents disconnect while an upload needs confirmation. A local user opening empty Drive storage can return to the local workspace to review migration. The local startup preference is available even after disconnect.
- The MSI wizard and silent install path both protect local records and Google settings from installation into their folders. The compiled wizard and installer sequence checks passed.
- The interrupted-write probe restored both archives, retained the original two journals after rollback and committed all four entries once on retry. Windows Print to PDF produced two readable pages. The NuGet audit reported no known vulnerable direct or transitive dependencies across the five solution projects.

### 1.5.0 preview verification

The earlier Windows x64 preview was packaged from [7126994](https://github.com/Shenith2003/MoneyFlow/commit/7126994476ec5976e20c8204616f17d53f538c63). The following results describe that build. Google credentials are never bundled.

| Check | Observed result |
| --- | --- |
| Windows 11 x64 Release | 345 tests passed, zero failures, skips, build warnings or errors |
| Cloud | 55 focused tests passed. Synthetic OAuth loopback and Drive HTTP responses covered sign-in, subject isolation, encrypted migration, a lost upload acknowledgement, quota failures, concurrent changes, retention and recovery |
| Desktop | Both language variants passed 17 pages, 22 reports, 136 simulated display layouts and 28 dialog cancellations. A memory-only test posted 12.34 against 50.00 and reopened the remote sample at 37.66 |
| Accounting and recovery | The interrupted local write rolled back to 2 journals. The retry left 6 journals, 5 receipts, one cash count and 94,000 minor units. No duplicated entries. Both archives restored |
| Package | All 18 files extracted from the signed MSI and ZIP matched. Separate installer identities exercised fresh setup, upgrades from 1.4.1 and RC2, repair, downgrade rejection and removal |
| Defensive checks | Pinned self-signed signatures, timestamps and update checks passed. Defender reported no detections for the MSI, EXE or ZIP. NuGet reported no known vulnerable direct or transitive dependencies across five projects |

### Live Google sign-in and Drive check

- Configured a dedicated project with the Drive API, an external audience in Testing, one approved test user and a Desktop OAuth client. The saved scopes were `openid`, `userinfo.email` and `drive.appdata`. No paid service was enabled.
- On Windows 11 x64, 41 Google account and Drive adapter tests passed again. A separate live check called the preview's Release adapters directly. System-browser consent and verified account matching passed. A new account adapter reopened the Windows-protected session, refreshed it and verified the same Google subject.
- Drive generated a file ID in `appDataFolder`. The adapter uploaded 32 random bytes, downloaded an exact match and deleted the test file. The check never opened a financial workspace or changed the default storage mode.

The [live acceptance checklist](docs/GoogleDrive.md#live-acceptance-checklist) includes recovery on a second physical PC and switching between two real Google accounts. Those checks remain open. Clean Windows 10 and 11 testing, hardware power-loss testing and independent financial and security assurance also remain open.

### Development checks

- An additional test through the real HTTP transport with a simulated Google endpoint reproduced a first-save naming mismatch. The initial snapshot now uses a single zero in the hex-only namespace. Initial creation, later saves and a second client's recovery passed through the same transport. All 55 focused tests passed. The authenticated snapshot context also covers the salt when using a recovery key.

- The 1.5.0 preview adds the Google setup screen, encrypted migration with a separate consent step, save verification, version selection, recovery, encrypted export and device switching. Existing local workspaces stay separate. The 54 focused cloud tests passed, including a same-parent write race, retry after lost confirmation, retention and cross-account export rejection.
- A Windows 11 WPF test posted an expense through the in-memory publication callback, reopened the simulated remote copy and verified the wallet total. The English and Sinhala sign-in screens were inspected. The regular desktop checks also passed. This earlier run used simulated accounts.

- The first 51 synthetic cloud tests passed on Windows 11, including mock OAuth and Drive responses, encrypted token storage, in-memory SQLite, encrypted snapshot restore, conflict and retry cases. That run used no real Google access or financial records.

## MoneyFlow 1.4.1 internal audit

- [Stable 1.4.1](https://github.com/Shenith2003/MoneyFlow/releases/tag/v1.4.1) built from `c1f26c9` passed 290 tests, bilingual desktop checks and installer tests in isolated product identities. Defender reported no detections. All five public digests matched, the updater verified the complete MSI, and an in-place 1.4.0 upgrade preserved workspace file sizes and modification times. All 17 installed files and registration matched. No live ledger was opened. This release has no Google integration.

- Thirteen balanced but inconsistent synthetic fixtures previously passed the database check. All thirteen now fail safely in **Check integrity** and backup creation without writing to the source. All 46 focused accounting, refund, archive and recovery checks passed. Five projects reported no known vulnerable packages after refreshing NuGet advisory data.
- Verification now compares request data with indexed journal fields and reconstructed lines, checks refund limits over time, matches linked reversals and completed transfers, and recalculates exchange details. The shared validator runs before restoring a snapshot. Diagnostics exclude private transaction details.
- This is an internal consistency and defensive implementation review using disposable data. It cannot certify an entered amount against a real statement, validate a supplier invoice, or replace external accounting and security review.

## MoneyFlow 1.4.0 for Windows x64

- [Stable release](https://github.com/Shenith2003/MoneyFlow/releases/tag/v1.4.0) built from `9baaa5d`. All five public asset sizes and SHA-256 hashes matched the local files. The production updater downloaded and verified the signed descriptor and full installer. Both binaries passed the pinned certificate and timestamp checks. Windows does not trust the self-signed chain by default.
- Windows 11 Pro x64 Release build completed with zero warnings or errors. All 277 automated tests passed with no skips. Coverage includes credit across multiple cycles, discounts, partial payments, edits, reversals, historical balances, linked expenses and backup validation.
- All 17 files matched after extraction from the signed MSI and ZIP. Separate installer identities passed fresh install, upgrade from 1.3.0 and RC2, downgrade protection, repair and uninstall. The published MSI upgraded an existing 1.3.0 installation in place. All 17 installed files, original folder, registration and shortcut were verified. Three workspace files retained their sizes and modification times. The live ledger was never opened.
- Microsoft Defender reported no detections for the EXE, MSI or ZIP. NuGet reported no known vulnerable direct or transitive dependencies in any of the five projects at verification time.
- All eight targeted installment cases passed, including four additional checks for the amount proposed after redistributing earlier unpriced installments and for the closing credit on a fully covered purchase.
- The English and Sinhala desktop checks used sample data. Paying 4,025 on a 5,401 bill with a 1,376 discount settled the bill. Paying 6,000 on a separate 5,401 bill left a balance of −599 and reduced the following 5,401 bill to 4,802. Wallet activity, calendar and report totals were checked. The desktop suite exercised 17 pages and 22 reports in both languages, 136 simulated layouts and 28 dialog cancellations. The isolated desktop process now has 15 minutes to finish on slower systems.
- A sample from the signed 1.3.0 app upgraded from planning schema 2 to 3 with 40 journals, 24 existing tables and the original protected key preserved. Restoring an older archive with a separate key and resetting the isolated copy also passed. Existing payments default to zero discount.
- Application and migration tests used isolated data. Windows 10, a clean Windows 11 installation and independent security and accounting reviews remain outstanding.

## MoneyFlow 1.3.0 for Windows x64

- [Latest stable release at publication](https://github.com/Shenith2003/MoneyFlow/releases/tag/v1.3.0) built from `e75e88e`. All five published asset hashes matched. The updater retrieved the public signed descriptor and verified the full MSI download. Both binaries passed the pinned certificate and timestamp checks. The self-signed chain remains untrusted by Windows.
- All 17 files extracted from the signed MSI matched the package. Separate installer identities exercised a fresh setup, 1.2.0 and RC2 upgrades, repair, downgrade rejection and uninstall. The published MSI upgraded an existing 1.2.0 installation in place. All 17 installed files, registration, shortcut and unchanged workspace file sizes and timestamps were verified without opening the actual ledger.
- The isolated 1.2.0 sample preserved 40 journals, 24 tables and its protected key. A separately keyed copy was restored and reset. The interrupted-write probe recovered and retried without duplicate entries. Defender reported no detections for the MSI, EXE or ZIP and NuGet reported no vulnerable dependencies across the five projects at verification time.
- The post-release verification script now reports installer success only when it ran those tests. The artifact-only path was exercised separately, with the product lifecycle verified in isolation.

- Windows 11 Pro x64 Release build completed with zero warnings or errors. All 250 automated tests passed with no skips, including scope checks, rollback after an injected failure, receipt migration, stale edits, balance protection and reset followed by onboarding.
- The desktop sample covered profile editing and confirmed deletion in English and Sinhala. Reset cancellation preserved all postings. Both languages passed 17 pages, 22 reports, 136 simulated display layouts and 28 modal cancellation checks in total.
- A profile with cross-profile transactions or shared allocation history is protected against deletion. A whole-workspace reset clears the active database and keeps separate backups, original files, app lock and backup configuration. Individual account deletion requires no dependent activity beyond an opening balance.
- Testing used isolated records. Windows 10, a separate clean Windows 11 installation, physical power failure and independent security and accounting review remain outstanding.

## MoneyFlow 1.2.0 for Windows x64

- The initial installer inspection held the MSI open while signing. Running the read-only wizard check in its own process fixed this. A fresh MSI was signed and the update client accepted its signed descriptor, rejected altered version, digest, certificate and signature fields and refused unrelated installer data.

- Tested on Windows 11 Pro x64 build 26300. The signed 1.1.1 application created an isolated sample with 40 journals. After the upgrade, 13 sets of original table data matched, including receipts, settings and postings. The protected database key stayed unchanged. Restoring the older planning archive under a fresh key and then upgrading also preserved the data.
- The desktop run passed English and Sinhala navigation, 136 simulated display layouts, 26 modal cancellation checks, F11 and Esc transitions from normal and maximized windows, deletion and receipt recovery. A normal launch can check a signed update descriptor on GitHub. Installation requires approval, the expected MSI digest and a verified encrypted backup.
- Remaining validation includes clean Windows 10 and 11 systems, physical power interruption and third-party professional review. This internal accounting and defensive security review used synthetic records. It should not be taken as independent certification.

- Added editable bills, separate invoice and payment amounts, corrections to previously paid totals, and configurable KOKO Pay, Mint Pay and PayZy installment schedules. A contact can hold multiple receivables and debts with separate balances. The planning upgrade preserves recorded due-date totals and links existing loan plans to contacts. Backups support both planning schema versions.
- 215 automated Release tests passed on Windows 11 with no skips. The suite includes variable invoices, rounding of the last installment, plan edits, migration from planning schema 1, repeated borrowing, repayment, reassignment and restoration to a separately keyed database.

- Windows setup has branded artwork and a native folder selection step. The WiX build and static MSI checks verified the dialog sequence, browse and path validation, separation from the user data directory, repair and removal controls.

- Five trial balance and posting checks passed. They compare raw entries and nine independently expected balances across two profiles and currencies, cover backdated card settlement limits, and confirm that invoice-ordered refunds preserve repeated split categories. The posting engine now checks the later payment timeline before admitting an earlier card payment and reserves later credits without reordering invoice lines.

- The internal storage review reproduced 14 missing checks in 16 scenarios. The in-app integrity check now shares the backup and restore validator, including receipt metadata, protection triggers, approved cash adjustments and allocation links. All 16 cases passed after the fix.
- The Windows 11 smoke run verified a long passphrase, an encrypted archive, its restored balance, and the automatic safety copy. The restore field now accepts the full length supported by the original migration prompt. The lock and scheduled password fields retain their original limits.

- The internal accounting review reproduced a bill overpayment on a historical date and a status calculated using today's date on old statements. New and linked payments now check every affected date, including later reversals. Statement status uses its cutoff up to today. Three regression cases failed before these fixes and the 19 focused planning, analytics and reporting checks passed afterward.
- These checks use fictional transactions and do not rewrite existing payment history. They cover both sides of a leap-day boundary, payment and reversal dates, restricted cash, principal and interest, split refunds, currency rounding and fee ownership. They are not independent professional assurance.

## MoneyFlow 1.1.1 for Windows x64

- The signed 1.1.1 executable and MSI passed checks against the pinned self-signed certificate and a separately verified DigiCert timestamp. The checks rejected an unsigned executable and a mismatched certificate fingerprint. Defender reported no detections in the executable, ZIP or MSI. Windows can still display an unknown publisher warning. See [installer verification](docs/Installation.md).
- The Windows installer uses a higher numeric version than RC2. Fresh install, RC2 upgrade, downgrade rejection, custom folder retention, repair, Start menu registration and uninstall passed on Windows 11 x64. All 17 installed files matched the package. The unrelated test file survived. The PowerShell verification script now handles an empty Windows Installer product list correctly.
- Microsoft Print to PDF produced a readable two-page synthetic statement. Both pages were rendered and checked for content. This test exercises the driver separately from the app's interactive print dialog.

- Added ten lock and consent checks for a total of 169 passing automated tests with no skips. A separate interactive Windows Hello check using the application broker returned Verified on Windows 11 build 26300. The check did not open a financial workspace.
- Two isolated process interruption runs with `scripts/Test-InterruptedWrite.ps1` verified rollback, preservation of committed records and receipts, retry handling and recovery from archives. These runs do not simulate physical power loss.

### Changes through 1.1.0 RC2

- Pinned the self-contained app host, .NET runtime, desktop runtime, SQLite provider and Windows data protection package to 10.0.16. NuGet audit failures and reported advisories now fail the build.
- Added session configuration checks, refusal to overwrite stale settings and additional accounting acceptance checks. All 159 tests passed. Windows smoke submitted a draft and cash count, verified rendered statements and exercised two languages and non-US regional formats.
- Restore validates account protection triggers, receipt ownership and the complete recorded cash count. Forty-eight focused recovery and ledger checks passed, including failed destinations and recovery into a separately keyed workspace.

- Added MSI setup and checks for repair, uninstall, file integrity and Start menu registration. Testing identified an incorrect Windows build check and a missing repair path. Both were corrected and the installer lifecycle passed on Windows 11.
- All ten runtime and provider packages passed NuGet signature checks. After review of two CA2100 findings, the ledger and archive checks require constant query text and bind data separately. CA2100 is locally suppressed at the three reviewed command assignments. A nonconstant call failed compilation under CA1857. Only embedded, allowlisted migrations can supply scripts.

The stable release targets Windows x64. Review the validation limits below before using real records. The program opens an empty workspace by default. Use `MoneyFlow.exe --demo` to try fictional records in a separate temporary folder.

### Completed

- Five .NET 10 projects, WPF desktop, SQLite migrations, independent personal and business profiles, account history and transfers across profiles.
- Balanced postings per currency, splits, linked corrections and reversals, refunds, foreign transfers, separate fees, pending transfers, credit cards, loans and owner equity.
- Physical containers, denomination counts, approved discrepancies, atomic distributions, challenges, closed history and savings goals. Reversed transfers, fees and movement within the selected containers are excluded from physical savings contributions.
- Budgets with parent category matching, bills, subscriptions, installment tracking, assets, historical valuations, recurring calendar projections, import review and a local rules-based assistant.
- Journal recovery with linked offsets and validated reposting, embedded receipts, category suggestions, atomic first-run setup and settings and English and Sinhala workflows.
- Dashboard, register and report period snapshots load off the UI thread. Privacy mode covers the workspace and suppresses entry shortcuts. Local PDF, XLSX and CSV exports are available.
- Live database encryption, Windows-user-protected keys, manual and scheduled encrypted archives, verified restore, legacy upgrades and optional Windows Hello. Read [backup and recovery](docs/Backup.md) before changing computers or upgrading.

### Verification

- The Release build finished without warnings or errors. All 169 tests passed with no skips, including a failed first-run setup followed by a clean retry. The automated suite covers financial invariants, import matching, posting retries, encrypted migration and restore, receipt integrity, localization, consent handling and idle timeouts. A separate interrupted-write fixture recovered all committed records. [Ledger measurements](docs/Ledger.md) cover 10,000 journals.
- Windows smoke runs on an isolated database rendered 17 pages and 22 reports in English and Sinhala, cancelled 16 dialogs and checked privacy during a pending register read. Tests include receipt recovery from a historical period, DPAPI settings integrity, direct multi-page PDF and local OCR of a generated English receipt. The published self-contained executable passed the same checks.
- NuGet reported no known vulnerable direct or transitive packages from the configured source. The [distribution notices](THIRD_PARTY_NOTICES.md) identify shipped dependencies. Restore previously retained a stale provider and the app refused to open. The build now forces dependency resolution and requires a fresh smoke result.
- Visual checks covered both themes, a narrow layout and selected forms. The desktop smoke check passed 136 logical layouts across two languages, 125% and 150% scaling, 1366×768 and 1920×1080, including keyboard and accessible-name checks on primary controls. This simulates sizing without changing Windows display settings. The sample two-page PDF was inspected for Sinhala text, page breaks and row coverage.

### Remaining field validation

1. Test on clean Windows 10 and Windows 11 systems, different display scales, regional settings, accessibility tools and provisioned [Windows Hello](docs/WindowsHello.md) hardware. Test Windows Hello enrollment and fallback under different device policies.
2. Exercise physical printers, notification delivery, alternate backup drives and interruption during real device removal or power loss. Verify representative bank files and independently reconcile statements and reports with an accountant.
3. Obtain independent security and recovery review. For publicly trusted publisher identification, sign a future release using an externally validated code-signing identity.

### Known limits

- Money uses hundredths. Totals remain separate per currency. No exchange-rate feed, historical cost-basis or tax computation. Shared allocations provide a reporting view. Owner accounts retain their full original balances.
- Supported mistakes can be removed and restored. Linked workflows have separate rules. Schedules require explicit posting and interest is entered manually. Balances are historical, while editable names and restriction flags reflect current metadata.
- Some validation and system messages remain in English. Entered names, categories and references are preserved. Windows OCR is detected at runtime. The optional Tesseract and Sinhala OCR path was unavailable for testing.
- PDFs contain rendered pages with a limit of 5,000 rows or 200 pages. Report exports and extracted receipts are unencrypted. Reminders and automatic backups run only while MoneyFlow is open. Privacy mode can be dismissed without authentication, so use the lock when away.
- App lock and database encryption depend on the Windows account. Preserve the entire local folder and separate verified portable backups. Legacy version 1 archive imports require memory for the complete database and support up to 1 GiB. See [installation](docs/Installation.md) for the upgrade procedure.
