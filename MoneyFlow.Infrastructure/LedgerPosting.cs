using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using System.Text.Json;
using static MoneyFlow.Domain.Rules;

namespace MoneyFlow.Infrastructure;

public sealed partial class Ledger
{
    public long Post(Posting posting) => Write((db, tx) => Post(db, tx, posting));

    internal long Post(SqliteConnection db, SqliteTransaction tx, Posting request)
    {
        var session = new PostingSession(db, tx);
        var id = session.Post(request);
        session.Validate();
        return id;
    }

    public IReadOnlyList<long> PostBatch(IReadOnlyList<Posting> batch) => Write((db, tx) =>
    {
        var session = new PostingSession(db, tx);
        var ids = batch.Select(p => session.Post(p)).ToList();
        session.Validate();
        return ids;
    });

    public long Complete(long journalId, DateTime date, string? key = null) => Write((db, tx) =>
    {
        var session = new PostingSession(db, tx);
        var id = session.Complete(FindJournal(db, tx, journalId), date, key);
        session.Validate();
        return id;
    });

    public long Reverse(long journalId, DateTime date, string reason, string? key = null) => Write((db, tx) =>
    {
        var session = new PostingSession(db, tx);
        var id = session.Reverse(FindJournal(db, tx, journalId), date, reason, key);
        session.Validate();
        return id;
    });

    /// <summary>Reverse at the original effective date and append a replacement in one transaction.</summary>
    public long Correct(long journalId, Posting replacement, string reason) => Write((db, tx) =>
    {
        var session = new PostingSession(db, tx);
        var original = FindJournal(db, tx, journalId);
        if (session.Duplicate(replacement) is long existing)
        {
            Require(Scalar(db, tx, "SELECT ReplacementId FROM Corrections WHERE OriginalId=@p0", journalId)
                == existing, "Choose a new transaction for the replacement.");
            return existing;
        }
        Require(!original.Completed && original.Data.Kind != Kind.Opening,
            "Reverse completed transfers explicitly. Use a balance adjustment for openings.");
        Require(Scalar(db, tx, "SELECT 1 FROM BillPayments WHERE JournalId=@p0", journalId) == 0 &&
            string.IsNullOrEmpty(original.Data.Plan),
            "Reverse linked payments and record the corrected payment in its plan.");
        session.Reverse(original, original.Data.Date, reason, null);
        var id = session.Post(replacement);
        CopyReceipts(db,tx,journalId,id);
        Run(db, tx, "INSERT INTO Corrections(OriginalId,ReplacementId) VALUES(@p0,@p1)", journalId, id);
        session.Validate();
        return id;
    });

    /// <summary>
    /// Bound to a single SQLite transaction. Cache immutable account metadata only.
    /// Validate the effective balance timeline once per touched account, after all
    /// related journals have been written and before the transaction may commit.
    /// </summary>
    private sealed class PostingSession(SqliteConnection db, SqliteTransaction tx)
    {
        // Preserve local wall time on a backup restored in another time zone.
        private static string JournalData(Posting p) =>
            JsonSerializer.Serialize(p with { Date = DateTime.SpecifyKind(p.Date, DateTimeKind.Unspecified) });

        private readonly Dictionary<long, Account> accounts = [];
        private readonly Dictionary<long, DateTime> changed = [];

        internal Account Account(long id)
        {
            if (!accounts.TryGetValue(id, out var account)) accounts[id] = account = FindAccount(db, tx, id);
            return account;
        }

        internal long? Duplicate(Posting p)
        {
            if (p.Key is null) return null;
            Require(!string.IsNullOrWhiteSpace(p.Key), "Supply a nonempty submission key.");
            var row = Query(db, tx, "SELECT Id,Data FROM LedgerTransactions WHERE Key=@p0",
                r => (Id: r.GetInt64(0), Data: r.GetString(1)), p.Key).SingleOrDefault();
            if (row.Id == 0) return null;
            Require(row.Data == JournalData(p), "The submission key belongs to a different transaction.");
            if(p.NewReceipt is { } receipt)
                Require(Scalar(db,tx,"SELECT 1 FROM JournalReceipts r JOIN ReceiptFiles f ON r.FileId=f.Id WHERE r.JournalId=@p0 AND f.Digest=@p1",
                    row.Id,System.Security.Cryptography.SHA256.HashData(receipt.Content))==1,"The submitted receipt has changed.");
            return row.Id;
        }

