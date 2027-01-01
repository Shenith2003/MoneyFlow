using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using System.Globalization;
using System.Text.Json;

namespace MoneyFlow.Infrastructure;

/// <summary>Reconcile posted requests with their indexed fields and ordered lines
/// in the same snapshot as the database checks. Never post or rewrite a journal.</summary>
internal static class JournalIntegrity
{
    const string Failure = "A journal, its entries or its exchange details do not agree.";

    static void Check(bool valid)
    {
        if (!valid) throw new InvalidDataException(Failure);
    }

    internal static void Validate(SqliteConnection db, SqliteTransaction? tx)
    {
        try { Read(db, tx); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or
            OverflowException or JsonException or FormatException or KeyNotFoundException or InvalidCastException)
        {
            // Parser diagnostics may contain data from a private financial record.
            throw new InvalidDataException(Failure);
        }
    }

    static void Read(SqliteConnection db, SqliteTransaction? tx)
    {
        // Mutable account state (closed, archived, sealed) describes today.
        // Replay uses only the identity and opening date valid for historical postings.
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id,Kind,ProfileId,Currency,Created FROM Accounts";
        var accounts = new Dictionary<long,Account>();
        var transit = new Dictionary<(long,string),Account>();
        using (var rows = cmd.ExecuteReader())
        {
            while (rows.Read())
            {
                var kind = Enum.Parse<AccountKind>(rows.GetString(1));
                Check(Enum.IsDefined(kind) && kind.ToString() == rows.GetString(1));
                var a = new Account("", kind, rows.GetInt64(2), rows.GetString(3), rows.GetInt64(0),
                    Created:new DateTime(rows.GetInt64(4)));
                accounts.Add(a.Id,a);
                if (kind == AccountKind.InTransit) transit.Add((a.ProfileId,a.Currency),a);
            }
        }

        // Keep only originals needed by a subsequent refund, reversal or completion.
        // Two ordered cursors avoid copying large split requests once per entry.
        var linked = new Dictionary<long,Journal>();
        var completed = new Dictionary<long,Journal>();
        var refunds = new Dictionary<(long Original,long Profile,string Currency,string Category),SortedDictionary<long,decimal>>();
        cmd.CommandText = """
            SELECT j.Id,j.Data,j.Kind,j.AccountId,j.OtherId,j.OriginalId,j.Plan,j.Amount,j.Date,j.Key,
                x.FromCurrency,x.ToCurrency,x.Rate,x.RoundingMinor,x.GainLossMinor,
                EXISTS(SELECT 1 FROM LedgerTransactions l WHERE l.OriginalId=j.Id)
            FROM LedgerTransactions j LEFT JOIN ExchangeRates x ON x.TransactionId=j.Id ORDER BY j.Id
            """;
        using var detail = db.CreateCommand();
        detail.Transaction = tx;
        detail.CommandText = """
            SELECT TransactionId,AccountId,Amount,Currency,Bucket,Category,ProfileId
            FROM LedgerEntries ORDER BY TransactionId,Id
            """;
        using var lines = detail.ExecuteReader();
        using var data = cmd.ExecuteReader();
        bool more = lines.Read();
        while (data.Read())
        {
            long id = data.GetInt64(0);
            var p = JsonSerializer.Deserialize<Posting>(data.GetString(1)) ?? throw new InvalidDataException(Failure);
            Check(p.Kind.ToString() == data.GetString(2) && p.AccountId == data.GetInt64(3) &&
                p.OtherId == NullableId(data,4) && p.OriginalId == NullableId(data,5) &&
                p.Plan == data.GetString(6) && p.Amount == data.GetInt64(7) && p.Date.Ticks == data.GetInt64(8) &&
                p.Key == (data.IsDBNull(9) ? null : data.GetString(9)));
            Check(p.Payments?.Any(x=>x is null) != true && p.Categories?.Any(x=>x is null) != true &&
                p.Denominations?.Any(x=>x is null) != true && p.Category != null);
            var entries = new List<Entry>();
            while (more && lines.GetInt64(0) == id)
            {
                entries.Add(new(NullableId(lines,1),lines.GetInt64(2),lines.GetString(3),
                    lines.GetString(4),lines.GetString(5),lines.GetInt64(6)));
                more = lines.Read();
            }
            Check(entries.Count > 0);
            var source = accounts[p.AccountId];
            var current = new Journal(id,p,entries);
            if (data.GetBoolean(15)) linked.Add(id,current);
            if (p.OriginalId.HasValue) Check(p.OriginalId.Value < id);
            Check((p.Kind == Kind.Exchange) == !data.IsDBNull(10));
            if (p.Kind == Kind.Exchange)
            {
                var (_,rounding,gain) = Rules.Exchange(p.Amount,p.Rate,p.Received);
                Check(data.GetString(10) == source.Currency && data.GetString(11) == accounts[p.OtherId!.Value].Currency &&
                    decimal.Parse(data.GetString(12),CultureInfo.InvariantCulture) == p.Rate &&
                    decimal.Parse(data.GetString(13),CultureInfo.InvariantCulture) == rounding &&
                    data.GetInt64(14) == gain);
            }

            if (p.Kind is Kind.Reversal or Kind.Completion)
            {
                var original = linked[p.OriginalId!.Value];
                var prior = original.Data;
                Check(p.Amount == prior.Amount && p.OtherId == prior.OtherId && p.Date >= prior.Date && p.Fee == 0);
                if (p.Kind == Kind.Completion)
                {
                    Check(prior.Kind == Kind.Pending);
                    var holding = original.Entries.Single(e=>e.AccountId.HasValue && e.Amount>0);
                    var to = accounts[p.OtherId!.Value];
                    Check(p.AccountId == holding.AccountId && entries.Count == 2 &&
                        entries[0] == (holding with { Amount = -p.Amount }) &&
                        entries[1] == new Entry(to.Id,p.Amount,to.Currency,"Account",prior.Category,to.ProfileId));
                    completed.Add(original.Id,current);
                }
                else
                {
                    Check(prior.Kind is not (Kind.Completion or Kind.Reversal) && p.AccountId == prior.AccountId);
                    var expected = original.Entries.AsEnumerable();
                    if (completed.TryGetValue(original.Id,out var completion))
                    {
                        Check(p.Date >= completion.Data.Date);
                        expected = expected.Concat(completion.Entries);
                    }
                    Check(entries.SequenceEqual(expected.Select(e=>e with { Amount = checked(-e.Amount) })));
                    if (prior.Kind == Kind.Refund) TrackRefund(prior.OriginalId!.Value, current);
                }
                continue;
            }

            Entry[]? credit = null;
            if (p.Kind == Kind.Refund)
            {
                var purchase = linked[p.OriginalId!.Value];
                Check(p.Date >= purchase.Data.Date && purchase.Data.Kind is Kind.Expense or Kind.CardPurchase
                    or Kind.ServiceCharge or Kind.InterestExpense or Kind.Split);
                credit = entries.Skip(1).ToArray();
                Check(credit.All(e=>e.Bucket=="Expense" && e.Amount<0 &&
                    e.ProfileId==source.ProfileId && e.Currency==source.Currency));
                TrackRefund(purchase.Id,current);
            }
            var escrow = p.Kind == Kind.Pending ? transit[(source.ProfileId,source.Currency)] : null;
            var posted = Rules.Expand(p,key=>accounts[key],escrow,credit,opening:p.Kind==Kind.Opening);
            Check(entries.SequenceEqual(posted));
        }
        Check(!more);

        // Simultaneous corrections cancel at the same effective instant.
        // Signed decimal totals avoid overflow when adding same-tick reversals.
        foreach (var (key,events) in refunds)
        {
            var limit = linked[key.Original].Entries.Where(e=>e.Bucket=="Expense" && e.ProfileId==key.Profile &&
                e.Currency==key.Currency && e.Category==key.Category).Sum(e=>(decimal)e.Amount);
            Check(limit>0);
            decimal refunded = 0;
            foreach (var change in events.Values)
            {
                refunded += change;
                Check(refunded >= 0 && refunded <= limit);
            }
        }
        void TrackRefund(long purchase,Journal change)
        {
            foreach (var e in change.Entries.Where(e=>e.Bucket=="Expense"))
            {
                var key = (purchase,e.ProfileId,e.Currency,e.Category);
                if (!refunds.TryGetValue(key,out var events)) refunds.Add(key, events = new());
                var moment = change.Data.Date.Ticks;
                events[moment] = events.GetValueOrDefault(moment) - e.Amount;
            }
        }
    }

    static long? NullableId(SqliteDataReader reader,int column) =>
        reader.IsDBNull(column) ? null : reader.GetInt64(column);
}
