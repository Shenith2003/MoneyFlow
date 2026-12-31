using System.Diagnostics;
using Microsoft.Data.Sqlite;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void BackdatedExpenseCannotCreateAnIntermediateOverdraft()
    {
        var wallet = Add(AccountKind.Wallet, 100);
        ledger.Post(new(Kind.Expense, wallet, 90, Day.AddDays(1)));
        ledger.Post(new(Kind.Income, wallet, 300, Day.AddDays(2)));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Expense, wallet, 20, Day)));
        Assert.Equal(310, Balance(wallet));
        ledger.Post(new(Kind.Expense, wallet, 10, Day));
        Assert.Equal(100, Balance(wallet, Start));
        Assert.Equal(90, Balance(wallet, Day));
        Assert.Equal(0, Balance(wallet, Day.AddDays(1)));
        Assert.Equal(300, Balance(wallet, Day.AddDays(2)));
        Assert.Empty(ledger.Accounts(Start.AddTicks(-1)));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Income, wallet, 1, Start.AddTicks(-1))));
    }

    [Fact]
    public void CorrectionReversesAndReplacesAtomicallyIncludingBackdatedActivity()
    {
        var bank = Add(AccountKind.Current);
        var initial = ledger.Post(new(Kind.Income, bank, 500, Day, Key: "initial"));
        ledger.Post(new(Kind.Expense, bank, 400, Day.AddHours(1)));
        var replacement = new Posting(Kind.Income, bank, 450, Day.AddMinutes(5), Key: "new");
        Assert.Throws<InvalidOperationException>(() => ledger.Correct(initial, replacement with { Amount = 399 }, "Typo"));
        Assert.Throws<InvalidOperationException>(() => ledger.Correct(initial, replacement with { Date = Day.AddDays(1) }, "Typo"));
        Assert.False(ReadJournal(initial).Reversed);
        Assert.Equal(2, ledger.History().Count);
        var id = ledger.Correct(initial, replacement, "Typo");
        Assert.Equal(id, ledger.Correct(initial, replacement, "Typo"));
        Assert.Equal(0, Balance(bank, Day));
        Assert.Equal(450, Balance(bank, replacement.Date));
        Assert.Equal(50, Balance(bank));
        Assert.Equal(4, ledger.History().Count);
        Assert.True(ReadJournal(initial).Reversed);
        Assert.Equal(450, Totals().Income);
    }

    [Fact]
    public void ArchiveAndMetadataEditsPreserveLedgerAndCannotChangeIdentity()
    {
        var wallet = Add(AccountKind.Wallet, 30_000);
        var original = ReadAccount(wallet);
        var changed = original with { Name = "පසුම්බිය", Notes = "Cash for travel", Balance = 999 };
        ledger.UpdateAccount(changed);
        Assert.Equal("පසුම්බිය", ReadAccount(wallet).Name);
        Assert.Equal(30_000, Balance(wallet));
        Assert.Throws<InvalidOperationException>(() => ledger.UpdateAccount(original with { Currency = "USD" }));
        Assert.Throws<InvalidOperationException>(() => ledger.UpdateAccount(original with { Kind = AccountKind.CreditCard }));
        ledger.UpdateAccount(changed with { Archived = true });
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Expense, wallet, 5, Day)));
        Assert.Equal(30_000, Totals().Net);
        Assert.Equal(0, Totals().Available);
        ledger.UpdateAccount(changed);
        Assert.Equal(30_000, Totals().Available);
        Assert.Single(ledger.History());
    }

    [Fact]
    public void InvalidPostingParametersOrPartialBatchCannotPost()
    {
        var wallet = Add(AccountKind.Wallet, 1_500);
        var jar = Add(AccountKind.CoinJar);
        var payment = new Posting(Kind.Transfer, wallet, 1_500, Day, jar, Key: "try-1");
        foreach (var bad in new[]
        {
            payment with { Amount = -1 }, payment with { Amount = 0 }, payment with { Fee = -1 },
            payment with { Fee = 1 }, payment with { OtherId = wallet }, payment with { OtherId = null },
            payment with { Key = "" }, payment with { Rate = 1 }, payment with { Status = "Draft" },
            new Posting(Kind.Opening, wallet, 100, Day), new Posting(Kind.Adjustment, wallet, 50, Day),
            new Posting(Kind.Valuation, wallet, -1, Day), new Posting(Kind.Completion, wallet, 1, Day),
            new Posting(Kind.Refund, wallet, 1, Day), new Posting(Kind.Reversal, wallet, 1, Day),
            new Posting(Kind.Expense, wallet, 1, Day, Fee: 30)
        }) Assert.Throws<InvalidOperationException>(() => ledger.Post(bad));
        Assert.Throws<InvalidOperationException>(() => ledger.PostBatch([payment, new(Kind.Expense, wallet, 1, Day)]));
        Assert.Single(ledger.History());
        Assert.Equal(1_500, Balance(wallet));
        Assert.Equal(0, Balance(jar));
        var ids = ledger.PostBatch([payment, payment]);
        Assert.Equal(ids[0], ids[1]);
        Assert.Equal(1_500, Balance(jar));
        Assert.Equal(0, Balance(wallet));
    }

    [Fact]
    public void ValuationAndAdjustmentsRequireAuditReasonsAndNeverPretendToBeRevenue()
    {
        var gold = Add(AccountKind.Gold, 100_000);
        ledger.Post(new(Kind.Valuation, gold, 10_000, Day, Notes: "Dealer estimate"));
        ledger.Post(new(Kind.Adjustment, gold, -500, Day.AddDays(1), Description: "Amount corrected"));
        Assert.Equal(100_000, Balance(gold, Start));
        Assert.Equal(110_000, Balance(gold, Day));
        Assert.Equal(109_500, Balance(gold));
        Assert.Equal(0, Totals().Income);
        Assert.Equal(0, Totals().Expenses);
        using var db = ledger.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT count(*) FROM AuditLogs WHERE Action IN ('Valuation','Adjustment')";
        Assert.Equal(2L, command.ExecuteScalar());
    }

    [Fact]
    public void SplitAcrossProfilesAndPartialRefundStayWithThePayingProfile()
    {
        var work = ledger.CreateProfile("Work", true);
        var personal = Add(AccountKind.Wallet, 300);
        var business = Add(AccountKind.BusinessCash, 500, owner: work);
        var id = ledger.Post(new(Kind.Split, personal, 250, Day,
            Payments: [new(personal, 100), new(business, 150)], Categories: [new("Food", 150), new("Travel", 100)]));
        Assert.Equal(100, Totals(profile).Expenses);
        Assert.Equal(150, Totals(work).Expenses);
        Assert.Equal(100, Summary.Calculate(new(profile, "LKR", personal), ledger.Accounts(), ledger.History()).Expenses);
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Refund, personal, 150, Day, OriginalId: id)));
        ledger.Post(new(Kind.Refund, business, 150, Day, OriginalId: id));
        Assert.Equal(100, Totals(profile).Expenses);
        Assert.Equal(0, Totals(work).Expenses);
        Assert.Equal(100, Totals().Expenses);
    }

    [Fact]
    public void SettingsAndUnicodeJournalDetailsPersistWithoutChangingWallTime()
    {
        var account = Add(AccountKind.Current);
        var date = DateTime.SpecifyKind(Day.AddHours(12).AddTicks(17), DateTimeKind.Local);
        ledger.Set("language", "සිංහල");
        ledger.Set("theme", "Light");
        ledger.Set("theme", "Dark");
        var id = ledger.Post(new(Kind.Income, account, 1_001, date, Description: "වැටුප", Key: "salary"));
        var reopened = new Ledger(path);
        Assert.Equal("සිංහල", reopened.Get("language"));
        Assert.Equal("Dark", reopened.Get("theme"));
        Assert.Equal("default", reopened.Get("missing", "default"));
        var item = Assert.Single(reopened.History(date, date));
        Assert.Equal(id, item.Id);
        Assert.Equal("වැටුප", item.Data.Description);
        Assert.Equal(date.Ticks, item.Data.Date.Ticks);
        Assert.Equal(DateTimeKind.Unspecified, item.Data.Date.Kind);
        Assert.Equal(id, reopened.Post(item.Data));
        Assert.Equal(1_001, Assert.Single(reopened.Accounts()).Balance);
        Assert.Empty(reopened.History(to: date.AddTicks(-1)));
    }

    [Fact]
    public void MigrationIsIdempotentAndRejectsFutureVersionsAndUnrelatedDatabases()
    {
        _ = new Ledger(path);
        Assert.Single(new Ledger(path).Profiles());
        var other = path + ".other";
        try
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = other, Pooling = false }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "CREATE TABLE Unrelated (Id INTEGER PRIMARY KEY); INSERT INTO Unrelated DEFAULT VALUES;";
            command.ExecuteNonQuery();
            Assert.Throws<InvalidDataException>(() => new Ledger(other));
            command.CommandText = "PRAGMA user_version=999";
            command.ExecuteNonQuery();
            Assert.Throws<InvalidDataException>(() => new Ledger(other));
            command.CommandText = "SELECT COUNT(*) FROM Unrelated";
            Assert.Equal(1L, command.ExecuteScalar());
        }
        finally { File.Delete(other); }
    }

    [Fact]
    public void SqliteRejectsUnbalancedJournalsAndChangesToPostedRows()
    {
        var account = Add(AccountKind.Wallet, 1_000);
        using (var db = ledger.Open())
        {
            using var command = db.CreateCommand();
            foreach (var sql in new[]
            {
                "UPDATE LedgerEntries SET Amount=9", "DELETE FROM LedgerEntries", "UPDATE LedgerTransactions SET Posted=0",
                "DELETE FROM LedgerTransactions", "DELETE FROM AuditLogs", "UPDATE AuditLogs SET Action='Other'",
                "INSERT OR REPLACE INTO LedgerEntries SELECT * FROM LedgerEntries",
                "UPDATE Accounts SET Currency='USD'"
            })
            {
                command.CommandText = sql;
                Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
            }
            using var tx = db.BeginTransaction();
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO LedgerTransactions(Id,Kind,AccountId,Plan,Amount,Date,Data)
                VALUES(99,'Income',1,'',50,100,'{}');
                INSERT INTO LedgerEntries(TransactionId,AccountId,ProfileId,Currency,Amount,Date,Bucket,Category)
                VALUES(99,1,1,'LKR',50,100,'Account','');
                """;
            command.ExecuteNonQuery();
            command.CommandText = "UPDATE LedgerTransactions SET Posted=1 WHERE Id=99";
            Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
            // Disposing an uncommitted transaction simulates a failed write.
        }
        Assert.Single(new Ledger(path).History());
        Assert.Equal(1_000, Balance(account));
    }

    [Fact]
    public void TenThousandJournalBatchBalancesAndRoundTrips()
    {
        const int count = 10_000;
        var wallet = Add(AccountKind.Wallet);
        var rows = Enumerable.Range(0, count).Select(i => new Posting(i % 2 == 0 ? Kind.Income : Kind.Expense,
            wallet, i % 2 == 0 ? 200 : 100, Start.AddMinutes(i), Description: "Test transaction", Key: $"batch-{i}")).ToArray();
        var timer = Stopwatch.StartNew();
        var ids = ledger.PostBatch(rows);
        var insert = timer.Elapsed;
        timer.Restart();
        var reopened = new Ledger(path);
        var journals = reopened.History();
        var fullRead = timer.Elapsed;
        timer.Restart();
        var slice = reopened.History(Start.AddMinutes(501), Start.AddMinutes(600));
        var shortRead = timer.Elapsed;
        timer.Restart();
        var balance = reopened.Accounts().Single().Balance;
        var totals = timer.Elapsed;
        timer.Restart();
        reopened.Verify();
        var check = timer.Elapsed;
        output.WriteLine($"10k batch {insert.TotalMilliseconds:F1} ms, reopen and read all {fullRead.TotalMilliseconds:F1} ms, " +
            $"100-row period {shortRead.TotalMilliseconds:F1} ms, accounts {totals.TotalMilliseconds:F1} ms, " +
            $"verify {check.TotalMilliseconds:F1} ms, file {new FileInfo(path).Length} bytes.");
        Assert.Equal(count, ids.Distinct().Count());
        Assert.Equal(count, journals.Count);
        Assert.Equal(100, slice.Count);
        Assert.Equal(500_000, balance);
        Assert.All(journals, j => Assert.True(Rules.Balanced(j.Entries)));
    }
}
