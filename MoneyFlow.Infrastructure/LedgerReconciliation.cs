using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using System.Text.Json;
using static MoneyFlow.Domain.Rules;

namespace MoneyFlow.Infrastructure;

public sealed partial class Ledger
{
    public long Reconcile(Reconciliation request) => Write((db, tx) =>
    {
        var data = JsonSerializer.Serialize(request with { Date = DateTime.SpecifyKind(request.Date, DateTimeKind.Unspecified) });
        if (request.Key is not null)
        {
            Require(!string.IsNullOrWhiteSpace(request.Key), "Supply a nonempty submission key.");
            var previous = Query(db, tx, "SELECT Id,Request FROM CashCounts WHERE Key=@p0",
                r => (Id: r.GetInt64(0), Request: r.GetString(1)), request.Key).SingleOrDefault();
            if (previous.Id > 0)
            {
                Require(previous.Request == data, "This submission key belongs to another count.");
                return previous.Id;
            }
        }
        var a = FindAccount(db, tx, request.AccountId);
        var date = request.Date;
        CheckAccess(a, date);
        Require(a.Kind != AccountKind.InTransit, "Complete or reverse pending transfers to clear funds in transit.");
        Require(a.Liability || request.Actual >= 0, "Actual cash or assets cannot be negative.");
        Require(!IsDebt(a) || request.Actual <= 0, "Use a negative amount for an outstanding debt.");
        Require(a.Physical || !request.Open, "Only physical savings containers can be opened.");
        Require(!a.Sealed || request.Open, "Open the sealed container before verifying the cash.");
        var items = request.Items ?? [];
        var allocations = request.Distribute ?? [];
        Require(items.Count == 0 || Count(items) == request.Actual, "The denomination total must equal the counted amount.");
        Require(allocations.All(x => x.Amount > 0 && x.AccountId != a.Id) &&
            allocations.DistinctBy(x => x.AccountId).Count() == allocations.Count,
            "Choose separate destination accounts and a positive amount for each.");
        Require(request.Open || !request.Close && allocations.Count == 0, "Open the container before distributing its balance.");
        var total = allocations.Sum(x => x.Amount);
        Require(allocations.Count == 0 || total <= request.Actual, "Do not allocate more than the physical count.");
        Require(!request.Close || total == request.Actual, "Allocate all cash before closing the container.");
        var expected = BalanceAt(db, tx, a.Id, date);
        Require(request.Expected == expected, "The recorded balance changed. Review the count again.");
        var difference = checked(request.Actual - expected);
        if (difference != 0)
        {
            Require(!request.Open || request.Approve, "Resolve the discrepancy before opening or distributing cash.");
            Require(!request.Approve || !string.IsNullOrWhiteSpace(request.Notes), "Give a reason for the adjustment.");
        }

        if (request.Open)
        {
            CheckNoPending(db, tx, a.Id);
            Require(Scalar(db, tx, "SELECT 1 FROM LedgerEntries WHERE AccountId=@p0 AND Date>@p1 LIMIT 1",
                a.Id, date) == 0, "Open the container on or after its last recorded movement.");
            Run(db, tx, "UPDATE SavingsContainers SET Sealed=0,OpenedAt=@p0 WHERE AccountId=@p1", date, a.Id);
            Audit(db, tx, "Open", "Account", a.Id);
        }

        var session = new PostingSession(db, tx);
        long? adjustment = null;
        if (request.Approve && difference != 0)
            adjustment = session.Post(new(Kind.Adjustment, a.Id, difference, date,
                Description: "Balance reconciliation", Notes: request.Notes));
        var id = Scalar(db, tx, """
            INSERT INTO CashCounts(Id,AccountId,Expected,Actual,Date,Notes,AdjustmentId,Key,Request)
            VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8) RETURNING Id
            """, NextEntityId(db,tx,"CashCount"), a.Id, expected, request.Actual, date, request.Notes, adjustment, request.Key, data);
        foreach (var item in items)
            Run(db, tx, "INSERT INTO CashCountItems(CountId,Value,Quantity,Coin) VALUES(@p0,@p1,@p2,@p3)",
                id, item.Value, item.Quantity, item.Coin);
        foreach (var allocation in allocations)
        {
            var journal = session.Post(new(Kind.SavingsWithdrawal, a.Id, allocation.Amount, date, allocation.AccountId,
                Description: "Container distribution", Notes: request.Notes));
            Run(db, tx, "INSERT INTO CountTransfers(CountId,TransactionId) VALUES(@p0,@p1)", id, journal);
        }
        session.Validate();
        if (request.Close)
        {
            Require(BalanceAt(db, tx, a.Id, date) == 0, "Withdraw the remaining balance before closing.");
            Run(db, tx, "UPDATE Accounts SET Closed=1 WHERE Id=@p0", a.Id);
            Run(db, tx, "UPDATE SavingsContainers SET ClosedAt=@p0 WHERE AccountId=@p1", date, a.Id);
            Audit(db, tx, "Close", "Account", a.Id);
        }
        Audit(db, tx, "Count", "CashCount", id);
        return id;
    });

