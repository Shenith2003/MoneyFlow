# Ledger and data integrity

MoneyFlow calculates account balances from the journal. The Accounts table has no editable balance column. For a statement as of a date, use the sum of that account's posted entries through the last tick of the selected day. Each currency is reported independently.

## Amounts and dates

- All amounts are signed 64-bit integers in hundredths. Rs. 12,345.67 is stored as 1,234,567. The engine currently assumes two decimal places for every currency. Do not use it for instruments requiring different precision.
- Positive entries are debits. An asset of Rs. 100 has a balance of +10,000. Debt of Rs. 100 has a balance of −10,000. The account form accepts a positive opening debt and converts it to this signed amount. On a liability statement, integrators should pass a negative actual balance when reconciling a debt.
- Store the effective date and time as local wall-clock ticks. They do not shift when a backup travels between time zones. Audit timestamps use UTC. A date range includes both endpoints.
- Balances reflect the effective time of financial entries. Account names, classifications, current accessibility and other editable metadata are displayed as they stand today. They are not a history of previous labels or restrictions.

## Posting rules

The following table gives the direction of normal positive amounts. Reversing a journal negates its original lines. Every journal must sum to zero within **each** currency.

| Event | Debit | Credit |
| --- | --- | --- |
| Asset opening | Asset | Opening equity |
| Liability opening | Opening equity | Loan, card or payable |
| Income or interest received | Cash or bank | Income |
| Expense, interest paid or service charge | Expense | Cash, bank or credit card |
| Transfer, ATM withdrawal, deposit or savings movement | Destination | Source |
| Transfer fee | Fee expense | Source |
| Pending transfer | Restricted transit account | Source |
| Complete pending transfer | Destination | Transit account |
| Lend money or pay an advance | Receivable | Funding account |
| Receive repayment or reimbursement | Funding account | Receivable |
| Borrow money | Funding account | Loan or payable |
| Pay principal or settle a card | Loan, payable or card | Funding account |
| Refund | Receiving account or card | Original expense categories |
| Owner contribution | Asset | Equity |
| Owner withdrawal | Equity | Asset |
| Upward adjustment or revaluation | Asset | Adjustment or valuation offset |

Downward adjustments reverse the last direction. Adjustments and valuations require a reason. They affect net worth without altering operating results. A true omitted expense should be recorded as an expense.

Only income and expense offset lines enter the corresponding totals. Opening equity, transfers, principal, transit, adjustments, goals, and planned amounts cannot add to them. Combined statements aggregate the underlying account IDs once. An inter-profile transfer changes each side's assets without creating business revenue or expenditure.

### Linked operations

- A split purchase needs positive funding allocations and category allocations. Each list must sum to the invoice total. The engine applies the categories in order, filling one funding account at a time. Each category line follows the exact account that funded it.
- Refunds must identify an unreversed expense, split payment, service charge, interest expense or card purchase. They reduce original categories in order, within the receiving profile and currency. Separate refunds are required for separate paying profiles. The engine also reserves amounts needed for refunds already posted at later dates. Reverse linked refunds before reversing the original purchase.
- Pending transfers keep money within net worth in a restricted in-transit account for the source profile and currency. Complete them once or reverse the original. Reversing a completed transfer compensates both legs together, including the original fee. Choosing a reversal means the bank returned the fee too. Record any nonrefundable fee separately.
- Exchanges require a positive rate in destination units per source unit. The quoted proceeds round to the nearest minor unit with ties to even. Exchange clearing offsets are independent for the two currencies. The exchange table records the exact decimal rate, fractional rounding remainder in destination minor units and actual proceeds less rounded quoted proceeds. That last difference is recognized as a destination-currency gain or loss. Fees reduce the source currency. This comparison does not calculate cost basis, historical holding gains, tax treatment or automatic reporting-currency conversions.
- Journal corrections reverse the original at its effective time and post the replacement atomically. Both journals remain visible. Linked plans and completed transfers require their own reversal and re-entry. If a reversal would draw money from a sealed, closed or archived account, resolve the account state first. Closed containers retain read-only histories.

### Physical cash

Deposits to containers use ordinary asset-to-asset transfers. A direct deposit from a bank represents cash already physically withdrawn and placed in the container. Avoid recording a second ATM withdrawal for that movement.

A count can be saved with a discrepancy and no adjustment in an open account. The last count and its date survive later postings. Sealed boxes must be opened before they can be verified or debited. In the opening workflow, the current recorded amount must still match the preview. A difference must be resolved by a missing transaction or an explicitly approved, reasoned adjustment. All distributions use positive amounts, separate destinations and a single currency. Closing requires an empty remainder. The opening, count, adjustment, allocations and closing state share one database transaction.

Restricted and sealed are independent. A restriction excludes the balance from available cash. It is possible to move restricted money deliberately after opening the container. An archived balance remains owned. A savings target adds no asset.

## Shared balances and contacts

Profiles → Allocate balance records an effective-dated split of a liquid asset. Enter secondary profile percentages to two decimal places, totaling less than 100. Each secondary amount rounds down to a whole minor unit. The owner keeps any remainder. Save zero for all secondary profiles to remove the allocation going forward. The shared balance report reads the latest allocation at the selected end date and lists each share separately.

