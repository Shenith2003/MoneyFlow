# MoneyFlow architecture and implementation plan

1. Establish the ledger contract, migrate a new SQLite file, and exercise posting invariants and recovery with on-disk tests.
2. Build the WPF shell, account and transaction workflows, and historical dashboard over that contract.
3. Exercise sealed cash, counted discrepancies and split distributions. Add planning and reporting over the same ledger.
4. Integrate offline utilities and privacy controls. Test on Windows, publish a portable x64 distribution and document observed limits.

MoneyFlow.Domain defines immutable records and ILedger. MoneyFlow.Application contains queries, presentation-independent calculations and service contracts. MoneyFlow.Infrastructure implements SQLite persistence, migrations and local utilities. MoneyFlow.Desktop is the composition root and WPF presentation layer. MoneyFlow.Tests exercises the application and database against isolated files.

Amounts use checked signed 64-bit minor units with two decimal places. Dates in the register use local wall time. Debit balances are positive and credit balances are negative. Financial changes go through journals, including corrections. Plans and goals are metadata. Reports group by currency so balances in different units are never implicitly summed. The desktop passes dependencies through constructors. External services are outside the financial data path.

## Runtime boundaries

The app opens a named mutex per Windows user and creates a Ledger under LocalApplicationData. The composition root supplies it to the main window and workspace view model. The latter owns the active profile, currency, period and account filter. WPF page builders share presentation controls. Current forms have event handlers for validation and confirmation. The accounting logic runs independently of WPF.

Each writer opens a connection and takes an immediate SQLite transaction. A posting session expands validated requests into ordered lines, checks each currency, verifies affected balance timelines and commits once. Database triggers prevent changing posted rows. The writer gate also covers the safety snapshot and replacement during restore. Saved occurrences advance in the same transaction as their approved posting. The application never schedules a silent debit.

The ledger migration files are embedded. Schema 1 creates the journal and schema 2 adds contacts and historical allocation changes. The plan schema has its own version row and initializes in the same transaction. [Ledger rules and schema](docs/Ledger.md) documents invoice allocations, rounding and recovery. [Planning](docs/Planning.md) explains when actual entries are created. The optional OCR executable is local. The assistant provider can propose a posting but the desktop obtains confirmation.

## Verification approach

Integration tests create isolated SQLite files and exercise failures as well as successful postings. The Windows-only smoke option creates a new sample database, runs the WPF dispatcher, renders views into the ignored artifacts folder, opens and cancels modal workflows, and exits with a process result. The portable packaging script reruns these checks against the published binary. No financial records from the default workspace enter builds or tests.
