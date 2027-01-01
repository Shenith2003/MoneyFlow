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
    bool Carry = false, long Principal = 0, long Id = 0, DateTime? CancelledAt = null)
{
    public bool Bill => Type is PlanType.Bill or PlanType.Subscription;
    public bool Active => CancelledAt == null;
    public override string ToString() => Name;
}

public record Payment(long PlanId, DateTime Due, long JournalId, DateTime Date, long Amount, bool Reversed, long AccountId);
public record Reminder(Plan Plan, DateTime Date, long Remaining)
{
    public string Name => Plan.Name;
    public string Type => Plan.Type.ToString();
    public string Currency => Plan.Currency;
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
        if (version > 1) throw new InvalidDataException("These plans require a newer MoneyFlow version.");
        if (version == 1) return;
        Run(db, tx, """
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
    }

    internal List<Plan> ReadPlans(long? profileId) => Read(db => Query(db, null, """
        SELECT p.Id, p.Type, p.Name, p.ProfileId, p.Currency, p.Start, p.Amount, p.Cycle, p.LastDate, p.Interval,
            p.Increase, p.Category, p.Notes, p.Reminder, p.Carry, p.Principal, p.CancelledAt,
            (SELECT group_concat(AccountId) FROM PlanAccounts WHERE PlanId=p.Id)
        FROM Plans p WHERE (@p0 IS NULL OR p.ProfileId=@p0) ORDER BY p.Id DESC
        """, r => new Plan(Enum.Parse<PlanType>(r.GetString(1)), r.GetString(2), r.GetInt64(3), r.GetString(4),
            new(new(r.GetInt64(5)), r.GetInt64(6), Enum.Parse<Cycle>(r.GetString(7)),
                r.IsDBNull(8) ? null : new(r.GetInt64(8)), r.GetInt32(9), r.GetInt64(10)),
            r.IsDBNull(17) ? [] : r.GetString(17).Split(',').Select(long.Parse).ToArray(),
            r.GetString(11), r.GetString(12), r.GetBoolean(13), r.GetBoolean(14), r.GetInt64(15), r.GetInt64(0),
            r.IsDBNull(16) ? null : new(r.GetInt64(16))), profileId));

    internal static long InsertPlan(SqliteConnection db, SqliteTransaction tx, Plan p)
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
        if (p.Type == PlanType.Budget && Scalar(db, tx, """
            SELECT COUNT(*) FROM Plans WHERE Type='Budget' AND ProfileId=@p0 AND Currency=@p1
                AND Category=@p2 COLLATE NOCASE AND Cycle=@p3 AND CancelledAt IS NULL
            """, p.ProfileId, p.Currency, p.Category.Trim(), s.Cycle) != 0)
            throw new ArgumentException("An active budget already covers this category and period.");
        long id = Scalar(db, tx, """
            INSERT INTO Plans(Type,Name,ProfileId,Currency,Start,Amount,Cycle,LastDate,Interval,Increase,
                Category,Notes,Reminder,Carry,Principal)
            VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14) RETURNING Id
            """, p.Type, p.Name.Trim(), p.ProfileId, p.Currency, s.Start.Date, s.Amount, s.Cycle, s.End?.Date,
            s.Interval, s.Increase, p.Category.Trim(), p.Notes, p.Reminder, p.Carry, p.Principal);
        foreach (long account in p.AccountIds)
        {
            var rows = Query(db, tx, """
                SELECT Kind FROM Accounts WHERE Id=@p0 AND ProfileId=@p1 AND Currency=@p2 AND Archived=0 AND Closed=0
                """, r => Enum.Parse<AccountKind>(r.GetString(0)), account, p.ProfileId, p.Currency);
            if (rows.Count == 0)
                throw new ArgumentException("All accounts must be active, with the same currency and profile.");
            var a = new Account("", rows[0], p.ProfileId);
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
        Audit(db, tx, "Create", "Plan", id);
        return id;
    }

    internal void StopPlan(long id) => Write((db, tx) =>
    {
        if (Scalar(db, tx, "UPDATE Plans SET CancelledAt=@p0 WHERE Id=@p1 AND CancelledAt IS NULL AND Type!='Loan' RETURNING Id",
            DateTime.Now, id) == 0) throw new ArgumentException("Choose an active schedule.");
        Audit(db, tx, "Cancel", "Plan", id);
        return true;
    });

    internal List<Payment> ReadPayments(DateTime? through) => Read(db => Query(db, null, """
        SELECT b.PlanId,b.Due,b.JournalId,j.Date,j.Amount,
            EXISTS(SELECT 1 FROM LedgerTransactions r WHERE r.OriginalId=j.Id AND r.Kind='Reversal' AND r.Date<=@p0),
            j.AccountId
        FROM BillPayments b JOIN LedgerTransactions j ON j.Id=b.JournalId WHERE j.Date<=@p0 ORDER BY j.Date DESC
        """, r => new Payment(r.GetInt64(0), new(r.GetInt64(1)), r.GetInt64(2), new(r.GetInt64(3)),
            r.GetInt64(4), r.GetBoolean(5), r.GetInt64(6)), through ?? DateTime.MaxValue));

    internal static void CheckPlanCash(SqliteConnection db, SqliteTransaction tx, Plan p, long cash, bool card)
    {
        var accounts = Query(db, tx, """
            SELECT Kind FROM Accounts WHERE Id=@p0 AND ProfileId=@p1 AND Currency=@p2 AND Archived=0 AND Closed=0
            """, r => new Account("", Enum.Parse<AccountKind>(r.GetString(0)), p.ProfileId), cash, p.ProfileId, p.Currency);
        if (accounts.Count != 1 || !(accounts[0].Liquid || (card && accounts[0].Kind == AccountKind.CreditCard)))
            throw new ArgumentException("Choose a matching account for this profile and currency.");
    }

    internal long RecordBill(Plan p, DateTime due, Posting? request, long existing) => Write((db, tx) =>
    {
        if (!p.Bill || !p.Schedule.Until(due).Any(o => o.Due == due.Date)
            || Scalar(db, tx, "SELECT COUNT(*) FROM Plans WHERE Id=@p0 AND CancelledAt IS NULL", p.Id) == 0)
            throw new ArgumentException("Choose an active bill and a valid due date.");
        long journal = existing;
        if (request != null)
        {
            CheckPlanCash(db, tx, p, request.AccountId, true);
            journal = Post(db, tx, request);
        }
        long amount = Scalar(db, tx, """
            SELECT j.Amount FROM LedgerTransactions j JOIN Accounts a ON a.Id=j.AccountId
            WHERE j.Id=@p0 AND j.Kind IN ('Expense','CardPurchase') AND a.ProfileId=@p1 AND a.Currency=@p2
            AND NOT EXISTS (SELECT 1 FROM LedgerTransactions r WHERE r.OriginalId=j.Id AND r.Kind='Reversal')
            """, journal, p.ProfileId, p.Currency);
        if (amount <= 0) throw new ArgumentException("Only an unreversed matching expense may be linked.");
        if (Scalar(db, tx, "SELECT COUNT(*) FROM BillPayments WHERE JournalId=@p0", journal) != 0)
            throw new ArgumentException("This expense is already linked to a bill.");
        // A reversal frees its payment only at its effective date. Check the
        // whole interval from the proposed expense onward, including later
        // payments. Group simultaneous changes before measuring the peak.
        long peakPaid = Scalar(db, tx, """
            WITH linked AS (
                SELECT j.Id,j.Date,j.Amount FROM BillPayments b
                JOIN LedgerTransactions j ON j.Id=b.JournalId
                WHERE b.PlanId=@p0 AND b.Due=@p1
            ), changes(moment,delta) AS (
                SELECT Date,Amount FROM linked
                UNION ALL
                SELECT r.Date,-l.Amount FROM linked l
                JOIN LedgerTransactions r ON r.OriginalId=l.Id AND r.Kind='Reversal'
                UNION ALL
                SELECT Date,0 FROM LedgerTransactions WHERE Id=@p2
            ), balances AS (
                SELECT moment,SUM(SUM(delta)) OVER (ORDER BY moment) AS paid
                FROM changes GROUP BY moment
            )
            SELECT MAX(paid) FROM balances
            WHERE moment >= (SELECT Date FROM LedgerTransactions WHERE Id=@p2)
            """, p.Id, due.Date, journal);
        if (amount > p.Schedule.Amount - peakPaid)
            throw new ArgumentException("The payment would exceed the bill amount. Check the payment and reversal dates.");
        Run(db, tx, "INSERT INTO BillPayments(JournalId,PlanId,Due) VALUES(@p0,@p1,@p2)", journal, p.Id, due.Date);
        Audit(db, tx, "Link", "BillPayment", journal);
        return journal;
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
