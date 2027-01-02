# Using MoneyFlow

Press **F11** to switch to full screen. Press **F11** again or **Esc** to restore the previous size.

## Choose where to keep your records

On a new PC you can choose local storage or [encrypted Google Drive storage](GoogleDrive.md). An upgrade keeps existing local records on your PC. To copy them to Drive, choose **Settings → Cloud & account → Review migration** while the Drive workspace is empty. A separate blank Drive workspace prevents later migration into that account. If a save is unconfirmed, keep the app open and use **Sync now** before disconnecting.

## Start with real balances

Choose **Personal** or **Business** and enter a profile name. Use **Accounts & wallets** for cash, banks, cards, investments, property or debts. Use **Piggy banks** for physical saving containers. Enter money already held on the opening date as the opening amount. Enter an existing debt as a positive magnitude in the creation form. MoneyFlow displays the resulting credit balance as a negative number.

Select an opening date early enough to cover transactions you will import. A transaction dated before its account opened is rejected. Account currency, type, profile and opening date are fixed. Edit the name, icon, color, bank details, notes or restrictions later. Archive hides an account from new entries while retaining its history and ownership. Restoring an archive makes it usable again.

## Delete one profile or start over

Use **Backup & restore → Back up now** and verify the archive before making irreversible changes if you may want the records again. Deleting a profile or resetting the workspace does not create another backup.

1. In **Profiles**, select **Edit profile** to change the name or switch between personal and business. This keeps the same accounts and history.
2. **Delete profile** reviews one profile across all dates, currencies and archived accounts. Enter `DELETE` and confirm. That profile's accounts, entries, contacts, plans, saved items, attached receipts and categories are removed. An audit trail of actions and IDs remains. After the last profile you can set up a new one. Activity shared with other profiles, including historical allocations and transfers, blocks individual deletion. Edit or delete any cross-profile drafts before trying again.
3. **Settings → Manage data → Clear all data** removes **every** profile, the entire ledger, saved drafts, receipts, customizations and audit records. Enter `CLEAR ALL` and confirm. MoneyFlow returns to first-time setup. If app lock is enabled, both deletion actions require another unlock.

These actions affect the active database. They keep the app lock, Windows protection, backup configuration, existing archives, original external files and exports. They cannot be undone through Deleted transactions. Restoring a backup replaces the whole workspace.

## Money in motion

- Use **Quick add** or **Ctrl+N** for direct access. **Ctrl+T** opens a transfer, **Ctrl+F** opens the transaction register, **Ctrl+H** hides or shows the workspace and **Ctrl+L** locks when configured. Privacy mode covers displayed records and disables transaction shortcuts. Anyone at the keyboard can show the workspace again. Use the [app lock](WindowsHello.md) or lock Windows before leaving your computer.
- Use **Money transfers** to move money you own. Select both accounts, the amount, time and any fee. Check both resulting balances. A fee has its own expense entry. A direct bank-to-container deposit represents physical cash already moved. Avoid recording an additional withdrawal for the same movement.
- For a pending transfer, money leaves the source for an in-transit account. Open the original transaction and choose **Complete** on receipt. Reverse the original to unwind the entire movement. Switching currency shows totals in that currency only.
- For foreign exchange, enter destination units per source unit. Add the actual proceeds if they differ from the rounded quote. A quote difference becomes an exchange gain or loss. MoneyFlow does not estimate currency rates.
- Record a **Card purchase** against its credit card. Use **Card settlement** to pay it from cash or bank. Use **Owner capital** or **Owner withdrawal** for owner movements. Record loans and bill payments through their respective pages to maintain links to the plan.
- For **Split**, enter both category amounts and funding amounts. Each list must add up to the same bill total. Include the selected primary account in the funding list. Blank unused rows are ignored.
- Select a profile at the top, then open **Settings → Manage subcategories**. Enter a category and optional subcategory per row. Use them in the transaction form or type your own. A parent such as `Food` includes `Food / Groceries` in category filters and budgets. Changing the suggestions leaves historical entries intact.
- Under **Notes, tags & receipt**, choose **Browse** for a local image, PDF, CSV or Excel workbook up to 16 MiB. Posted files are included in encrypted backups. Open the journal to attach more files. **Save a copy** creates an unencrypted copy using a new file name. Older external links remain text until you explicitly select a file.

## Review and correct

- Choose **Edit** on an independent transaction or transfer. On a posted entry this creates a balancing correction. On a draft, template or scheduled item it updates the saved instructions. Deleting a saved item leaves previously posted occurrences intact.
- Open the journal to replace or delete an attached receipt. Each reference is separate. A correction or restored entry can retain its own copy, and an old description can still include the file name.
- On **Accounts & wallets**, **Piggy banks** and the assets page, an unused account can be deleted, including its opening balance. Remove dependent schedules and drafts first. Archive accounts with activity to retain the ledger and balances. Closed containers retain their history.
- Under **Reconciliation → Count history**, edit or delete a standalone observation. Re-enter denominations after changing the total. Adjustments, distributions and container openings remain protected. Record a new count for those cases.
- In **Profiles**, edit or remove a contact. When debts are linked, choose another contact in the same profile to take over those links. Existing journal text stays as posted.

