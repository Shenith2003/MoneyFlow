# MoneyFlow architecture and implementation plan

1. Establish the ledger contract, migrate a new SQLite file, and exercise posting invariants and recovery with on-disk tests.
2. Build the WPF shell, account and transaction workflows, and historical dashboard over that contract.
3. Exercise sealed cash, counted discrepancies and split distributions. Add planning and reporting over the same ledger.
4. Integrate offline utilities and privacy controls. Test on Windows, publish a portable x64 distribution and document observed limits.

MoneyFlow.Domain defines immutable records and ILedger. MoneyFlow.Application contains queries, presentation-independent calculations and service contracts. MoneyFlow.Infrastructure implements SQLite persistence, migrations and local utilities. MoneyFlow.Desktop is the composition root and WPF presentation layer. MoneyFlow.Tests exercises the application and database against isolated files.

Amounts use checked signed 64-bit minor units with two decimal places. Dates in the register use local wall time. Debit balances are positive and credit balances are negative. Financial changes go through journals, including corrections. Plans and goals are metadata. Reports group by currency so balances in different units are never implicitly summed. The desktop passes dependencies through constructors. External services are outside the financial data path.

## Runtime boundaries

Before opening a live database, the desktop loads the Windows-user-protected settings and checks any configured application lock. A single-use ticket binds the successful check to those settings. SQLite3 Multiple Ciphers protects new databases with random keys wrapped by Windows DPAPI. The portable archive carries its own encrypted snapshot. A plaintext upgrade requires explicit confirmation, a verified archive and an integrity check on the migrated candidate. See [Backup and recovery](docs/Backup.md).

The journal tools migration adds versioned category paths, receipt bytes with integrity digests, journal links and removed-entry history. Files selected in the desktop are inserted in the posting transaction and excluded from serialized posting JSON. Corrections and recovery reuse immutable receipt records. Removal produces an offset on the original date. Recovery must pass the ordinary posting and balance checks.

Deleting the last receipt reference also removes its file. Profile deletion and workspace reset build temporary ID sets, check the reviewed scope under a write lock, remove dependents and validate the remaining data before commit. Only these operations and deletion of a sole opening balance remove posted journals. The journal delete guards are recreated in that same transaction. A reset also clears audit events. Other deletions preserve the events and use their indexed IDs to avoid reusing a deleted identity.

Dashboard, register and reports share the same period snapshot contract. One deferred SQLite transaction supplies both account balances and journals for each view. A serialized worker loads those records. The dispatcher discards out-of-date results on navigation, filter or privacy changes. Graphs and some specialized drill-downs still use separate reads.

The app opens a named mutex per Windows user and creates a Ledger under LocalApplicationData. The composition root supplies it to the main window and workspace view model. The latter owns the active profile, currency, period and account filter. WPF page builders share presentation controls. Current forms have event handlers for validation and confirmation. The accounting logic runs independently of WPF.

Each writer opens a connection and takes an immediate SQLite transaction. A posting session expands validated requests into ordered lines, checks each currency, verifies affected balance timelines and commits once. Database triggers prevent changing posted rows. The writer gate also covers the safety snapshot and replacement during restore. Saved occurrences advance in the same transaction as their approved posting. The application never schedules a silent debit.

The ledger migration files are embedded. Schema 1 creates the journal and schema 2 adds contacts and historical allocation changes. The plan schema has its own version row and initializes in the same transaction. [Ledger rules and schema](docs/Ledger.md) documents invoice allocations, rounding and recovery. [Planning](docs/Planning.md) explains when actual entries are created. The optional OCR executable is local. The assistant provider can propose a posting but the desktop obtains confirmation.

## Google Drive

Local mode keeps the on-disk ledger authoritative. After a successful commit, `LocalChanged` signals an optional `LocalDriveBackup` worker. A single worker groups edits, creates a verified encrypted `.mfb`, and retains its file ID and digest for retry. An interrupted session triggers a fresh backup on reopening. `DriveArchive` checks the uploaded bytes before trimming only that setup’s history. Backup files use a separate namespace from Cloud Mode.

Cloud Mode uses the same ledger rules and schema on a private in-memory SQLite connection. Each write transaction runs on a separate memory image. A synchronous callback publishes the encrypted candidate after validation. Readers see the prior confirmed version until the new candidate is verified and swapped in.

The desktop holds an unconfirmed cloud edit encrypted in memory for retry. An empty marker records possible interruption for the next launch. Google handles browser passkeys. The optional Drive unlock shortcut uses Windows Hello for app-level consent and current-user DPAPI for the account-specific decryption key.

The storage transport is scoped to a verified Google subject and Drive app data. A snapshot carries parent identifiers in authenticated metadata. Each writer checks current versions before and after an immutable upload. A competing branch requires explicit selection. There is no cross-account merge or central database. See [Google Drive](docs/GoogleDrive.md) for setup and limits.

## Verification approach

Integration tests create isolated SQLite files and exercise failures as well as successful postings. The Windows-only smoke option creates a new sample database, runs the WPF dispatcher, renders views into the ignored artifacts folder, opens and cancels modal workflows, and exits with a process result. The portable packaging script reruns these checks against the published binary. No financial records from the default workspace enter builds or tests.
