using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed class ReleaseRecoveryTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("MoneyFlow-Recovery-");
    static readonly DateTime Day = new(2025, 5, 20);
    const string Password = "recovery fixture only";

    public void Dispose() => root.Delete(true);

    Ledger Workspace(string name) => new(Path.Combine(root.FullName, name, "moneyflow.db"));
    string Archives => Path.Combine(root.FullName, "archives");

    void AssertClean()
    {
        Assert.Empty(root.EnumerateFiles(".snapshot-*", SearchOption.AllDirectories));
        Assert.Empty(root.EnumerateFiles("*.partial", SearchOption.AllDirectories));
    }

    [Fact]
    public void PortableRestoreRecoversIndependentProfilesReceiptsAndThePreRestoreWorkspace()
    {
        var source = Workspace("Source");
        long home = source.CreateProfile("ගෙදර", false);
        long business = source.CreateProfile("Studio", true);
        long cash = source.CreateAccount(new Account("Cash", AccountKind.Wallet, home, Created: Day), 25_000);
        long till = source.CreateAccount(new Account("Cash", AccountKind.BusinessCash, business, Created: Day), 45_000);
        source.SetShares(cash, new Dictionary<long, int> { [business] = 1500 });
        source.SaveCategories(home, [new(home, "Home", "Supplies")]);
        source.SaveContact(new(business, "Fixture supplier", "Supplier", "Test contact"));
        var image = new byte[2 * 1024 * 1024 + 13];
        new Random(107).NextBytes(image);
        var household = source.Post(new Posting(Kind.Expense, cash, 300, Day, Category: "Home / Supplies")
            { NewReceipt = new("receipt.pdf", image) });
        var work = source.Post(new Posting(Kind.Expense, till, 400, Day)
            { NewReceipt = new("receipt.pdf", [1, 3, 5]) });
        source.RemoveJournal(work, "Confirm after restore");
        // Total-only reconciliations remain valid with either a null or an empty list.
        source.Reconcile(new(cash, 24_700, 24_700, Day));
        source.Reconcile(new(till, 45_000, 45_000, Day, Items: []));
        string archive = new BackupVault(source.Path).Create(Archives, Password, automatic: true);
        int expected = source.History().Count;
        // Simulate losing access to the original installation after off-site backup.
        var offline = Path.Combine(root.FullName, "Offline");
        Directory.Move(Path.GetDirectoryName(source.Path)!, offline);

        var target = Workspace("Replacement");
        long previous = target.CreateProfile("Previous", false);
        long previousAccount = target.CreateAccount(new Account("Cash", AccountKind.Wallet, previous, Created: Day), 500);
        long previousSpend = target.Post(new Posting(Kind.Expense, previousAccount, 200, Day)
            { NewReceipt = new("original.csv", "old,200"u8.ToArray()) });
        var vault = new BackupVault(target.Path);
        Assert.Equal(expected, vault.Verify(archive, Password));
        string safety = vault.Restore(archive, Password, Archives);
        var recovered = Workspace("Replacement");
        recovered.Verify();
        Assert.Equal(2, recovered.Profiles().Count);
        Assert.Equal("ගෙදර", recovered.Profiles().Single(p => !p.Business).Name);
        Assert.Equal("Studio", recovered.Profiles().Single(p => p.Business).Name);
        Assert.Equal(24_700, recovered.Accounts().Single(a => a.Id == cash).Balance);
        Assert.Equal(45_000, recovered.Accounts().Single(a => a.Id == till).Balance);
        Assert.Empty(Assert.Single(recovered.Counts(cash)).Items);
        Assert.Empty(Assert.Single(recovered.Counts(till)).Items);
        Assert.Equal(1500, recovered.Shares(cash)[business]);
        Assert.Equal("Home / Supplies", Assert.Single(recovered.Categories(home)).Label);
        Assert.Equal("Fixture supplier", Assert.Single(recovered.Contacts(business)).Name);
        Assert.Empty(recovered.Contacts(home));
        var personalFile = Assert.Single(recovered.Receipts(household));
        Assert.Equal(image, recovered.ReadReceipt(household, personalFile.Id).Content);
        Assert.Equal(work, Assert.Single(recovered.Removed()).Id);
        long repost = recovered.RestoreJournal(work);
        var workFile = Assert.Single(recovered.Receipts(repost));
        Assert.Equal(new byte[] { 1, 3, 5 }, recovered.ReadReceipt(repost, workFile.Id).Content);
        Assert.Equal(44_600, recovered.Accounts().Single(a => a.Id == till).Balance);

        Assert.Equal(2, vault.Verify(safety, Password));
        var redo = vault.Restore(safety, Password, Archives);
        var original = Workspace("Replacement");
        original.Verify();
        Assert.Equal("Previous", Assert.Single(original.Profiles()).Name);
        Assert.Equal(300, Assert.Single(original.Accounts()).Balance);
        var saved = Assert.Single(original.Receipts(previousSpend));
        Assert.Equal("old,200"u8.ToArray(), original.ReadReceipt(previousSpend, saved.Id).Content);
        Assert.Equal(expected + 1, vault.Verify(redo, Password));
        AssertClean();
    }

    [Fact]
    public void UnavailableSafetyDestinationLeavesAllCurrentDataAndIncomingArchiveIntact()
    {
        var ledger = Workspace("Active");
        long owner = ledger.CreateProfile("Personal", false);
        long wallet = ledger.CreateAccount(new Account("Cash", AccountKind.Wallet, owner, Created: Day), 5000);
        var vault = new BackupVault(ledger.Path);
        string archive = vault.Create(Archives, Password);
        long latest = ledger.Post(new Posting(Kind.Expense, wallet, 350, Day)
            { NewReceipt = new("recent.csv", "recent,350"u8.ToArray()) });
        var before = File.ReadAllBytes(ledger.Path);
        var archiveBefore = File.ReadAllBytes(archive);
        // A regular file in place of the configured folder reliably fails on Windows.
        string unavailable = Path.Combine(root.FullName, "unavailable");
        File.WriteAllText(unavailable, "Existing file");
        Assert.ThrowsAny<IOException>(() => vault.Restore(archive, Password, unavailable));
        Assert.Equal(before, File.ReadAllBytes(ledger.Path));
        Assert.Equal(archiveBefore, File.ReadAllBytes(archive));
        Assert.Equal("Existing file", File.ReadAllText(unavailable));
        var reopened = Workspace("Active");
        reopened.Verify();
        Assert.Equal(4650, Assert.Single(reopened.Accounts()).Balance);
        Assert.Single(reopened.Receipts(latest));
        Assert.Equal(1, vault.Verify(archive, Password));
        Assert.Single(Directory.GetFiles(Archives, "*.mfb"));
        AssertClean();
    }

    [Fact]
    public void AFailedIntegrityCheckOnTheSafetyCopyStopsReplacement()
    {
        var ledger = Workspace("Active");
        var vault = new BackupVault(ledger.Path);
        long profile = ledger.CreateProfile("Before", false);
        long wallet = ledger.CreateAccount(new Account("Cash", AccountKind.Wallet, profile, Created: Day), 4000);
        string incoming = vault.Create(Archives, Password);
        ledger.Reconcile(new(wallet, 4000, 4000, Day, Items: [new(1000, 4, false)]));
        ledger.Set("pending-review", "Preserve newer work");
        using (var db = ledger.Open())
        using (var sql = db.CreateCommand())
        {
            sql.CommandText = "DELETE FROM CashCountItems";
            Assert.Equal(1, sql.ExecuteNonQuery());
        }
        byte[] before = File.ReadAllBytes(ledger.Path);
        Assert.Throws<InvalidDataException>(() => vault.Restore(incoming, Password, Archives));
        Assert.Equal(before, File.ReadAllBytes(ledger.Path));
        Assert.Equal("Preserve newer work", ledger.Get("pending-review"));
        Assert.Single(ledger.Counts(wallet));
        Assert.Single(Directory.GetFiles(Archives, "*.mfb"));
        AssertClean();
    }

    [Theory]
    [InlineData(".dpapi")]
    [InlineData("-journal")]
    [InlineData("-wal")]
    [InlineData("-shm")]
    public void MissingDatabaseWithRecoveryFilesNeverBecomesAnEmptyWorkspace(string suffix)
    {
        string path = Path.Combine(root.FullName, "missing.db");
        File.WriteAllText(path + suffix, "Preserve this recovery file");
        Assert.Throws<InvalidDataException>(() => new Ledger(path));
        Assert.False(File.Exists(path));
        Assert.Equal("Preserve this recovery file", File.ReadAllText(path + suffix));
        Assert.Single(root.GetFiles());
    }

    [Theory]
    [InlineData("DROP TRIGGER AccountOpening")]
    [InlineData("DROP TRIGGER AccountIdentity")]
    [InlineData("DELETE FROM JournalReceipts")]
    [InlineData("DELETE FROM CashCountItems")]
    [InlineData("UPDATE CashCountItems SET Value=500, Quantity=8")]
    [InlineData("UPDATE CashCounts SET Actual=5000")]
    public void IncompleteFinancialRecordsCannotBePublishedAsSuccessfulBackups(string failure)
    {
        var ledger = Workspace("Incomplete");
        long owner = ledger.CreateProfile("Personal", false);
        long wallet = ledger.CreateAccount(new Account("Cash", AccountKind.Wallet, owner, Created: Day), 5000);
        ledger.Post(new Posting(Kind.Expense, wallet, 1000, Day) { NewReceipt = new("sale.csv", [1, 2, 3]) });
        ledger.Reconcile(new(wallet, 4000, 4000, Day, Items: [new(1000, 4, false)]));
        using (var db = ledger.Open())
        using (var sql = db.CreateCommand())
        {
            sql.CommandText = failure;
            sql.ExecuteNonQuery();
        }
        var before = File.ReadAllBytes(ledger.Path);
        var vault = new BackupVault(ledger.Path);
        Assert.Throws<InvalidDataException>(() => vault.Create(Archives, Password, automatic: true));
        Assert.Equal(before, File.ReadAllBytes(ledger.Path));
        Assert.Empty(Directory.GetFiles(Archives, "*.mfb"));
        AssertClean();
    }
}