        internal long Post(Posting p, bool opening = false)
        {
            if (Duplicate(p) is long existing) return existing;
            var primary = Account(p.AccountId);
            var lines = Expand(p, Account, p.Kind == Kind.Pending ? Transit(primary, p.Date) : null,
                p.Kind == Kind.Refund ? RefundLines(p, primary) : null, opening);
            if (p.Kind == Kind.CardSettlement) CheckCardSettlement(p);
            var id = Append(p, lines);
            if(p.NewReceipt!=null)SaveReceipt(db,tx,id,p.NewReceipt);
            if (p.Kind == Kind.Exchange)
            {
                var (_, rounding, gain) = Exchange(p.Amount, p.Rate, p.Received);
                Run(db, tx, """
                    INSERT INTO ExchangeRates(TransactionId,FromCurrency,ToCurrency,Rate,RoundingMinor,GainLossMinor)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
                    """, id, primary.Currency, Account(p.OtherId!.Value).Currency, p.Rate, rounding, gain);
            }
            return id;
        }

        private void CheckCardSettlement(Posting payment)
        {
            var card = payment.OtherId!.Value;
            var due = -BalanceAt(db, tx, card, payment.Date);
            Require(due >= payment.Amount, "The settlement exceeds the card balance due.");
            // A later purchase cannot hide an overpayment at an intervening settlement.
            // Only check settlement instants. Refunds can leave a legitimate card credit.
            // A correction offsets the old payment at its exact effective time.
            Require(Scalar(db, tx, """
                WITH changes AS (
                    SELECT p.Kind, SUM(e.Amount) OVER (
                        ORDER BY e.Date,e.TransactionId,e.Id ROWS UNBOUNDED PRECEDING) AS delta
                    FROM LedgerEntries e JOIN LedgerTransactions p ON p.Id=e.TransactionId
                    WHERE e.AccountId=@p0 AND e.Date>@p1
                      AND NOT EXISTS (SELECT 1 FROM LedgerTransactions r
                          WHERE r.OriginalId=p.Id AND r.Kind='Reversal' AND r.Date=p.Date)
                      AND NOT (p.Kind='Reversal' AND EXISTS (SELECT 1 FROM LedgerTransactions o
                          WHERE o.Id=p.OriginalId AND o.Date=p.Date))
                )
                SELECT 1 FROM changes WHERE Kind='CardSettlement' AND delta>@p2 LIMIT 1
                """, card, payment.Date, due - payment.Amount) == 0,
                "This payment would cause a later card settlement to exceed the amount due.");
        }

        private Account Transit(Account source, DateTime date)
        {
            var id = Scalar(db, tx, """
                SELECT Id FROM Accounts WHERE Kind='InTransit' AND ProfileId=@p0 AND Currency=@p1
                """, source.ProfileId, source.Currency);
            if (id == 0)
            {
                var prefix = $"In transit · {source.Currency}";
                var name = prefix;
                for (int suffix = 2; Scalar(db, tx, "SELECT Id FROM Accounts WHERE ProfileId=@p0 AND Name=@p1",
                    source.ProfileId, name) != 0; suffix++) name = $"{prefix} ({suffix})";
                id = InsertAccount(db, tx, new(name, AccountKind.InTransit,
                    source.ProfileId, source.Currency, Restricted: true, Created: date));
            }
            else if (date < Account(id).Created)
            {
                Run(db, tx, "UPDATE Accounts SET Created=@p0 WHERE Id=@p1", date, id);
                accounts.Remove(id);
            }
            return Account(id);
        }

