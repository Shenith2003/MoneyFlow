using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;

namespace MoneyFlow.Infrastructure;

public enum PlanType { Bill, Subscription, Budget, Goal, Challenge, Loan }

/// <summary>
/// All amounts in minor units. Plans describe intentions only. Loan principal
/// and goal balances always come from accounts, never from mutable counters.
/// </summary>
public sealed record Plan(PlanType Type, string Name, long ProfileId, string Currency, Schedule Schedule,
    IReadOnlyList<long> AccountIds, string Category = "", string Notes = "", bool Reminder = true,
    bool Carry = false, long Principal = 0, long Id = 0, DateTime? CancelledAt = null,
    string Provider = "", int Installments = 0, long Revision = 0)
{
    public bool Bill => Type is PlanType.Bill or PlanType.Subscription;
    public bool InstallmentPlan => Installments > 0;
    public bool Active => CancelledAt == null;
    public override string ToString() => Name;
}

public record Payment(long PlanId, DateTime Due, long JournalId, DateTime Date, long Amount, bool Reversed,
    long AccountId, long Discount = 0);
public record Reminder(Plan Plan, DateTime Date, long Remaining)
{
    public string Name => Plan.Name;
    public string Type => Plan.Type.ToString();
    public string Currency => Plan.Currency;
}

/// <summary>Invoices with payments keep their own prices. A finite purchase is
/// split exactly, with leftover minor units assigned to the earliest open dates.</summary>
public static class BillSchedule
{
    public static IReadOnlyList<Occurrence> Installments(Plan p, IReadOnlyDictionary<DateTime,long> prices)
    {
        if (!p.InstallmentPlan) throw new ArgumentException("Choose an installment plan.");
        var dates = p.Schedule.Until(DateTime.MaxValue).Take(p.Installments).ToArray();
        if (dates.Length != p.Installments || dates.Count(d => prices.ContainsKey(d.Due)) != prices.Count)
            throw new ArgumentException("Keep all previously recorded installment dates when editing the schedule.");
        var open = dates.Length - prices.Count;
        long balance = checked(p.Schedule.Amount - prices.Values.Sum());
        if (balance < open || (open == 0 && balance != 0))
            throw new ArgumentException("The installments must add up to the purchase price. Check the total and amounts already recorded.");
        int index = 0;
        return dates.Select(d => d with
        {
            Amount = prices.TryGetValue(d.Due, out var fixedAmount) ? fixedAmount :
                balance / open + (index++ < balance % open ? 1 : 0)
        }).ToArray();
    }

    internal static IEnumerable<Occurrence> Until(Plan p, DateTime through, IReadOnlyDictionary<DateTime,long> prices)
    {
        if (p.InstallmentPlan)
        {
            foreach (var item in Installments(p, prices).Where(d => d.Due <= through.Date))
                yield return item;
            yield break;
        }
        // Merge recorded dates into a changed schedule lazily, so outstanding
        // earlier bills remain payable and a recurring schedule can be infinite.
        var recorded = prices.Keys.Where(d => d <= through.Date).Order().ToArray();
        int i = 0;
        foreach (var date in p.Schedule.Until(through))
        {
            while (i < recorded.Length && recorded[i] < date.Due)
            {
                var due = recorded[i++];
                yield return new(-1, due, prices[due]);
            }
            if (i < recorded.Length && recorded[i] == date.Due) i++;
            yield return date with { Amount = prices.GetValueOrDefault(date.Due, date.Amount) };
        }
        while (i < recorded.Length)
        {
            var due = recorded[i++];
            yield return new(-1, due, prices[due]);
        }
    }
}

public sealed partial class Ledger
{
    partial void InitializePlans(SqliteConnection db, SqliteTransaction tx)
    {
        InitializeJournalTools(db,tx);
        // Runs in the ledger migration transaction, including on restores of
        // earlier databases. Keep the planning schema version independent.
        Run(db, tx, "CREATE TABLE IF NOT EXISTS PlanningSchema(Version INTEGER PRIMARY KEY) STRICT");
        var version = Scalar(db, tx, "SELECT MAX(Version) FROM PlanningSchema");
        if (version > 3) throw new InvalidDataException("These plans require a newer MoneyFlow version.");
        if (version == 3) return;
        if (version < 2) UpgradePlanningToV2(db,tx,version);
        Run(db,tx,"""
            ALTER TABLE BillPayments ADD COLUMN Discount INTEGER NOT NULL DEFAULT 0 CHECK(Discount>=0);
            INSERT INTO PlanningSchema(Version) VALUES(3);
            """);
    }

