using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using System.Text.Json;

namespace MoneyFlow.Infrastructure;

public record PeriodSnapshot(IReadOnlyList<Account> Accounts,IReadOnlyList<Journal> History);

public sealed partial class Ledger
{
    public IReadOnlyList<Journal> History(DateTime? from = null, DateTime? to = null) =>
        Read(db => ReadJournals(db, null, from ?? DateTime.MinValue, to ?? DateTime.MaxValue));

    // A register and its closing balances must reflect one SQLite read snapshot.
    public PeriodSnapshot Snapshot(DateTime from, DateTime to) => Read(db=>{
        if(to<from)throw new ArgumentException("The end date must follow the start date.");
        using var tx=db.BeginTransaction(deferred:true);
        var result=new PeriodSnapshot(ReadAccounts(db,tx,to),ReadJournals(db,tx,from,to));
        tx.Commit();
        return result;
    });

    private static Journal FindJournal(SqliteConnection db, SqliteTransaction tx, long id) =>
        ReadJournals(db, tx, DateTime.MinValue, DateTime.MaxValue, id).SingleOrDefault()
            ?? throw new InvalidOperationException("Choose a posted transaction.");

    private static List<Journal> ReadJournals(SqliteConnection db, SqliteTransaction? tx, DateTime from,
        DateTime to, long? id = null)
    {
        // Status is relative to the last instant in the requested period. A later
        // reversal must not retroactively mark an earlier statement as reversed.
        const string selection = """
            SELECT j.Id,j.Data,
                EXISTS(SELECT 1 FROM LedgerTransactions r WHERE r.Kind='Reversal'
                    AND r.OriginalId=CASE WHEN j.Kind='Completion' THEN j.OriginalId ELSE j.Id END AND r.Date<=@p1),
                EXISTS(SELECT 1 FROM LedgerTransactions c WHERE c.Kind='Completion' AND c.OriginalId=j.Id AND c.Date<=@p1),
                e.AccountId,e.Amount,e.Currency,e.Bucket,e.Category,e.ProfileId
            FROM LedgerTransactions j JOIN LedgerEntries e ON e.TransactionId=j.Id
            WHERE j.Posted=1 AND j.Date BETWEEN @p0 AND @p1
            """;
        const string order=" ORDER BY j.Date DESC,j.Id DESC,e.Id";
        using var command = id.HasValue
            ? Sql(db,tx,selection+" AND j.Id=@p2"+order,from,to,id.Value)
            : Sql(db,tx,selection+order,from,to);
        using var r = command.ExecuteReader();
        var result = new List<Journal>();
        List<Entry>? entries = null;
        while (r.Read())
        {
            long currentId = r.GetInt64(0);
            if (entries is null || result[^1].Id != currentId)
            {
                entries = [];
                var data = JsonSerializer.Deserialize<Posting>(r.GetString(1))
                    ?? throw new InvalidDataException("The transaction details cannot be read.");
                result.Add(new(currentId, data, entries, r.GetBoolean(2), r.GetBoolean(3)));
            }
            entries.Add(new(r.IsDBNull(4) ? null : r.GetInt64(4), r.GetInt64(5), r.GetString(6), r.GetString(7),
                r.GetString(8), r.GetInt64(9)));
        }
        return result;
    }

    public void Verify() => Read(db =>
    {
        using var tx = db.BeginTransaction(deferred: true);
        if (Query(db, tx, "PRAGMA integrity_check", r => r.GetString(0)) is not ["ok"]
            || Scalar(db, tx, "SELECT COUNT(*) FROM pragma_foreign_key_check") > 0
            || Scalar(db, tx, """
                SELECT 1 FROM LedgerTransactions t WHERE Posted<>1
                    OR NOT EXISTS (SELECT 1 FROM LedgerEntries e WHERE e.TransactionId=t.Id)
                    OR EXISTS (SELECT 1 FROM LedgerEntries e WHERE e.TransactionId=t.Id AND e.Date<>t.Date)
                LIMIT 1
                """) != 0
            || Scalar(db, tx, "SELECT 1 FROM LedgerEntries GROUP BY TransactionId,Currency HAVING SUM(Amount)<>0 LIMIT 1") != 0
            || Scalar(db, tx, """
                SELECT 1 FROM CashCounts c JOIN CashCountItems i ON i.CountId=c.Id
                GROUP BY c.Id HAVING SUM(i.Value*i.Quantity)<>c.Actual LIMIT 1
                """) != 0)
            throw new InvalidDataException("Database or ledger integrity check failed.");
        tx.Commit();
        return true;
    });
}
