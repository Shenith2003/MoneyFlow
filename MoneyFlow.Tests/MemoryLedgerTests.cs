using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using System.Security.Cryptography;

namespace MoneyFlow.Tests;

public sealed class MemoryLedgerTests
{
    static readonly DateTime Day = new(2025, 5, 1);

    [Fact]
    public void CloudReportsUsePrivateReadOnlyCopiesAndNoDiskFiles()
    {
        using var first = Ledger.CreateMemory();
        using var second = Ledger.CreateMemory();
        first.CreateProfile("First", false);
        second.CreateProfile("Second", true);
        Assert.True(first.IsMemory);
        Assert.Equal("First", Assert.Single(first.Profiles()).Name);
        Assert.Equal("Second", Assert.Single(second.Profiles()).Name);
        using var view = first.Open();
        using var command = view.CreateCommand();
        command.CommandText = "SELECT file FROM pragma_database_list WHERE name='main'";
        Assert.Equal("", command.ExecuteScalar());
        command.CommandText = "PRAGMA journal_mode";
        Assert.Equal("memory", command.ExecuteScalar());
        command.CommandText = "PRAGMA temp_store";
        Assert.Equal(2L, command.ExecuteScalar());
        command.CommandText = "PRAGMA trusted_schema";
        Assert.Equal(0L, command.ExecuteScalar());
        command.CommandText = "PRAGMA foreign_keys";
        Assert.Equal(1L, command.ExecuteScalar());
        command.CommandText = "DELETE FROM Profiles";
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.Profiles());
        Assert.Throws<ObjectDisposedException>(() => first.CreateProfile("Late", false));
        Assert.Equal("Second", Assert.Single(second.Profiles()).Name);
    }

    [Fact]
    public void FailedTransferIsInvisibleAndRetriedKeyPublishesOnce()
    {
        using var db = Ledger.CreateMemory();
        var owner = db.CreateProfile("Example", false);
        var bank = db.CreateAccount(new("Bank",AccountKind.Current,owner,Created:Day),100_000);
        var cash = db.CreateAccount(new("Cash",AccountKind.Wallet,owner,Created:Day));
        var transfer = new Posting(Kind.AtmWithdrawal, bank, 10_050, Day, cash, Fee:25, Key:"transfer");
        var original = db.ExportImage();
        byte[]? borrowed = null;
        db.CommitCloud = image =>
        {
            borrowed = image;
            using var preview = Ledger.CreateMemory(image);
            Assert.Equal(89_925, preview.Accounts().Single(a=>a.Id==bank).Balance);
            Assert.Equal(10_050, preview.Accounts().Single(a=>a.Id==cash).Balance);
            Assert.Single(db.History());
            throw new IOException("offline");
        };
        Assert.Throws<IOException>(() => db.Post(transfer));
        Assert.NotNull(borrowed);
        Assert.True(borrowed.AsSpan().IndexOfAnyExcept((byte)0) == -1);
        Assert.Equal(original, db.ExportImage());
        int saves = 0;
        db.CommitCloud = image =>
        {
            saves++;
            using var reloaded = Ledger.CreateMemory(image);
            reloaded.Verify();
        };
        long id = db.Post(transfer);
        Assert.Equal(id, db.Post(transfer));
        Assert.Equal(1,saves);
        Assert.Equal(2,db.History().Count);
        Assert.Throws<InvalidOperationException>(() => db.PostBatch([
            new(Kind.Income,bank,500,Day),new(Kind.Expense,cash,0,Day)]));
        Assert.Equal(1,saves);
        Assert.Equal(89_925,db.Accounts().Single(a=>a.Id==bank).Balance);
    }

    [Fact]
    public async Task ReadersSeeConfirmedBooksWhileWritersPublishInSequence()
    {
        using var db = Ledger.CreateMemory();
        var owner = db.CreateProfile("Example",false);
        var bank = db.CreateAccount(new("Bank",AccountKind.Current,owner,Created:Day),100_000);
        var revisions = new List<long>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        db.CommitCloud = image =>
        {
            using var revision = Ledger.CreateMemory(image);
            revisions.Add(Assert.Single(revision.Accounts()).Balance);
            if (revisions.Count == 1)
            {
                started.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
            }
        };
        var first = Task.Run(() => db.Post(new(Kind.Expense,bank,1_251,Day)));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = Task.Run(() => db.Post(new(Kind.Income,bank,401,Day)));
        try { Assert.Equal(100_000,Assert.Single(db.Snapshot(Day,Day).Accounts).Balance); }
        finally { release.Set(); }
        await Task.WhenAll(first,second);
        Assert.Equal(new long[]{98_749,99_150},revisions);
        Assert.Equal(99_150,Assert.Single(db.Accounts()).Balance);
    }

    [Fact]
    public void LocalSnapshotMigratesReceiptsSettingsAndDiscountsWithoutChangingTheOriginal()
    {
        var root = Directory.CreateTempSubdirectory("MoneyFlow-Memory-Test-");
        try
        {
            var path = Path.Combine(root.FullName,"sample.db");
            using var local = new Ledger(path);
            Assert.False(local.IsMemory);
            Assert.Throws<InvalidOperationException>(() => local.CommitCloud = _ => { });
            var owner = local.CreateProfile("Synthetic",false);
            var bank = local.CreateAccount(new("Bank",AccountKind.Current,owner,Created:Day),1_000_000);
            local.Set("language","si");
            var plans = new Planner(local);
            var id = plans.Add(new(PlanType.Bill,"Router",owner,"LKR",new(Day,540_100,Cycle.Monthly),[]));
            var payment = plans.Pay(id,Day,bank,402_500,Day,"invoice",discount:137_600);
            var receipt = local.Attach(payment,new("receipt.csv","sample,4025"u8.ToArray()));
            var original = File.ReadAllBytes(path);
            var key = File.ReadAllBytes(path+".dpapi");
            byte[] image = local.ExportImage();
            using var cloud = Ledger.CreateMemory(image);
            CryptographicOperations.ZeroMemory(image);
            Assert.Equal("si",cloud.Get("language"));
            Assert.Equal("sample,4025"u8.ToArray(),cloud.ReadReceipt(payment,receipt).Content);
            Assert.Equal(137_600,Assert.Single(new Planner(cloud).Payments()).Discount);
            Assert.Equal(597_500,Assert.Single(cloud.Accounts()).Balance);
            cloud.Post(new(Kind.Expense,bank,25,Day));
            using var restored = Ledger.CreateMemory(cloud.ExportImage());
            restored.Verify();
            Assert.Equal(597_475,Assert.Single(restored.Accounts()).Balance);
            Assert.Equal(597_500,Assert.Single(local.Accounts()).Balance);
            Assert.Equal(original,File.ReadAllBytes(path));
            Assert.Equal(key,File.ReadAllBytes(path+".dpapi"));
            Assert.Equal(2,root.GetFiles().Length);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void InvalidWorkspaceIsNeverSilentlyReplacedWithAnEmptyLedger()
    {
        using var db = Ledger.CreateMemory();
        var image = db.ExportImage();
        Assert.Throws<InvalidDataException>(() => Ledger.CreateMemory([]));
        Assert.Throws<InvalidDataException>(() => Ledger.CreateMemory(image[..^512]));
        Assert.Throws<InvalidDataException>(() => Ledger.CreateMemory([..image, ..new byte[512]]));
        image[68] ^= 1;
        Assert.Throws<InvalidDataException>(() => Ledger.CreateMemory(image));
    }
}