    static void UpgradePlanningToV2(SqliteConnection db, SqliteTransaction tx, long version)
    {
        if (version == 0) Run(db, tx, """
            CREATE TABLE Plans(
                Id INTEGER PRIMARY KEY, Type TEXT NOT NULL, Name TEXT NOT NULL,
                ProfileId INTEGER NOT NULL REFERENCES Profiles(Id), Currency TEXT NOT NULL,
                Start INTEGER NOT NULL, Amount INTEGER NOT NULL CHECK(Amount > 0),
                Cycle TEXT NOT NULL, LastDate INTEGER, Interval INTEGER NOT NULL CHECK(Interval > 0),
                Increase INTEGER NOT NULL CHECK(Increase >= 0), Category TEXT NOT NULL, Notes TEXT NOT NULL,
                Reminder INTEGER NOT NULL, Carry INTEGER NOT NULL, Principal INTEGER NOT NULL CHECK(Principal >= 0),
                CancelledAt INTEGER, CHECK(LastDate IS NULL OR LastDate >= Start)
            ) STRICT;
            CREATE INDEX PlansByProfile ON Plans(ProfileId, Type, Start);
            CREATE TABLE PlanAccounts(
                PlanId INTEGER NOT NULL REFERENCES Plans(Id), AccountId INTEGER NOT NULL REFERENCES Accounts(Id),
                PRIMARY KEY(PlanId, AccountId)
            ) STRICT;
            CREATE INDEX PlansByAccount ON PlanAccounts(AccountId);
            CREATE TABLE BillPayments(
                JournalId INTEGER PRIMARY KEY REFERENCES LedgerTransactions(Id),
                PlanId INTEGER NOT NULL REFERENCES Plans(Id), Due INTEGER NOT NULL
            ) STRICT;
            CREATE INDEX PaymentsByBill ON BillPayments(PlanId,Due);
            INSERT INTO PlanningSchema(Version) VALUES(1);
            """);
        // Freeze the original total for every already-linked due date before
        // allowing a change to the recurring estimate or schedule.
        Run(db, tx, """
            ALTER TABLE Plans ADD COLUMN Revision INTEGER NOT NULL DEFAULT 0 CHECK(Revision>=0);
            ALTER TABLE Plans ADD COLUMN Provider TEXT NOT NULL DEFAULT '';
            ALTER TABLE Plans ADD COLUMN Installments INTEGER NOT NULL DEFAULT 0 CHECK(Installments BETWEEN 0 AND 120);
            CREATE TABLE BillAmounts(
                PlanId INTEGER NOT NULL REFERENCES Plans(Id), Due INTEGER NOT NULL,
                Amount INTEGER NOT NULL CHECK(Amount>0), PRIMARY KEY(PlanId,Due)
            ) STRICT;
            INSERT INTO BillAmounts(PlanId,Due,Amount)
                SELECT DISTINCT b.PlanId,b.Due,p.Amount FROM BillPayments b JOIN Plans p ON p.Id=b.PlanId;
            """);
        InitializeDebtContacts(db, tx);
        Run(db, tx, "INSERT INTO PlanningSchema(Version) VALUES(2)");
    }

    internal List<Plan> ReadPlans(long? profileId) => Read(db => ReadPlans(db, null, profileId, null));

    static List<Plan> ReadPlans(SqliteConnection db, SqliteTransaction? tx, long? profileId, long? planId) =>
        Query(db, tx, """
        SELECT p.Id, p.Type, p.Name, p.ProfileId, p.Currency, p.Start, p.Amount, p.Cycle, p.LastDate, p.Interval,
            p.Increase, p.Category, p.Notes, p.Reminder, p.Carry, p.Principal, p.CancelledAt,
            (SELECT group_concat(AccountId) FROM PlanAccounts WHERE PlanId=p.Id),
            p.Provider,p.Installments,p.Revision
        FROM Plans p WHERE (@p0 IS NULL OR p.ProfileId=@p0) AND (@p1 IS NULL OR p.Id=@p1) ORDER BY p.Id DESC
        """, r => new Plan(Enum.Parse<PlanType>(r.GetString(1)), r.GetString(2), r.GetInt64(3), r.GetString(4),
            new(new(r.GetInt64(5)), r.GetInt64(6), Enum.Parse<Cycle>(r.GetString(7)),
                r.IsDBNull(8) ? null : new(r.GetInt64(8)), r.GetInt32(9), r.GetInt64(10)),
            r.IsDBNull(17) ? [] : r.GetString(17).Split(',').Select(long.Parse).ToArray(),
            r.GetString(11), r.GetString(12), r.GetBoolean(13), r.GetBoolean(14), r.GetInt64(15), r.GetInt64(0),
            r.IsDBNull(16) ? null : new(r.GetInt64(16)),r.GetString(18),r.GetInt32(19),r.GetInt64(20)), profileId, planId);

