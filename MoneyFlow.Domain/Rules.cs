namespace MoneyFlow.Domain;

/// <summary>
/// Pure ledger rules. Assets and expenses have debit-positive balances.
/// Liabilities, equity and revenue normally have credit-negative balances.
/// </summary>
public static class Rules
{
    public static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static long Count(IEnumerable<CountItem> items)
    {
        var seen = new HashSet<(long, bool)>();
        long sum = 0;
        foreach (var item in items)
        {
            Require(item.Value > 0 && item.Quantity >= 0, "Enter positive denominations and nonnegative quantities.");
            Require(seen.Add((item.Value, item.Coin)), "Enter each coin or note denomination once.");
            sum = checked(sum + item.Value * item.Quantity);
        }
        return sum;
    }

    /// <summary>Rates are expressed in destination units per source unit. Both currencies use hundredths.</summary>
    public static (long Received, decimal Rounding, long GainLoss) Exchange(long amount, decimal rate, long? received = null)
    {
        Require(rate > 0 && amount > 0, "Enter a positive amount and exchange rate.");
        var exact = amount * rate;
        var quoted = checked((long)decimal.Round(exact, 0, MidpointRounding.ToEven));
        var actual = received ?? quoted;
        Require(quoted > 0 && actual > 0, "Exchange proceeds must be at least one minor unit.");
        return (actual, exact - quoted, checked(actual - quoted));
    }

    public static bool Balanced(IEnumerable<Entry> entries)
    {
        var groups = entries.GroupBy(e => e.Currency).ToList();
        return groups.Count > 0 && groups.All(g => g.All(e => e.Amount != 0) && g.Sum(e => (decimal)e.Amount) == 0);
    }

    public static bool IsDebt(Account a) => a.Kind is AccountKind.Loan or AccountKind.Payable or AccountKind.OtherLiability;
    public static bool IsBank(Account a) => a.Kind is AccountKind.Current or AccountKind.Savings or AccountKind.ForeignCurrency;
    public static bool IsCash(Account a) => a.Physical || a.Kind is AccountKind.Wallet or AccountKind.HomeCash or AccountKind.BusinessCash;

    public static void CheckAccess(Account a, DateTime date)
    {
        Require(!a.Archived && !a.Closed, "Select an active account.");
        Require(date >= a.Created, "The transaction date is before the account was opened.");
    }

    public static void CheckLines(IReadOnlyList<Entry> entries, Func<long, Account> account, DateTime date)
    {
        Require(Balanced(entries), "The transaction must balance in each currency.");
        foreach (var line in entries)
        {
            if (line.AccountId is not long id) continue;
            var a = account(id);
            CheckAccess(a, date);
            Require(a.Currency == line.Currency && a.ProfileId == line.ProfileId, "The account details have changed.");
            Require(!a.Sealed || line.Amount > 0, "Open this sealed container before withdrawing money.");
        }
    }