Allocations give a management view. The original profile retains transaction authority and accounting ownership. Income, expenses, asset statements and combined net worth continue to use the original account exactly once. Contacts belong to one profile. Changing a directory name does not rewrite payees on old receipts.

## Schema and recovery

[001Ledger.sql](../MoneyFlow.Infrastructure/Migrations/001Ledger.sql) is embedded in the infrastructure assembly. A new SQLite file receives application ID `0x4d464c57` and schema version 1 in the migration transaction. [002Profiles.sql](../MoneyFlow.Infrastructure/Migrations/002Profiles.sql) advances the main ledger to version 2. [003JournalTools.sql](../MoneyFlow.Infrastructure/Migrations/003JournalTools.sql) installs a separately versioned module for receipt files, categories and recovery. The planning service installs its separately versioned [plan schema](../MoneyFlow.Infrastructure/Plans.cs) in that same transaction. The application refuses unrelated databases, unfinished journals and newer schema versions. It does not automatically downgrade a file.

| Tables | Content |
| --- | --- |
| Profiles, Accounts | Ownership, type, currency, opening date, restrictions, lifecycle and optional descriptive data |
| AllocationChanges, AccountShares, Contacts | Migration [002Profiles.sql](../MoneyFlow.Infrastructure/Migrations/002Profiles.sql) upgrades version 1 to version 2 inside the same initialization transaction. It stores historical share changes and a per-profile contact directory. |
| SavingsContainers | Extra physical state, opening and closing dates, purpose, location, target and deadline, keyed to Accounts |
| LedgerTransactions | Immutable posted headers, references, idempotency key, plan link and serialized transaction details |
| LedgerEntries | Ordered debit and credit lines. Account lines reference the exact account, profile and currency. System offsets use a named bucket |
| Corrections, ExchangeRates | Replacement link and exact foreign exchange details |
| CashCounts, CashCountItems, CountTransfers | Historical expectations and observations, note or coin quantities, approved adjustment and distribution links |
| Plans, PlanAccounts, BillPayments | Schedules and links to the actual accounts and payment journals |
| AuditLogs, UserSettings | Activity metadata without transaction descriptions, and user preferences |

Writers take an immediate SQLite transaction before inspecting state. The code commits only after all operations succeed. SQLite foreign keys and strict ledger tables enforce identities and integer storage. Database triggers reject missing or unbalanced lines at posting and block changes to posted rows. Indexes cover account timelines, date ranges, categories, reversals, submission keys and count history. Retrying an identical request with the same key returns its existing ID. A different payload with the same key is rejected.

Backdated activity checks the balance timeline from the earliest affected time onward, including previously recorded later movements. An asset cannot become negative at any instant. A loan or payable cannot be repaid beyond its principal. A card can carry a positive credit after a refund. Movements at exactly the same tick within a batch are simultaneous for the balance check. Changing a balance by editing account metadata is impossible.

SQLite uses its rollback journal with full synchronization. Keep the working file on reliable local storage. Never edit the file directly, copy it mid-write or delete recovery sidecars. The ledger integrity check runs SQLite integrity and foreign-key checks, verifies complete journals, effective dates, per-currency totals and denomination totals. It cannot detect every intentional alteration by a person with write access to the file. The working database and embedded receipts are encrypted under a key protected by the current Windows user profile. See [Backup and recovery](Backup.md) for encrypted archives.

### Journal verification

Version 1.4.1 checks that each request agrees with its indexed fields and the ordered account and ledger entries. It replays permanent account identities while ignoring later closures and seals. It also checks the linked legs of pending transfers and reversals, the per-category refund ceiling at each effective time and the stored exchange quote, rounding and gain or loss.

These application checks run alongside SQLite's [database integrity and foreign key checks](https://www.sqlite.org/pragma.html#pragma_integrity_check) in app verification and backup validation. A failed comparison stops verification. Preserve the original and compare historical statements and a separately verified backup before taking action. A balanced, internally consistent journal can still have the wrong amount if it was entered incorrectly.

## Reproducing the tests

From the solution directory, run the following PowerShell command with the .NET 10 SDK.

```powershell
dotnet test MoneyFlow.Tests -c Release --filter "FullyQualifiedName~LedgerTests" --logger "console;verbosity=detailed"
```

The tests use disposable local database files. An isolated Windows x64 Release run on .NET 10.0.10 reopened an encrypted database with a partially flushed transaction and successfully recovered all 64 committed values. The high-volume test used 10,000 unique-key income and expense journals, 20,000 entries and a single account. One observed run produced these timings.

| Operation | Elapsed |
| --- | ---: |
| Insert and validate the batch in one transaction | 2,374.7 ms |
| Reopen database and materialize full history | 192.1 ms |
| Read a 100-journal date interval | 3.6 ms |
| Read account balances | 3.5 ms |
| Run the integrity check | 147.8 ms |

The resulting SQLite file occupied 8,339,456 bytes. These measurements describe one local test, excluding desktop rendering and file parsing. They are not performance guarantees. Full history reads allocate a journal and associated lines for every result. Prefer date-bounded queries for large registers.