    private static Schedule ValidatePlan(Plan p)
    {
        if (string.IsNullOrWhiteSpace(p.Name) || !Enum.IsDefined(p.Type))
            throw new ArgumentException("Name this plan.");
        var s = p.Schedule.Validate();
        if (p.Currency.Length != 3 || p.Currency.Any(c => c is < 'A' or > 'Z'))
            throw new ArgumentException("Use a three-letter currency code.");
        if ((p.Type is PlanType.Goal or PlanType.Loan or PlanType.Challenge) != (p.AccountIds.Count > 0)
            || (p.Type is PlanType.Challenge or PlanType.Loan && p.AccountIds.Count != 1)
            || p.AccountIds.Distinct().Count() != p.AccountIds.Count)
            throw new ArgumentException("Choose the accounts to link. Only goals can use multiple accounts.");
        if (p.Type == PlanType.Budget && s.Cycle is not (Cycle.Monthly or Cycle.Yearly)
            || p.Type == PlanType.Subscription && s.Cycle == Cycle.Once
            || p.Type == PlanType.Loan && p.Principal <= 0
            || p.Type != PlanType.Challenge && (s.Cycle == Cycle.Weeks52 || s.Increase != 0))
            throw new ArgumentException("Choose a valid frequency and amount for this plan.");
        if (p.Provider.Length > 0 || p.Installments != 0)
        {
            if (p.Type != PlanType.Bill || p.Provider is not ("KOKO Pay" or "Mint Pay" or "PayZy" or "Other")
                || p.Installments is < 2 or > 120 || s.Amount < p.Installments || s.End != null || s.Cycle == Cycle.Once
                || s.Until(DateTime.MaxValue).Take(p.Installments).Count() != p.Installments)
                throw new ArgumentException("Choose an installment provider, a repeating interval and 2 to 120 payments of at least one minor unit.");
        }
        return s;
    }

    static void CheckBudget(SqliteConnection db, SqliteTransaction tx, Plan p, long except)
    {
        if (p.Type == PlanType.Budget && Scalar(db, tx, """
            SELECT COUNT(*) FROM Plans WHERE Type='Budget' AND ProfileId=@p0 AND Currency=@p1
                AND Category=@p2 COLLATE NOCASE AND Cycle=@p3 AND CancelledAt IS NULL AND Id<>@p4
            """, p.ProfileId, p.Currency, p.Category.Trim(), p.Schedule.Cycle, except) != 0)
            throw new ArgumentException("An active budget already covers this category and period.");
    }

    internal static long InsertPlan(SqliteConnection db, SqliteTransaction tx, Plan p)
    {
        var s = ValidatePlan(p);
        CheckBudget(db, tx, p, 0);
        // Journal references such as Loan/42 survive schedule deletion.
        long id = NextEntityId(db, tx, "Plan");
        Run(db, tx, """
            INSERT INTO Plans(Id,Type,Name,ProfileId,Currency,Start,Amount,Cycle,LastDate,Interval,Increase,
                Category,Notes,Reminder,Carry,Principal,Provider,Installments)
            VALUES(@p17,@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,@p16)
            """, p.Type, p.Name.Trim(), p.ProfileId, p.Currency, s.Start.Date, s.Amount, s.Cycle, s.End?.Date,
            s.Interval, s.Increase, p.Category.Trim(), p.Notes, p.Reminder, p.Carry, p.Principal,p.Provider,p.Installments,id);
        LinkPlanAccounts(db, tx, p, id);
        Audit(db, tx, "Create", "Plan", id);
        return id;
    }