    public void DeleteCount(CashCount expected) => ChangeCount(expected,null,"",[]);

    public void EditCount(CashCount expected,long actual,string notes,IReadOnlyList<CountItem> items)
        => ChangeCount(expected,actual,notes,items);

    void ChangeCount(CashCount expected,long? actual,string notes,IReadOnlyList<CountItem> items) => Write((db,tx) =>
    {
        var json=Query(db,tx,"""
            SELECT Request FROM CashCounts c WHERE Id=@p0 AND AccountId=@p1 AND AdjustmentId IS NULL
            AND NOT EXISTS(SELECT 1 FROM CountTransfers WHERE CountId=c.Id)
            """,r=>r.GetString(0),expected.Id,expected.AccountId).SingleOrDefault();
        var request=json==null?null:JsonSerializer.Deserialize<Reconciliation>(json);
        Require(request!=null && !request.Open && !request.Close && !(request.Distribute?.Any()??false),
            "This count is missing or linked to a posting or container opening. Record a new count instead.");
        Require(request!.AccountId==expected.AccountId && request.Actual==expected.Actual && request.Date==expected.Date &&
                request.Notes==expected.Notes && request.Expected==expected.Expected && expected.AdjustmentId==null &&
                (request.Items??[]).SequenceEqual(expected.Items),"This count has changed. Refresh and try again.");
        Run(db,tx,"DELETE FROM CashCountItems WHERE CountId=@p0",expected.Id);
        if(actual is long value)
        {
            var account=FindAccount(db,tx,expected.AccountId);
            Require(account.Liability || value>=0,"Actual cash or assets cannot be negative.");
            Require(!IsDebt(account) || value<=0,"Use a negative amount for an outstanding debt.");
            Require(items.Count==0 || Count(items)==value,"The denomination total must equal the counted amount.");
            var next=request with{Actual=value,Notes=notes,Items=items,Approve=false};
            Run(db,tx,"UPDATE CashCounts SET Actual=@p0,Notes=@p1,Request=@p2 WHERE Id=@p3",
                value,notes,JsonSerializer.Serialize(next),expected.Id);
            foreach(var item in items)
                Run(db,tx,"INSERT INTO CashCountItems(CountId,Value,Quantity,Coin) VALUES(@p0,@p1,@p2,@p3)",
                    expected.Id,item.Value,item.Quantity,item.Coin);
        }
        else Run(db,tx,"DELETE FROM CashCounts WHERE Id=@p0",expected.Id);
        Audit(db,tx,actual==null?"Delete":"Edit","CashCount",expected.Id);
        return true;
    });

    public IReadOnlyList<CashCount> Counts(long accountId) => Read(db =>
    {
        using var command = Sql(db, null, """
            SELECT c.Id,c.Expected,c.Actual,c.Date,c.Notes,c.AdjustmentId,i.Value,i.Quantity,i.Coin,
                   COALESCE(json_extract(c.Request,'$.Open'),0)
            FROM CashCounts c LEFT JOIN CashCountItems i ON i.CountId=c.Id
            WHERE c.AccountId=@p0 ORDER BY c.Date DESC,c.Id DESC,i.Id
            """, accountId);
        using var reader = command.ExecuteReader();
        var result = new List<CashCount>();
        List<CountItem>? items = null;
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            if (items is null || result[^1].Id != id)
            {
                items = [];
                result.Add(new(id, accountId, reader.GetInt64(1), reader.GetInt64(2), new(reader.GetInt64(3)),
                    reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetInt64(5), items,reader.GetBoolean(9)));
            }
            if (!reader.IsDBNull(6)) items.Add(new(reader.GetInt64(6), reader.GetInt32(7), reader.GetBoolean(8)));
        }
        return result;
    });
}
