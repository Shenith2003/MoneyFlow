# Importing, reviewing and exporting

## Bank statements

MoneyFlow reads local statement files. It does not request bank credentials or contact a bank. Export the appropriate account from your bank, including transaction dates, descriptions, debit and credit information, and a reference column when available.

1. Choose the correct profile. Open **Transactions → Import**. Select a UTF-8 CSV or an Excel `.xlsx` workbook. Choose the account and verify its currency. For files with a title or bank details at the top, enter the number of rows before the header. Choose a CSV delimiter manually if automatic detection misses it.
2. Match the date and description columns. Select the date pattern used by your bank. For example, `d/M/yyyy` reads 6/7/2026 as 6 July. Excel dates in the common 1900 system are supported. Where available, map a unique bank reference.
3. Map a single signed amount column, or two separate debit and credit columns. A positive signed amount means money received. Check **Reverse signs** if the file uses the opposite convention. For two separate columns, each row should have a positive number on only one side. A valid amount could be `1,234.56` or `-500.00`. Remove currency prefixes before importing.
4. Confirm **Save mapping** to reuse column selections for the same ordered header set. MoneyFlow shows a preview. Review dates, amounts, classifications and categories against the source. Double-click a category or account cell to change it.
5. For owned-account transfers, choose the **other account**. The sign determines the direction. A transfer between owned accounts never belongs in ordinary income or expenses. Exclude rows requiring foreign exchange, split allocations, loan principal, refunds, fees bundled into a transfer or other special treatment and enter them separately through their respective workflows.
6. Review held rows. The app excludes exact statement duplicates and existing matches. Same-day amounts with different text and possible transfers are held for review. You can include an uncertain valid row after checking it. Fix invalid rows in a copy of the statement. Two identical real-world payments need distinct bank references or manual entry.
7. Choose **Confirm batch**. Check the record counts and net amount before confirming. The ledger commits the selected rows together. If a rule rejects a row, none of the batch is committed. For a date without a time, the imported time is midnight. Ensure the account was already open at the earliest imported timestamp.

The matching rules use account, timestamp, signed amount, bank reference and description. A stored statement identifier prevents replay even after reversal. Changing reference or text may require manual matching. When importing both sides of a transfer, check for the existing ledger entry on the second account. Automatic transfer detection recognizes account names and common terms such as ATM, CEFT and transfer. It cannot determine ownership from every bank description.

The reader supports the first worksheet of a plain workbook, with no formula evaluation. Convert formulas to values first. For `.xls`, password-protected workbooks, 1904-system dates, unusual regional number formats or other unsupported layouts, export values to UTF-8 CSV with an explicit date pattern. Files and individual XLSX parts are limited to 32 MiB, with 25,000 data rows, 128 columns and 8,192 characters per cell. The application does not assume a particular Sri Lankan bank format.

## Receipts

Open **AI assistant → Choose receipt**. Select a local JPEG or PNG up to 16 MiB and 24 megapixels. Review the image, account, merchant, total and date. **Review expense** opens the editable transaction form, where the image is ready to attach. Posting stores the reviewed image in the encrypted ledger. A draft or template requires you to clear the attachment and select it again when posting. Older external paths remain descriptive text. MoneyFlow never opens them automatically.

Select **Read with local OCR** if it is available. MoneyFlow tries the installed English Windows OCR engine at runtime. Recognition may be unavailable in an unpackaged Windows app. It also supports an existing [Tesseract installation](https://tesseract-ocr.github.io/tessdoc/Installation) in `%ProgramFiles%\Tesseract-OCR` with English data in `tessdata\eng.traineddata`. If the interface is set to Sinhala and `sin.traineddata` is also installed there, MoneyFlow requests English and Sinhala recognition. Without a suitable installation, enter values manually. Windows support is documented for [desktop apps with package identity](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr).

**Read with local OCR** starts only the fixed executable in that installation folder, with two worker threads requested and a 30-second timeout. The app supplies a resized grayscale PNG through standard input. It does not invoke a shell, download language packs or send the image to a service. The first recognized line suggests a merchant and a clearly marked, unambiguous total suggests an amount. Verify every field. OCR text is shown for review and is not copied into the transaction notes.

## Local assistant

The assistant uses deterministic English and Sinhala phrase and keyword rules. It can prepare editable payment or transfer drafts and answer limited questions about posted expenses, income, net income and upcoming bills. It has no language-model subscription, network calls or free-form reasoning capability. Try these requests.

- “Spent Rs. 850 on food from my wallet today.”
- “Transferred Rs. 5,000 from BOC to my wallet.”
- “කැටයට රුපියල් 100ක් දැම්මා.”
- “How much did I spend on food this month?”
- “What was the profit of ACS Films this month?”

Choose the correct currency and profile first. For transfers, name the source first. Verify suggested accounts before posting. Spending comparisons use the current month so far and the previous full month. Potential duplicate expenses use the same date, amount, category and funding account. Unusual spending flags compare individual expense lines with the previous month's median when at least five positive expense lines exist. These flags are review suggestions.

## Reports

In **Reports & analytics**, set the filters before choosing export. Excel retains displayed currency and text as strings. CSV uses UTF-8, quoted fields and protection for formula-like text. PDF saves a visual, 144 dpi copy with up to 5,000 rows or 200 pages, including Sinhala text. The text is not selectable. Use **Print** for a printer or an installed PDF driver. Files and print jobs can contain sensitive data. Choose a private destination, check the output and retain only the copies you need.