    static void LinkPlanAccounts(SqliteConnection db, SqliteTransaction tx, Plan p, long id)
    {
        foreach (long account in p.AccountIds)
        {
            var rows = Query(db, tx, """
                SELECT Kind, Created FROM Accounts WHERE Id=@p0 AND ProfileId=@p1 AND Currency=@p2 AND Archived=0 AND Closed=0
                """, r => (Kind: Enum.Parse<AccountKind>(r.GetString(0)), Created: new DateTime(r.GetInt64(1))), account, p.ProfileId, p.Currency);
            if (rows.Count == 0)
                throw new ArgumentException("All accounts must be active, with the same currency and profile.");
            var a = new Account("", rows[0].Kind, p.ProfileId);
            if (p.Type is PlanType.Challenge or PlanType.Loan && p.Schedule.Start.Date < rows[0].Created.Date)
                throw new ArgumentException("Choose a start date on or after account opening.");
            if (p.Type == PlanType.Challenge && !a.Physical || p.Type == PlanType.Goal &&
                !a.Liquid && a.Kind is not (AccountKind.FixedDeposit or AccountKind.Investment))
                throw new ArgumentException("Choose a savings account or a physical container.");
            if (p.Type == PlanType.Challenge && Scalar(db, tx, """
                SELECT COUNT(*) FROM Plans p JOIN PlanAccounts a ON p.Id=a.PlanId
                WHERE a.AccountId=@p0 AND p.Type='Challenge' AND p.CancelledAt IS NULL
                """, account) > 0)
                throw new ArgumentException("Stop the current challenge before starting a new one.");
            Run(db, tx, "INSERT INTO PlanAccounts(PlanId,AccountId) VALUES(@p0,@p1)", id, account);
        }
    }

    internal void StopPlan(long id, long? revision = null) => Write((db, tx) =>
    {
        if (Scalar(db, tx, """
            UPDATE Plans SET CancelledAt=@p0, Revision=Revision+1
            WHERE Id=@p1 AND (@p2 IS NULL OR Revision=@p2) AND CancelledAt IS NULL AND Type!='Loan' RETURNING Id
            """,DateTime.Now, id, revision) == 0) throw new ArgumentException("Choose an active schedule.");
        Audit(db, tx, "Cancel", "Plan", id);
        return true;
    });

    internal List<Payment> ReadPayments(DateTime? through) => Read(db => Query(db, null, """
        SELECT b.PlanId,b.Due,b.JournalId,j.Date,j.Amount,
            EXISTS(SELECT 1 FROM LedgerTransactions r WHERE r.OriginalId=j.Id AND r.Kind='Reversal' AND r.Date<=@p0),
            j.AccountId,b.Discount
        FROM BillPayments b JOIN LedgerTransactions j ON j.Id=b.JournalId WHERE j.Date<=@p0 ORDER BY j.Date DESC
        """, r => new Payment(r.GetInt64(0), new(r.GetInt64(1)), r.GetInt64(2), new(r.GetInt64(3)),
            r.GetInt64(4), r.GetBoolean(5), r.GetInt64(6), r.GetInt64(7)), through ?? DateTime.MaxValue));

    internal static void CheckPlanCash(SqliteConnection db, SqliteTransaction tx, Plan p, long cash, bool card)
    {
        var accounts = Query(db, tx, """
            SELECT Kind FROM Accounts WHERE Id=@p0 AND ProfileId=@p1 AND Currency=@p2 AND Archived=0 AND Closed=0
            """, r => new Account("", Enum.Parse<AccountKind>(r.GetString(0)), p.ProfileId), cash, p.ProfileId, p.Currency);
        if (accounts.Count != 1 || !(accounts[0].Liquid || (card && accounts[0].Kind == AccountKind.CreditCard)))
            throw new ArgumentException("Choose a matching account for this profile and currency.");
    }

    private static Dictionary<DateTime,long> BillPrices(SqliteConnection db, SqliteTransaction? tx, long planId) =>
        Query(db, tx, "SELECT Due, Amount FROM BillAmounts WHERE PlanId=@p0",
            r => (Due: new DateTime(r.GetInt64(0)), Amount: r.GetInt64(1)), planId)
            .ToDictionary(x => x.Due, x => x.Amount);

    internal Dictionary<DateTime,long> ReadBillPrices(long id) => Read(db => BillPrices(db, null, id));

