# Planning in MoneyFlow

Use the profile and currency selectors at the top of the window before creating a plan. Each plan belongs to one profile and one currency. The combined view includes each matching plan once. The amounts entered in these screens use two decimal places.

**A scheduled date never moves money.** Confirm each payment, loan, savings transfer or valuation when it happens. The calendar distinguishes scheduled amounts from recorded activity.

## Update or remove plans

Edit a schedule from its page. You can stop and restore bills, budgets, goals and savings challenges. Remove an incorrect payment link in the bill history to keep the expense in the ledger. Deleting a bill, subscription or installment schedule permanently removes its invoice totals and links. To keep that history, stop the schedule instead.

Editing loan terms keeps the original account and principal. Deleting the schedule leaves the loan balance, payments and interest history in place. Record future principal and interest separately if the schedule was removed.

## Bills and subscriptions

1. Open **Bills & subscriptions → New bill**. Choose the first due date, amount and frequency. You can set a last date and enable a reminder.
2. Use **Edit** to update the name, category, usual amount or schedule. **Record payment** opens the oldest unpaid installment. Enter the actual **Bill total for this date** and the **Amount paid now** separately. A Rs. 5,650 invoice with a Rs. 4,000 payment leaves Rs. 1,650. The next month can have a different price. Use **Schedule & history** to choose a different installment or inspect linked journal numbers. To pay an installment before its due date, enter the actual payment date.
3. If a bank import or manual expense already recorded the payment, select **Link a recorded expense**. Choose the existing journal instead of paying twice. A journal can be linked once. Only unreversed, whole expense or credit card purchase entries in the matching profile and currency are eligible.
4. Otherwise, select a payment account and enter the amount that left it. Confirm the preview. The expense, discount and bill link are saved together. A negative balance is credit toward later charges on this schedule.
5. A reversed payment reopens the unpaid amount. To correct a payment, reverse it in **Transactions** and record the replacement. Use **Cancel schedule** to stop further reminders and installments while preserving linked payments.

**Schedule & history → Change this bill total** corrects the total on an existing invoice, even one already marked paid. A larger total reopens the difference. Payments already recorded remain in the ledger. A recorded period keeps its price when you edit the usual amount.

### Discounts and advance payments

| Charge | Previous credit | Discount | Paid now | Closing balance |
|---:|---:|---:|---:|---|
| Rs. 5,401 | Rs. 0 | Rs. 1,376 | Rs. 4,025 | Rs. 0 paid in full |
| Rs. 5,401 | Rs. 0 | Rs. 0 | Rs. 4,025 | Rs. 1,376 still due |
| Rs. 5,401 | Rs. 0 | Rs. 0 | Rs. 6,000 | −Rs. 599 credit |
| Rs. 5,401 | Rs. 599 | Rs. 0 | Rs. 4,802 | Rs. 0 paid in full |

For a discounted payment, enter the original total and the actual cash or card charge. Select **Use difference as discount** to settle the gap, or type a smaller discount to leave part of the bill open. Leave the discount at zero for a normal partial payment. Only the cash or card amount is posted. A discount belongs to its payment. **Schedule & history → Edit discount** changes it without posting again. Reversing or unlinking a payment removes its effect on the bill.

An advance stays on this schedule. The next charge uses the credit first. If several dates are covered, the next reminder skips them. Use **Schedule & history** to view any covered date, change the actual charge or record another payment. A remaining credit on a final or one-time bill stays visible there. It is never transferred to another bill or treated as wallet income.

Changing an installment price redistributes the rest of the purchase across dates without a recorded price. Even an earlier installment covered by credit can change. Check **Credit in** and the new balance before confirming. If that redistribution changes the incoming credit, enter the full installment amount with the previous-credit checkbox cleared.

If the next invoice already shows the reduced amount, select **My bill already deducts the previous credit** and enter the amount after that credit but before any new discount. Otherwise enter the original charge. When credit covers the whole invoice, record the original charge with **Change this bill total**. No new payment is required.

### Installment purchases

Select **Bills & subscriptions → Installments** and choose KOKO Pay, Mint Pay, PayZy or Other. Enter the full purchase price, first due date, interval and number of payments (2 to 120) from your own agreement. Choose a custom day interval for schedules such as every 14 days. The earliest installments receive any extra cents. For a Rs. 100.01 purchase in three installments, the amounts are Rs. 33.34, Rs. 33.34 and Rs. 33.33. These are local reminders and payment records. The app does not connect to the providers, initiate payments or automatically recognize a loan balance. Record each expense once.

The displayed subscription cost estimates are normalized from active contracts using 365 daily, 52 weekly, 12 monthly or 4 quarterly payments per year. They are comparison figures. The actual expense report uses posted transactions. Monthly schedules keep the original day when possible. A January 31 schedule uses the last day of February and returns to March 31.

Cancelling a schedule stops collection reminders for that entire schedule, including unpaid installments. Check past dues before cancelling. An issued refund reduces reported spending. It does not by itself mean the supplier expects another payment.

## Loans, debts and advances

1. Choose **Loans & debts → Record loan**. Select a person or type a name. Add an optional loan reference or purpose. Use **Another loan** for a separate agreement with the same person. The amounts you owe and the amounts due to you appear separately under the person, with an individual row for each agreement. Record the agreed interest terms and any notes. Select the initial cash account for money lent, borrowed or handled on another person's behalf.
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