        internal long Complete(Journal original, DateTime date, string? key)
        {
            var p = original.Data;
            Require(p.Kind == Kind.Pending && date >= p.Date, "Complete a pending transfer on or after its start date.");
            var source = original.Entries.Single(x => x.AccountId.HasValue && x.Amount > 0);
            var request = new Posting(Kind.Completion, source.AccountId!.Value, p.Amount, date, p.OtherId,
                Description: "Transfer received", Reference: p.Reference, OriginalId: original.Id, Key: key);
            if (Duplicate(request) is long existing) return existing;
            Require(!original.Reversed && !original.Completed, "This transfer has already been resolved.");
            var to = Account(p.OtherId!.Value);
            Entry[] lines = [source with { Amount = -p.Amount }, new(to.Id, p.Amount, to.Currency, "Account", p.Category, to.ProfileId)];
            CheckLines(lines, Account, date);
            return Append(request, lines);
        }

        internal long Reverse(Journal original, DateTime date, string reason, string? key)
        {
            var p = original.Data;
            Require(!string.IsNullOrWhiteSpace(reason), "Explain why this transaction is being reversed.");
            Require(date >= p.Date, "A reversal cannot precede its original.");
            Require(p.Kind is not (Kind.Reversal or Kind.Completion),
                "Choose the original transaction, not a completion or reversal.");
            var request = new Posting(Kind.Reversal, p.AccountId, p.Amount, date, p.OtherId,
                Category: p.Category, Description: reason, OriginalId: original.Id, Key: key);
            if (Duplicate(request) is long existing) return existing;
            Require(!original.Reversed, "This transaction has already been reversed.");
            Require(Scalar(db, tx, """
                SELECT 1 FROM LedgerTransactions f WHERE f.OriginalId=@p0 AND f.Kind='Refund'
                    AND NOT EXISTS(SELECT 1 FROM LedgerTransactions r WHERE r.OriginalId=f.Id AND r.Kind='Reversal'
                        AND r.Date<=@p1) LIMIT 1
                """, original.Id, date) == 0, "Reverse the associated refunds first.");
            var lines = original.Entries.ToList();
            if (original.Completed)
            {
                var completion = FindJournal(db, tx, Scalar(db, tx,
                    "SELECT Id FROM LedgerTransactions WHERE OriginalId=@p0 AND Kind='Completion'", original.Id));
                Require(date >= completion.Data.Date, "Reverse this transfer on or after the completion date.");
                lines.AddRange(completion.Entries);
            }
            var opposite = lines.Select(e => e with { Amount = checked(-e.Amount) }).ToArray();
            CheckLines(opposite, Account, date);
            return Append(request, opposite);
        }

        private List<Entry> RefundLines(Posting p, Account destination)
        {
            Require(p.OriginalId.HasValue, "Select the original expense for the refund.");
            var prior = FindJournal(db, tx, p.OriginalId!.Value);
            Require(!prior.Reversed && prior.Data.Kind is Kind.Expense or Kind.InterestExpense or Kind.CardPurchase
                or Kind.ServiceCharge or Kind.Split, "Refund an unreversed purchase or expense.");
            Require(p.Date >= prior.Data.Date, "A refund cannot precede its expense.");
            var previous = Query(db, tx, """
                SELECT e.ProfileId,e.Category,e.Amount,j.Date FROM LedgerTransactions j
                JOIN LedgerEntries e ON e.TransactionId=j.Id
                WHERE e.Bucket='Expense' AND ((j.Kind='Refund' AND j.OriginalId=@p0)
                    OR (j.Kind='Reversal' AND j.OriginalId IN
                      (SELECT Id FROM LedgerTransactions WHERE Kind='Refund' AND OriginalId=@p0)))
                ORDER BY j.Date,j.Id,e.Id
                """, r => (ProfileId: r.GetInt64(0), Category: r.GetString(1), Amount: r.GetInt64(2), Date: r.GetInt64(3)),
                prior.Id);
            long left = p.Amount;
            var lines = new List<Entry>();
            var costs = prior.Entries.Where(x => x.Bucket == "Expense" && x.ProfileId == destination.ProfileId).ToList();
            Require(costs.Count > 0, "Refund the original paying profile.");
            Require(costs.All(x => x.Currency == destination.Currency), "The refund must use the original currency.");
            // Reserve the peak outstanding credit from the requested instant onward.
            // Reversals release capacity only at their effective time.
            var reserved = new Dictionary<string, long>();
            foreach (var history in previous.Where(x => x.ProfileId == destination.ProfileId).GroupBy(x => x.Category))
            {
                var outstanding = -history.Where(x => x.Date <= p.Date.Ticks).Sum(x => x.Amount);
                var peak = outstanding;
                // An offset at the exact same tick as a mistaken refund makes no
                // claim on earlier dates. Apply simultaneous entries together.
                foreach (var instant in history.Where(x => x.Date > p.Date.Ticks).GroupBy(x => x.Date))
                {
                    outstanding -= instant.Sum(x => x.Amount);
                    peak = Math.Max(peak, outstanding);
                }
                reserved[history.Key] = peak;
            }
            // Walk the invoice in order. Two Food lines separated by a Travel
            // line must not receive a single combined credit ahead of Travel.
            foreach (var cost in costs)
            {
                var taken = reserved.GetValueOrDefault(cost.Category);
                var used = Math.Min(taken, cost.Amount);
                reserved[cost.Category] = taken - used;
                var applied = Math.Min(cost.Amount - used, left);
                if (applied > 0)
                {
                    lines.Add(cost with { Amount = -applied });
                    left -= applied;
                }
                if (left == 0) break;
            }
            Require(left == 0, "The refund exceeds this profile's unrefunded expense.");
            return lines;
        }