    internal void EditBill(Plan p) => Write((db, tx) =>
    {
        if (!p.Bill || !p.Active) throw new ArgumentException("Choose an active bill or subscription.");
        var s = ValidatePlan(p);
        var prices = BillPrices(db, tx, p.Id);
        if (p.InstallmentPlan) BillSchedule.Installments(p, prices);
        if (prices.Count > 0 && Scalar(db, tx, """
            SELECT 1 FROM Plans WHERE Id=@p0 AND (ProfileId<>@p1 OR Currency<>@p2 OR (Installments>0)<>@p3)
            """, p.Id, p.ProfileId, p.Currency, p.InstallmentPlan) != 0)
            throw new ArgumentException("Keep the original profile, currency and installment type after recording payments.");
        if (Scalar(db, tx, """
            UPDATE Plans SET Type=@p0,Name=@p1,ProfileId=@p2,Currency=@p3,Start=@p4,Amount=@p5,
                Cycle=@p6,LastDate=@p7,Interval=@p8,Category=@p9,Notes=@p10,Reminder=@p11,
                Provider=@p12,Installments=@p13,Revision=Revision+1
            WHERE Id=@p14 AND Revision=@p15 AND CancelledAt IS NULL AND Type IN ('Bill','Subscription')
            RETURNING Id
            """, p.Type, p.Name.Trim(), p.ProfileId, p.Currency, s.Start.Date, s.Amount, s.Cycle, s.End?.Date,
            s.Interval, p.Category.Trim(), p.Notes, p.Reminder, p.Provider, p.Installments, p.Id, p.Revision) == 0)
            throw new InvalidOperationException("The schedule has changed. Refresh and review it again.");
        Audit(db, tx, "Edit", "Plan", p.Id);
        return true;
    });

    internal long RecordBill(Plan p, DateTime due, Posting? request, long existing, long? billTotal,
        long? expectedRevision, bool priceOnly = false, long discount = 0) => Write((db, tx) =>
    {
        if (!p.Bill || !p.Active) throw new ArgumentException("Choose an active bill or subscription.");
        if ((expectedRevision.HasValue && expectedRevision != p.Revision) ||
            Scalar(db, tx, "SELECT 1 FROM Plans WHERE Id=@p0 AND Revision=@p1 AND CancelledAt IS NULL",
                p.Id, p.Revision) == 0)
            throw new InvalidOperationException("The schedule has changed. Refresh and review it again.");
        var prices = BillPrices(db, tx, p.Id);
        var cycle = BillSchedule.Until(p, due, prices).FirstOrDefault(o => o.Due == due.Date)
            ?? throw new ArgumentException("Choose a valid due date.");
        var total = billTotal ?? cycle.Amount;
        if (total <= 0) throw new ArgumentException("Enter the full amount of this bill.");
        if (discount < 0 || discount > total || priceOnly && discount != 0)
            throw new ArgumentException("The discount must be between zero and the full bill amount.");
        prices[due.Date] = total;
        if (p.InstallmentPlan) BillSchedule.Installments(p, prices);
        long journal = existing;
        if (request != null)
        {
            CheckPlanCash(db, tx, p, request.AccountId, true);
            journal = Post(db, tx, request);
        }
        if (!priceOnly)
        {
            var amount = Scalar(db, tx, """
                SELECT j.Amount FROM LedgerTransactions j JOIN Accounts a ON a.Id=j.AccountId
                WHERE j.Id=@p0 AND j.Kind IN ('Expense','CardPurchase') AND a.ProfileId=@p1 AND a.Currency=@p2
                AND NOT EXISTS (SELECT 1 FROM LedgerTransactions r WHERE r.OriginalId=j.Id AND r.Kind='Reversal')
                """, journal, p.ProfileId, p.Currency);
            if (amount <= 0) throw new ArgumentException("Only an unreversed matching expense may be linked.");
            if (Scalar(db, tx, "SELECT COUNT(*) FROM BillPayments WHERE JournalId=@p0", journal) != 0)
                throw new ArgumentException("This expense is already linked to a bill.");
        }
        else if (journal != 0 || request != null || billTotal == null)
            throw new ArgumentException("Change the bill price separately from recording a payment.");
        Run(db, tx, """
            INSERT INTO BillAmounts(PlanId,Due,Amount) VALUES(@p0,@p1,@p2)
            ON CONFLICT(PlanId,Due) DO UPDATE SET Amount=excluded.Amount
            """, p.Id, due.Date, total);
        Run(db, tx, "UPDATE Plans SET Revision=Revision+1 WHERE Id=@p0", p.Id);
        if (priceOnly)
        {
            ValidateBillDiscounts(db,tx,p.Id,due.Date.Ticks);
            Audit(db, tx, "Edit", "BillAmount", p.Id);
            return 0;
        }
        Run(db, tx, "INSERT INTO BillPayments(JournalId,PlanId,Due,Discount) VALUES(@p0,@p1,@p2,@p3)", journal, p.Id, due.Date,discount);
        ValidateBillDiscounts(db,tx,p.Id,due.Date.Ticks);
        if(!BackupVault.BillPaymentsFit(db,tx,p.Id))
            throw new ArgumentException("The combined payments exceed the supported range.");
        Audit(db, tx, "Link", "BillPayment", journal);
        return journal;
    });