    /// <summary>
    /// Construct ordinary postings. The persistence layer resolves protected operations
    /// (opening, escrow, refunds, reversals) against the same transactional snapshot.
    /// </summary>
    public static IReadOnlyList<Entry> Expand(Posting p, Func<long, Account> lookup,
        Account? transit = null, IReadOnlyList<Entry>? refund = null, bool opening = false)
    {
        Require(p.Date != default, "Enter a date.");
        Require(p.Status is "Cleared" or "Reconciled" || p.Kind == Kind.Pending && p.Status == "Pending",
            "Save a draft separately or choose a posted status.");
        Require(p.Amount is not (0 or long.MinValue) &&
            (p.Amount > 0 || p.Kind is Kind.Opening or Kind.Adjustment or Kind.Valuation),
            "Enter a positive amount, or a nonzero signed adjustment.");
        Require(p.Fee >= 0, "Fees cannot be negative.");
        Require(p.Denominations is not { Count: > 0 } || Count(p.Denominations) == p.Amount,
            "The denomination total must match the transaction amount before fees.");
        Require(p.Kind is Kind.Exchange || p.Rate == 0 && p.Received is null, "Use exchange for currency conversions.");
        Require(p.Kind is Kind.Refund || p.OriginalId is null, "Only a refund can reference a prior transaction here.");
        Require(p.Kind is Kind.Split || p.Payments is not { Count: > 0 } && p.Categories is not { Count: > 0 },
            "Use a split payment to allocate multiple amounts.");
        Require(p.Kind is not (Kind.Adjustment or Kind.Valuation) || !string.IsNullOrWhiteSpace(p.Notes) ||
            !string.IsNullOrWhiteSpace(p.Description), "Give a reason for the adjustment.");

        var a = lookup(p.AccountId);
        Require(a.Kind != AccountKind.InTransit, "In-transit accounts are managed by pending transfers.");
        var entries = new List<Entry>();
        string Label(string fallback) => string.IsNullOrWhiteSpace(p.Category) ? fallback : p.Category.Trim();
        void AccountLine(Account account, long amount) =>
            entries.Add(new(account.Id, amount, account.Currency, "Account", Label(""), account.ProfileId));
        void LedgerLine(Account account, long amount, string bucket, string category) =>
            entries.Add(new(null, amount, account.Currency, bucket, category, account.ProfileId));
        void SameCurrency(Account other) =>
            Require(a.Currency == other.Currency, "Use exchange to transfer between different currencies.");
        static bool Fund(Account account) =>
            !account.Liability && account.Kind is not (AccountKind.Receivable or AccountKind.InTransit);
        static bool Payment(Account account) => Fund(account) || account.Kind == AccountKind.CreditCard;

        var paired = p.Kind is Kind.Transfer or Kind.BankDeposit or Kind.AtmWithdrawal or Kind.SavingsDeposit or
            Kind.SavingsWithdrawal or Kind.LoanGiven or Kind.LoanReceived or Kind.PrincipalReceived or Kind.PrincipalPaid
            or Kind.Reimbursement or Kind.Advance or Kind.CardSettlement or Kind.Pending or Kind.Exchange;
        Require(paired == p.OtherId.HasValue, paired ? "Select a second account." : "This entry takes one account.");
        Require(paired || p.Fee == 0, "This transaction cannot include a transfer fee.");

        if (paired)
        {
            var b = lookup(p.OtherId!.Value);
            Require(a.Id != b.Id, "Choose two different accounts.");
            CheckAccess(b, p.Date);
            Require(Fund(a), "Select a cash or asset account as the primary account.");
            if (p.Kind != Kind.Exchange) SameCurrency(b);
            switch (p.Kind)
            {
                case Kind.LoanGiven:
                case Kind.Advance:
                case Kind.Reimbursement:
                case Kind.PrincipalReceived:
                    Require(b.Kind == AccountKind.Receivable, "Select a receivable account.");
                    break;
                case Kind.LoanReceived:
                case Kind.PrincipalPaid:
                    Require(IsDebt(b), "Select a loan or payable account.");
                    break;
                case Kind.CardSettlement:
                    Require(b.Kind == AccountKind.CreditCard, "Select a credit card to settle.");
                    break;
                case Kind.BankDeposit:
                    Require(IsCash(a) && IsBank(b), "Choose a cash source and a bank destination.");
                    break;
                case Kind.AtmWithdrawal:
                    Require(IsBank(a) && IsCash(b), "Choose a bank source and a cash destination.");
                    break;
                case Kind.SavingsDeposit:
                    Require(b.Physical || b.Kind is AccountKind.Savings or AccountKind.FixedDeposit, "Choose a savings destination.");
                    break;
                case Kind.SavingsWithdrawal:
                    Require((a.Physical || a.Kind is AccountKind.Savings or AccountKind.FixedDeposit) && Fund(b),
                        "Choose a savings source and a cash or asset destination.");
                    break;
                default:
                    Require(Fund(b), "Use a loan or card transaction for a liability or receivable.");
                    break;
            }

            if (p.Kind == Kind.Exchange)
            {
                Require(a.Currency != b.Currency, "Choose two different currencies.");
                var (actual, _, gain) = Exchange(p.Amount, p.Rate, p.Received);
                AccountLine(a, -p.Amount);
                LedgerLine(a, p.Amount, "Exchange", "Exchange clearing");
                AccountLine(b, actual);
                LedgerLine(b, -(actual - gain), "Exchange", "Exchange clearing");
                if (gain != 0)
                    LedgerLine(b, -gain, gain > 0 ? "Income" : "Expense", gain > 0 ? "Exchange gain" : "Exchange loss");
            }
            else
            {
                var incoming = p.Kind is Kind.LoanReceived or Kind.PrincipalReceived or Kind.Reimbursement;
                var offset = p.Kind == Kind.Pending
                    ? transit ?? throw new InvalidOperationException("A pending transfer requires an in-transit account.")
                    : b;
                AccountLine(a, incoming ? p.Amount : -p.Amount);
                AccountLine(offset, incoming ? -p.Amount : p.Amount);
            }
            if (p.Fee > 0)
            {
                AccountLine(a, -p.Fee);
                LedgerLine(a, p.Fee, "Expense", p.Kind == Kind.AtmWithdrawal ? "ATM fee" : "Transfer fee");
            }
        }
        else switch (p.Kind)
        {
            case Kind.Opening when opening:
            case Kind.Adjustment:
            case Kind.Valuation:
            case Kind.OwnerCapital:
            case Kind.OwnerWithdrawal:
                if (p.Kind is Kind.OwnerCapital or Kind.OwnerWithdrawal)
                    Require(Fund(a), "Choose a cash or asset account.");
                var change = p.Kind == Kind.OwnerWithdrawal ? -p.Amount : p.Amount;
                AccountLine(a, change);
                LedgerLine(a, -change, p.Kind is Kind.Adjustment or Kind.Valuation ? p.Kind.ToString() : "Equity",
                    Label(p.Kind.ToString()));
                break;
            case Kind.Income:
            case Kind.InterestIncome:
                Require(Fund(a), "Record income to a cash or asset account.");
                AccountLine(a, p.Amount);
                LedgerLine(a, -p.Amount, "Income", Label(p.Kind == Kind.Income ? "Income" : "Interest"));
                break;
            case Kind.Expense:
            case Kind.InterestExpense:
            case Kind.ServiceCharge:
            case Kind.CardPurchase:
                Require(Payment(a), "Choose a payment account.");
                Require(p.Kind != Kind.CardPurchase || a.Kind == AccountKind.CreditCard, "Select a credit card.");
                AccountLine(a, -p.Amount);
                LedgerLine(a, p.Amount, "Expense", Label(p.Kind switch
                {
                    Kind.InterestExpense => "Interest", Kind.ServiceCharge => "Service charge", _ => "Uncategorized"
                }));
                break;
            case Kind.Refund:
                Require(Payment(a), "Choose the account receiving the refund.");
                Require(p.OriginalId != null && refund is { Count: > 0 }, "Select an original expense.");
                AccountLine(a, p.Amount);
                entries.AddRange(refund!);
                break;
            case Kind.Split:
                var payments = p.Payments ?? [];
                var parts = p.Categories ?? [];
                Require(payments.All(x => x.Amount > 0) && parts.All(x => x.Amount > 0 && !string.IsNullOrWhiteSpace(x.Category))
                    && payments.Sum(x => x.Amount) == p.Amount && parts.Sum(x => x.Amount) == p.Amount,
                    "Both category and payment amounts must add up to the total.");
                Require(payments.Any(x => x.AccountId == a.Id), "Include the selected account in the payments.");
                // Walk the two ordered allocations together to attribute categories to
                // the profile that funded each portion without duplicating the expense.
                var part = 0;
                long unallocated = parts[0].Amount;
                foreach (var payment in payments)
                {
                    var source = lookup(payment.AccountId);
                    SameCurrency(source);
                    Require(Payment(source), "Choose a valid payment account for each split.");
                    AccountLine(source, -payment.Amount);
                    var remaining = payment.Amount;
                    while (remaining > 0)
                    {
                        var used = Math.Min(unallocated, remaining);
                        LedgerLine(source, used, "Expense", parts[part].Category.Trim());
                        remaining -= used;
                        unallocated -= used;
                        if (unallocated == 0 && ++part < parts.Count) unallocated = parts[part].Amount;
                    }
                }
                break;
            default: throw new InvalidOperationException("Use the dedicated workflow for this transaction.");
        }
        CheckLines(entries, lookup, p.Date);
        return entries;
    }
}