        private long Append(Posting p, IReadOnlyList<Entry> lines)
        {
            var id = Scalar(db, tx, """
                INSERT INTO LedgerTransactions(Kind,AccountId,OtherId,OriginalId,Plan,Amount,Date,Data,Key)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8) RETURNING Id
                """, p.Kind, p.AccountId, p.OtherId, p.OriginalId, p.Plan, p.Amount, p.Date, JournalData(p), p.Key);
            foreach (var entry in lines)
            {
                Run(db, tx, """
                    INSERT INTO LedgerEntries(TransactionId,AccountId,ProfileId,Currency,Amount,Date,Bucket,Category)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)
                    """, id, entry.AccountId, entry.ProfileId, entry.Currency, entry.Amount, p.Date, entry.Bucket, entry.Category);
                if (entry.AccountId is long account && (!changed.TryGetValue(account, out var first) || p.Date < first))
                    changed[account] = p.Date;
            }
            Run(db, tx, "UPDATE LedgerTransactions SET Posted=1 WHERE Id=@p0", id);
            Audit(db, tx, p.Kind.ToString(), "Journal", id);
            return id;
        }

        internal void Validate()
        {
            foreach (var (id, start) in changed)
            {
                var account = Account(id);
                // Same-timestamp lines are effective together, including offsetting
                // corrections. Check every later instant, not only today's balance.
                var range = Query(db, tx, """
                    WITH changes(moment,delta) AS (
                        SELECT 0,COALESCE(SUM(Amount),0) FROM LedgerEntries WHERE AccountId=@p0 AND Date<@p1
                        UNION ALL
                        SELECT Date,SUM(Amount) FROM LedgerEntries WHERE AccountId=@p0 AND Date>=@p1 GROUP BY Date
                    ), balances AS (
                        SELECT SUM(delta) OVER (ORDER BY moment ROWS UNBOUNDED PRECEDING) AS value FROM changes
                    )
                    SELECT MIN(value),MAX(value) FROM balances
                    """, r => (Minimum: r.GetInt64(0), Maximum: r.GetInt64(1)), id, start).Single();
                Require(account.Liability || range.Minimum >= 0,
                    "Insufficient funds. Check this and later balances, including fees.");
                Require(range.Minimum > long.MinValue, "This debt exceeds the maximum representable amount.");
                Require(!IsDebt(account) || range.Maximum <= 0,
                    "The payment exceeds the debt outstanding on this or a later date.");
            }
        }
    }

    private static long BalanceAt(SqliteConnection db, SqliteTransaction tx, long id, DateTime date) =>
        Scalar(db, tx, "SELECT COALESCE(SUM(Amount),0) FROM LedgerEntries WHERE AccountId=@p0 AND Date<=@p1", id, date);
}
