using System.Text.Json;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed class JournalIntegrityAuditTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("MoneyFlow-Audit-");
    static readonly DateTime Day = new(2026, 3, 1);
    public void Dispose() => root.Delete(true);

    void AssertRejected(Ledger ledger)
    {
        var before = File.ReadAllBytes(ledger.Path);
        var vault = new BackupVault(ledger.Path);
        var error = Assert.Throws<InvalidDataException>(ledger.Verify);
        Assert.DoesNotContain("fixture-private", error.ToString());
        Assert.Throws<InvalidDataException>(() => vault.Create(root.FullName, "synthetic archive only"));
        Assert.Empty(root.GetFiles("*.mfb*"));
        Assert.Empty(root.GetFiles(".snapshot-*"));
        Assert.Equal(before, File.ReadAllBytes(ledger.Path));
    }

    // All synthetic journals balance and reference valid accounts. Their
    // stored requests or lines disagree with their accounting meaning.
    [Theory]
    [InlineData("amount")]
    [InlineData("kind")]
    [InlineData("category")]
    [InlineData("date")]
    [InlineData("unreadable")]
    [InlineData("reversal")]
    [InlineData("refund")]
    public void CheckAndArchiveRejectInconsistentBalancedJournals(string example)
    {
        var ledger = new Ledger(Path.Combine(root.FullName,"sample.db"));
        var personal = ledger.CreateProfile("Personal",false);
        var cash = ledger.CreateAccount(new("Cash",AccountKind.Wallet,personal,Created:Day),10_000);
        var expense = ledger.Post(new(Kind.Expense,cash,500,Day,Category:"Food"));
        ledger.Verify();
        var kind = example switch { "reversal"=>Kind.Reversal, "refund"=>Kind.Refund, _=>Kind.Expense };
        var p = new Posting(kind,cash,500,Day,Category:"Food",Description:"fixture-private",
            OriginalId:kind==Kind.Expense?null:expense);
        var record = example switch
        {
            "amount" => p with { Amount=501 },
            "kind" => p with { Kind=Kind.Income },
            "date" => p with { Date=Day.AddDays(1) },
            _ => p
        };
        using (var db = ledger.Open())
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO LedgerTransactions(Id,Kind,AccountId,OriginalId,Plan,Amount,Date,Data)
                    VALUES(100,$kind,$cash,$original,'',500,$day,$data);
                INSERT INTO LedgerEntries(TransactionId,AccountId,ProfileId,Currency,Amount,Date,Bucket,Category)
                    VALUES(100,$cash,$owner,'LKR',$delta,$day,'Account','Food'),
                          (100,NULL,$owner,'LKR',-$delta,$day,'Expense',$category);
                UPDATE LedgerTransactions SET Posted=1 WHERE Id=100;
                """;
            cmd.Parameters.AddWithValue("$kind",kind.ToString());
            cmd.Parameters.AddWithValue("$cash",cash);
            cmd.Parameters.AddWithValue("$owner",personal);
            cmd.Parameters.AddWithValue("$original",(object?)p.OriginalId??DBNull.Value);
            cmd.Parameters.AddWithValue("$day",Day.Ticks);
            cmd.Parameters.AddWithValue("$data",example=="unreadable" ? "[]" : JsonSerializer.Serialize(record));
            cmd.Parameters.AddWithValue("$delta",kind==Kind.Expense?-500:500);
            cmd.Parameters.AddWithValue("$category",example is "category" or "reversal" or "refund" ? "Travel":"Food");
            cmd.ExecuteNonQuery();
        }
        AssertRejected(ledger);
    }

    [Theory]
    [InlineData("DELETE FROM ExchangeRates")]
    [InlineData("UPDATE ExchangeRates SET FromCurrency='EUR'")]
    [InlineData("UPDATE ExchangeRates SET ToCurrency='CAD'")]
    [InlineData("UPDATE ExchangeRates SET Rate='0.007'")]
    [InlineData("UPDATE ExchangeRates SET RoundingMinor='0'")]
    [InlineData("UPDATE ExchangeRates SET GainLossMinor=0")]
    public void ExchangeRecordMustMatchBothSidesAndTheStoredQuote(string damage)
    {
        var ledger = new Ledger(Path.Combine(root.FullName,"sample.db"));
        var personal = ledger.CreateProfile("Personal", false);
        var bank = ledger.CreateAccount(new("Bank",AccountKind.Current,personal,Created:Day),100_000);
        var usd = ledger.CreateAccount(new("USD",AccountKind.ForeignCurrency,personal,"USD",Created:Day));
        ledger.Post(new(Kind.Exchange,bank,10_050,Day,usd,Fee:25,Rate:0.01m,Received:102));
        ledger.Verify();
        using (var db = ledger.Open())
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = damage;
            cmd.ExecuteNonQuery();
        }
        AssertRejected(ledger);
    }
}
