# MoneyFlow architecture and implementation plan

1. Establish the ledger contract, migrate a new SQLite file, and exercise posting invariants and recovery with on-disk tests.
2. Build the WPF shell, account and transaction workflows, and historical dashboard over that contract.
3. Exercise sealed cash, counted discrepancies and split distributions. Add planning and reporting over the same ledger.
4. Integrate offline utilities and privacy controls. Test on Windows, publish a portable x64 distribution and document observed limits.

MoneyFlow.Domain defines immutable records and ILedger. MoneyFlow.Application contains queries, presentation-independent calculations and service contracts. MoneyFlow.Infrastructure implements SQLite persistence, migrations and local utilities. MoneyFlow.Desktop is the composition root and WPF presentation layer. MoneyFlow.Tests exercises the application and database against isolated files.

Amounts use checked signed 64-bit minor units with two decimal places. Dates in the register use local wall time. Debit balances are positive and credit balances are negative. Financial changes go through journals, including corrections. Plans and goals are metadata. Reports group by currency so balances in different units are never implicitly summed. The desktop passes dependencies through constructors. External services are outside the financial data path.
