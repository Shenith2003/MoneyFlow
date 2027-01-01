using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

// All records are synthetic. Receipt and count corruption fixtures are changed
// only after a known-good baseline, in a separate temporary database per case.
public sealed class StorageSecurityAuditTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("MoneyFlow-Storage-Audit-");
    static readonly DateTime Day = new(2025, 4, 10);
    const string Password = "audit fixture only";
    public void Dispose() => root.Delete(true);

    Ledger Fixture()
    {
        var ledger = new Ledger(Path.Combine(root.FullName, "workspace.db"));
        var owner = ledger.CreateProfile("Fixture", false);
        var wallet = ledger.CreateAccount(new("Wallet", AccountKind.Wallet, owner, Created: Day), 5_000);
        ledger.Post(new Posting(Kind.Expense, wallet, 1_000, Day)
            { NewReceipt = new("fixture.csv", "sample,10"u8.ToArray()) });
        ledger.Reconcile(new(wallet, 4_000, 4_000, Day, Items: [new(1_000, 4, false)]));
        ledger.Verify();
        return ledger;
    }

    static void SimulateDamage(Ledger ledger, string statement)
    {
        using var db = ledger.Open();
        using var command = db.CreateCommand();
        command.CommandText = statement;
        command.ExecuteNonQuery();
    }

    void AssertRejected(Ledger ledger)
    {
        var before = File.ReadAllBytes(ledger.Path);
        var vault = new BackupVault(ledger.Path);
        Assert.Throws<InvalidDataException>(() => vault.Create(root.FullName, Password));
        Assert.Throws<InvalidDataException>(ledger.Verify);
        Assert.Equal(before, File.ReadAllBytes(ledger.Path));
        Assert.Empty(root.GetFiles("*.mfb*"));
        Assert.Empty(root.GetFiles(".snapshot-*"));
    }

    [Theory]
    [InlineData("DELETE FROM JournalReceipts")]
    [InlineData("DELETE FROM CashCountItems")]
    [InlineData("UPDATE CashCountItems SET Value=500, Quantity=8")]
    [InlineData("DROP TRIGGER AccountOpening")]
    [InlineData("DROP TRIGGER NoAuditDelete")]
    [InlineData("INSERT INTO PlanningSchema VALUES (4)")]
    [InlineData("DELETE FROM PlanningSchema WHERE Version=3")]
    [InlineData("DELETE FROM PlanningSchema WHERE Version=2")]
    [InlineData("DROP TABLE BillAmounts")]
    [InlineData("DROP TABLE DebtContacts")]
    [InlineData("ALTER TABLE Plans DROP COLUMN Provider")]
    [InlineData("INSERT INTO JournalToolsSchema VALUES (2)")]
    public void InAppCheckAndBackupAgreeOnDamagedOrUnsupportedData(string statement)
    {
        var ledger = Fixture();
        SimulateDamage(ledger, statement);
        AssertRejected(ledger);
    }

    [Fact]
    public void DigestAloneIsInsufficientWhenAStoredReceiptCannotBeRead()
    {
        var ledger = Fixture();
        // Preserve valid content and its digest but use an unsupported file type.
        SimulateDamage(ledger, """
            INSERT INTO ReceiptFiles(Name,Content,Digest)
                SELECT 'unsupported.txt', Content, Digest FROM ReceiptFiles;
            INSERT INTO JournalReceipts(JournalId,FileId)
                SELECT JournalId, last_insert_rowid() FROM JournalReceipts;
            """);
        var expense = ledger.History().Single(j => j.Data.Kind == Kind.Expense);
        var file = ledger.Receipts(expense.Id).Single(r => r.Name == "unsupported.txt");
        Assert.Throws<InvalidOperationException>(() => ledger.ReadReceipt(expense.Id, file.Id));
        AssertRejected(ledger);
    }

    [Theory]
    [InlineData("UPDATE CashCounts SET AdjustmentId=NULL WHERE AdjustmentId IS NOT NULL")]
    [InlineData("UPDATE CashCounts SET AdjustmentId=(SELECT MIN(Id) FROM LedgerTransactions)")]
    [InlineData("DELETE FROM CountTransfers WHERE TransactionId=(SELECT MIN(TransactionId) FROM CountTransfers)")]
    [InlineData("UPDATE CountTransfers SET TransactionId=(SELECT MIN(Id) FROM LedgerTransactions) WHERE TransactionId=(SELECT MIN(TransactionId) FROM CountTransfers)")]
    [InlineData("UPDATE CashCounts SET Notes='Unexpected note'")]
    [InlineData("UPDATE CashCounts SET Date=Date+1")]
    public void FrozenRequestMustStillMatchAdjustmentAndDistributionHistory(string statement)
    {
        var ledger = Fixture();
        var wallet = Assert.Single(ledger.Accounts());
        var jar = ledger.CreateAccount(new("Jar", AccountKind.CoinJar, wallet.ProfileId, Created: Day), 4_500);
        var bank = ledger.CreateAccount(new("Bank", AccountKind.Savings, wallet.ProfileId, Created: Day));
        ledger.Reconcile(new(jar, 4_500, 4_000, Day, "Short by five", Approve: true, Open: true, Close: true,
            Distribute: [new(wallet.Id, 1_000), new(bank, 3_000)], Key: "count 2"));
        ledger.Verify();
        SimulateDamage(ledger, statement);
        AssertRejected(ledger);
    }

    [Fact]
    public void UnapprovedVarianceAndNoChangeDoNotRequireAdjustmentLinks()
    {
        var ledger = Fixture();
        var wallet = Assert.Single(ledger.Accounts());
        ledger.Reconcile(new(wallet.Id, 4_000, 3_000, Day.AddTicks(13), "Review later", Items: []));
        ledger.Reconcile(new(wallet.Id, 4_000, 4_000, Day.AddHours(1), Approve: true, Distribute: []));
        ledger.Verify();
        var vault = new BackupVault(ledger.Path);
        var archive = vault.Create(root.FullName, Password);
        Assert.Equal(2, vault.Verify(archive, Password));
        Assert.Equal(4_000, Assert.Single(ledger.Accounts()).Balance);
    }

    [Fact]
    public void FailedVerificationNeverAltersTheDatabaseOrItsWindowsKey()
    {
        var ledger = Fixture();
        var vault = new BackupVault(ledger.Path);
        var file = vault.Create(root.FullName, Password);
        var database = File.ReadAllBytes(ledger.Path);
        var keyFile = File.ReadAllBytes(ledger.Path + ".dpapi");
        var original = File.ReadAllBytes(file);
        string truncated = Path.Combine(root.FullName, "truncated.mfb");
        File.WriteAllBytes(truncated, original[..^1]);
        Assert.Throws<InvalidDataException>(() => vault.Verify(truncated, Password));
        Assert.Throws<InvalidDataException>(() => vault.Restore(truncated, Password, root.FullName));
        Assert.Equal(database, File.ReadAllBytes(ledger.Path));
        Assert.Equal(keyFile, File.ReadAllBytes(ledger.Path + ".dpapi"));
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.Equal(2, root.GetFiles("*.mfb*").Length);
        Assert.Empty(root.GetFiles(".snapshot-*"));
        Assert.Equal(2, vault.Verify(file, Password));
        new Ledger(ledger.Path).Verify();
    }
}