    static void ValidateBillDiscounts(SqliteConnection db,SqliteTransaction tx,long planId,long due)
    {
        if(!BackupVault.BillDiscountsValid(db,tx,planId,due))
            throw new ArgumentException("Discounts cannot exceed the bill total at any payment date.");
    }

    internal void ChangeDiscount(Plan expected,long journalId,long discount) => Write((db,tx) =>
    {
        var plan=RequireCurrentPlan(db,tx,expected);
        if(!plan.Bill || !plan.Active || discount<0)
            throw new ArgumentException("Choose an active bill and a non-negative discount.");
        var due=Query(db,tx,"""
            UPDATE BillPayments SET Discount=@p0 WHERE PlanId=@p1 AND JournalId=@p2
                AND NOT EXISTS (SELECT 1 FROM LedgerTransactions WHERE OriginalId=@p2 AND Kind='Reversal')
            RETURNING Due
            """,r=>r.GetInt64(0),discount,plan.Id,journalId);
        if(due.Count!=1) throw new ArgumentException("Select a current payment on this bill.");
        ValidateBillDiscounts(db,tx,plan.Id,due[0]);
        Run(db,tx,"UPDATE Plans SET Revision=Revision+1 WHERE Id=@p0",plan.Id);
        Audit(db,tx,"Edit discount","BillPayment",journalId);
        return true;
    });

    internal long RevalueAccount(Account expected, long newValue, bool verified, string reason, string key) => Write((db, tx) =>
    {
        var account = FindAccount(db, tx, expected.Id);
        if (account.Kind is not (AccountKind.Property or AccountKind.Gold or AccountKind.Equipment or
            AccountKind.Vehicle or AccountKind.Investment or AccountKind.OtherAsset) || newValue < 0)
            throw new ArgumentException("Choose a non-cash asset and a non-negative value.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Describe the basis of this valuation.");
        long balance = Scalar(db, tx, "SELECT SUM(Amount) FROM LedgerEntries WHERE AccountId=@p0", account.Id);
        if (expected.Balance != balance) throw new InvalidOperationException("The balance changed. Refresh, then review the valuation.");
        if (newValue == balance) throw new ArgumentException("The valuation matches the current balance.");
        return Post(db, tx, new(Kind.Valuation, account.Id, checked(newValue - balance), DateTime.Now,
            Category: verified ? "Verified" : "Estimate", Description: reason, Key: key));
    });

    internal List<(DateTime Date,long Amount)> Deposits(long id, DateTime start, DateTime through) =>
        Read(db => Query(db, null, """
            SELECT e.Date,e.Amount FROM LedgerEntries e JOIN LedgerTransactions j ON j.Id=e.TransactionId
            WHERE e.AccountId=@p0 AND e.Date BETWEEN @p1 AND @p2 AND e.Amount>0
            AND j.Kind NOT IN ('Opening','Adjustment','Valuation','Reversal')
            AND NOT EXISTS (SELECT 1 FROM LedgerTransactions r WHERE r.Kind='Reversal' AND r.Date<=@p2
                AND r.OriginalId=CASE WHEN j.Kind='Completion' THEN j.OriginalId ELSE j.Id END)
            ORDER BY e.Date
            """, r => (new DateTime(r.GetInt64(0)), r.GetInt64(1)), id, start, through));
}