Use the trash button in **Transactions** or **Transfers** to delete an eligible mistaken entry. Check the account, amount and date, then confirm the reason. The original and its offset leave the working list. Use **Show deleted entries and their offsets** to inspect the history. **Transactions → Deleted transactions** lists recoverable items across dates for the active account, profile and currency filters. **Restore** revalidates the original date and later balances, then reposts the entry once with its receipts. For a linked bill payment, use **Reverse** and record the correct payment on the bill. Reconciliations and opening balances have separate rules.

Use the profile and currency selectors at the top. The dashboard uses closing balances at the end of the selected period and period activity for income and expenses. The period choices run through today. Choose **Custom range** for historical dates. Selecting a chart segment opens its underlying transaction filter. The net flow card shows income less expenses. The cash flow report instead measures changes in liquid accounts and includes openings.

Search the register by number, payee, text, account, reference, category or tag. Select a row to see its journal. Use **Edit** for eligible entries, **Refund** for returned purchases, and **Reverse** to cancel a posting. Corrections retain the old journal and create its reversal plus the replacement. To recover an erroneous reversal, review the original and enter a new copy with the intended date. Linked plan entries may require a new payment through the plan. Reversing a fee-bearing transaction assumes the fee was refunded as well.

**Draft**, **Template** and recurring choices save unposted items above the register. Review each occurrence and confirm it explicitly. A completed occurrence advances the schedule. A draft is removed after posting and templates stay available. These items do not change the ledger automatically.

## Physical savings and reconciliation

1. Create a container, choose a physical type, set an opening amount and optionally set a target, date or contribution plan. Sealing prevents withdrawals. Restricting excludes funds from immediately spendable money.
2. Select **Add money** or **Withdraw**. Choose the other account, enter the actual amount or use a preset. The LKR counter lets you count notes and coins separately. The standalone counter never posts.
3. Open **Reconciliation** to compare a wallet or statement with the ledger. Enter a signed negative actual amount for debt. A count without approval records an observation only. For missing transactions, cancel the adjustment and enter the missing item. For a confirmed discrepancy, enter a reason and explicitly approve the adjustment.
4. To open a sealed box, select **Open & count**. Review its history, count the cash, resolve any difference and allocate it among destinations. Blank allocations leave the remainder inside. Closing requires an empty remainder. Confirm the entire preview together. A closed container is read-only and can be found with **Show archived**.
5. Set denominations and quick amounts in Settings. Separate values with spaces. For example, `100 50 !20` enables 100 and 50 and keeps 20 disabled.

## Business and reporting

Create extra profiles under **Profiles**. Transfers between profiles change the balances held by each profile without increasing combined earnings. **Allocate balance** records an effective-dated management split. The owner retains accounting responsibility. See [Ledger](Ledger.md) for rounding rules.

Use [planning](Planning.md) for debt, bills, budgets, valuations, goals and calendar reminders. See [Imports and reports](Imports.md) for CSV, spreadsheets, receipts, assistant examples, printing and exports. Review the [backup guide](Backup.md) before moving devices. The app lock and backup passwords serve different purposes.

## සිංහලෙන් ආරම්භ කිරීම

මුල් තිරයේ භාෂාව ලෙස සිංහල තෝරන්න. පැතිකඩක් සාදා පසුම්බියේ හෝ බැංකු ගිණුමේ දැනට ඇති මුදල ආරම්භක ශේෂය ලෙස ඇතුළත් කරන්න. ගිණුම් අතර මුදල් යැවීමට **මුදල් මාරු** භාවිත කරන්න. කැටයකට මුදල් දැමීම වියදමක් ලෙස සටහන් නොකරන්න.

කැටය විවෘත කරන විට නෝට්ටු සහ කාසි ගණන් කර සටහන් කළ ශේෂය සමග සැසඳිය හැක. වෙනසක් තිබේ නම් අමතක වූ ගනුදෙනුව සටහන් කරන්න හෝ හේතුවක් සමග ගැලපීම අනුමත කරන්න. තහවුරු කිරීමට පෙර මුදල් යන ගිණුම් සහ අගයන් පරීක්ෂා කරන්න. උපස්ථ මුරපදය වෙනම ආරක්ෂිත තැනක තබා ගන්න. සමහර විස්තර සහ දෝෂ පණිවුඩ තවමත් ඉංග්‍රීසියෙන් පෙන්වයි.
