# Planning in MoneyFlow

Use the profile and currency selectors at the top of the window before creating a plan. Each plan belongs to one profile and one currency. The combined view includes each matching plan once. The amounts entered in these screens use two decimal places.

**A scheduled date never moves money.** Confirm each payment, loan, savings transfer or valuation when it happens. The calendar distinguishes scheduled amounts from recorded activity.

## Bills and subscriptions

1. Open **Bills & subscriptions → New bill**. Choose the first due date, amount and frequency. You can set a last date and enable a reminder.
2. Use **Record payment** for the oldest unpaid installment. Use **Schedule & history** to choose a different installment or inspect linked journal numbers. To pay an installment before its due date, enter the actual payment date.
3. If a bank import or manual expense already recorded the payment, select **Link a recorded expense**. Choose the existing journal instead of paying twice. A journal can be linked once. Only unreversed, whole expense or credit card purchase entries in the matching profile and currency are eligible.
4. Otherwise, select a payment account and enter the full or partial amount. Confirm the preview. The new expense and its link commit together. A subsequent payment cannot exceed the balance due.
5. A reversed payment reopens the unpaid amount. To correct a payment, reverse it in **Transactions** and record the replacement. Use **Cancel schedule** to stop further reminders and installments while preserving linked payments.

The displayed subscription cost estimates are normalized from active contracts using 365 daily, 52 weekly, 12 monthly or 4 quarterly payments per year. They are comparison figures. The actual expense report uses posted transactions. Monthly schedules keep the original day when possible. A January 31 schedule uses the last day of February and returns to March 31.

Cancelling a schedule stops collection reminders for that entire schedule, including unpaid installments. Check past dues before cancelling. An issued refund reduces reported spending. It does not by itself mean the supplier expects another payment.

## Loans, debts and advances

1. Choose **Loans & debts → Record loan**. Use a unique account name for each loan. Record the contact, agreed interest terms and any notes. Select the initial cash account for money lent, borrowed or handled on another person's behalf.
2. For a debt or receivable that already existed when you started MoneyFlow, choose an existing balance option and enter the outstanding principal. This creates an opening entry without a cash movement. Avoid recording the same debt through both this screen and account setup.
3. Set the first due date and the **principal** portion due each period. The final installment is limited to the balance. Early repayments count toward the earliest outstanding principal.
4. Select **Make payment** or **Receive payment**. Enter principal and the actual interest paid or received separately. Both entries commit together. Only the interest affects profit. Enter zero for the portion that does not apply.

Interest is recorded manually. MoneyFlow does not calculate contractual interest, penalties, compounding or tax. The next installment and paid-to-date amounts are derived from the current debt balance. Keep a separate account for each loan and avoid reusing one account for new debt. An account created directly through **Accounts & wallets** has no automatic installment schedule. A payment that included interest generates two linked journals. If the whole payment was wrong, review and reverse both entries.

## Budgets and savings goals

- **Budgets** supports monthly and annual limits. The first period begins on the first day of the chosen month. Enter an exact expense category or leave the field blank for the whole profile. Refunds and reversals count on their recorded dates. Carry-forward adds only positive unused amounts to the next period. Overspending remains visible in its own period.
- **Savings goals** uses the full balances of one or more linked accounts. A transfer between two accounts linked to the same goal does not increase combined progress. A goal creates no extra asset. Linking one account to multiple goals means each goal shows the same funds, so their progress figures should not be added together.
- **Contribute** opens a transfer for the selected destination. Confirm the source, amount and date. Goal forecasts extrapolate the average net contribution since tracking began. A non-positive average provides no estimated date.
- **Assets & liabilities → Update value** records the change in a non-cash asset's value. Enter its new full value and the reason, then confirm the difference. Mark prices as verified only when you have checked an appraisal or statement. Value history retains the changes and their evidence labels.

## Physical savings challenges

Open **Piggy banks → Plan** on an active container. Choose daily, weekly, monthly or a custom interval in days. Leave the increase at zero for a fixed contribution. To increase it by a fixed amount each period, enter that amount in the increase field.

For **52 weeks**, the first amount is also the weekly increase. An initial Rs. 100 gives Rs. 100, Rs. 200, Rs. 300 and so on through Rs. 5,200 in week 52. The full planned sum is Rs. 137,800.

Use actual deposits to meet each period's amount. A period still in progress is open. A completed period below target counts as missed. Opening amounts, balance adjustments and reversed deposits are excluded. Withdrawals affect the remaining account target. The challenge average uses gross deposits, so repeated withdrawals can make the projected completion date optimistic. The detailed plan shows expected and recorded deposits, misses and streaks. Stop the plan to start a different one. This leaves the container and its ledger history in place.

## Calendar, reports and reminders

Scheduled register entries repeat in the calendar from their saved anchor. A monthly entry on the 31st uses the last day of shorter months and returns to the 31st in longer months. Each occurrence requires review before it reaches the ledger.

Choose a day to filter the agenda or select **All days** to return to the month. A filled dot means recorded activity. An open circle means a planned item. The calendar shows actual payments, reconciliations, open bill installments, loan installments, savings challenge dates and goal deadlines.

In **Reports**, bills use due dates in the chosen period. Loans, budgets and goals show the balances or budget period at the report end. Budgets apply to the profile and category. An account filter on bills selects installments with a linked payment from that account. The amounts shown are for the whole installment. A goal filtered by a linked account still includes all of its linked balances.

When enabled, Windows reminders run while MoneyFlow is open. MoneyFlow checks shortly after launch and then every 30 minutes. It sends at most one summary per local calendar day. The summary can list categories such as bills due in three days, overdue payments, renewals, loan installments, savings due today, budget limits, account reviews and backup reminders. It contains no names or amounts. Privacy mode uses a generic message. Delivery depends on Windows notification settings. The application installs no background service.

The schedule editor uses local dates. A plan or reminder alone cannot create a transaction. To change a recurring amount, stop the current plan and create its replacement with the next intended start date.
