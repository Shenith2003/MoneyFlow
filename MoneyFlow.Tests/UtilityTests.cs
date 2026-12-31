using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using System.Security.Cryptography;

namespace MoneyFlow.Tests;

public sealed class UtilityTests : IDisposable
{
    const string Pass = "portable_test_phrase";
    static readonly DateTime Start = new(2025, 1, 1);
    readonly string folder = Directory.CreateTempSubdirectory("MoneyFlow-utility-").FullName;
    readonly Ledger ledger;
    readonly long wallet, profile, pig;

    public UtilityTests()
    {
        ledger = new Ledger(Path.Combine(folder, "test.db"));
        profile = ledger.CreateProfile("Personal", false);
        wallet = ledger.CreateAccount(new Account("Wallet", AccountKind.Wallet, profile, Created: Start), 500_000);
        pig = ledger.CreateAccount(new Account("Computer", AccountKind.PiggyBank, profile, Created: Start, Target: 12_000));
    }

    [Fact]
    public void FutureStatementRowsNeverBecomeDraftPostings()
    {
        var sheet = new StatementSheet(["Date","Payee","Amount"],
            [[DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"),"Unsettled","1200"]],false);
        var account=ledger.Accounts().Single(a=>a.Id==wallet);
        var result=Assert.Single(new StatementImporter(ledger).Preview(sheet,account,new(0,1,2)));
        Assert.Null(result.Draft);
        Assert.Equal("Future date",result.Status);
        Assert.Single(ledger.History());
    }

    [Fact]
    public void EncryptedSnapshotAndSafetyCopyRestoreFinancialAndPhysicalHistory()
    {
        ledger.Post(new Posting(Kind.Transfer, wallet, 11_000, Start.AddDays(1), pig));
        ledger.Reconcile(new Reconciliation(pig, 11_000, 11_000, Start.AddDays(2),
            Items: [new CountItem(10_000, 1, false), new CountItem(1_000, 1, true)]));
        ledger.Set("long", new string('X', 1_100_000));
        var vault = new BackupVault(ledger.Path);
        string backup = vault.Create(folder, Pass);
        Assert.Equal(2, vault.Verify(backup, Pass));
        ledger.Post(new Posting(Kind.Transfer, wallet, 1000, Start.AddDays(3), pig));
        ledger.Set("long", "changed");
        string safety = vault.Restore(backup, Pass, folder);
        var restored = new Ledger(ledger.Path);
        restored.Verify();
        Assert.Equal(11_000, restored.Accounts().Single(a => a.Id == pig).Balance);
        Assert.Equal(2, restored.Counts(pig).Single().Items.Count);
        Assert.Equal(1_100_000, restored.Get("long").Length);
        Assert.Equal(3, vault.Verify(safety, Pass));
        Assert.Empty(Directory.GetFiles(folder, ".snapshot-*"));
    }

    [Fact]
    public void InvalidOrIncompleteArchiveNeverReplacesDatabase()
    {
        var vault = new BackupVault(ledger.Path);
        var backup = vault.Create(folder, Pass, true);
        Assert.ThrowsAny<CryptographicException>(() => vault.Restore(backup, "wrong test phrase", folder));
        using (var file = File.OpenWrite(backup)) file.SetLength(file.Length - 3);
        Assert.Throws<InvalidDataException>(() => vault.Restore(backup, Pass, folder));
        Assert.Equal(500_000, ledger.Accounts().Single(a => a.Id == wallet).Balance);
        ledger.Verify();
        Assert.Empty(Directory.GetFiles(folder, ".snapshot-*"));
    }

    [Fact]
    public void PinAndPasswordValidation()
    {
        var pin = AppCredential.Create("001234");
        Assert.True(AppCredential.Verify("001234", pin));
        Assert.False(AppCredential.Verify("100234", pin));
        Assert.False(AppCredential.Verify("001234", []));
        Assert.Throws<ArgumentException>(() => AppCredential.Create("12345"));
        Assert.Throws<ArgumentException>(() => AppCredential.Create("secret"));
        Assert.Throws<ArgumentException>(() => BackupVault.ValidatePassword("123456"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExportRoundTripRetainsFormattingAndNeverAddsFormulas(bool excel)
    {
        var path = Path.Combine(folder, excel ? "data.xlsx" : "data.csv");
        Tabular.Export(path, ["Id", "Data", "Debit", "Free text"],
            [["0001", "කෑම, \"food\"", "-25.50", "=123"], ["0002", "Text\nmore", "100.00", "@name"]], excel);
        var sheet = Tabular.Read(path);
        Assert.Equal(4, sheet.Headers.Length);
        Assert.Equal(2, sheet.Rows.Count);
        Assert.Equal("0001", sheet.Rows[0][0]);
        Assert.Equal("කෑම, \"food\"", sheet.Rows[0][1]);
        Assert.Equal("-25.50", sheet.Rows[0][2]);
        Assert.Equal(excel ? "=123" : "'=123", sheet.Rows[0][3]);
        Assert.Equal(excel ? "@name" : "'@name", sheet.Rows[1][3]);
    }

    [Fact]
    public void StatementImportIsPreviewedMatchedAndIdempotent()
    {
        var path = Path.Combine(folder, "bank.csv");
        File.WriteAllText(path, """
            Date,Details,Debit,Credit,Ref
            02/01/2025,"Keells, Colombo",250.60,,a23
            02/01/2025,"Keells, Colombo",250.60,,a23
            03/01/2025,Salary,,"1,234.56",a24
            04/01/2025,Trf Computer,500,,a25
            08/01/2025,Noisy,200,1,a26
            09/01/2025,Precision,1.003,,a27
            10/01/2025,Misplaced decimal,1.234,,a28
            """);
        var sheet = Tabular.Read(path);
        var importer = new StatementImporter(ledger);
        var account = ledger.Accounts().Single(a => a.Id == wallet);
        var map = new ImportMap(0, 1, -1, 2, 3, 4);
        var review = importer.Preview(sheet, account, map);
        Assert.Single(ledger.History());
        Assert.Equal("Groceries", review[0].Draft?.Category);
        Assert.Null(review[1].Draft);
        Assert.Equal(123_456, review[2].SignedAmount);
        Assert.Equal("Possible transfer", review[3].Status);
        Assert.Equal(pig, review[3].Draft?.OtherId);
        Assert.All(review.Skip(4), r => Assert.Null(r.Draft));
        var batch = review.Where(x => x.Draft != null).Select(x => x.Draft!).ToArray();
        ledger.PostBatch(batch);
        ledger.PostBatch(batch);
        Assert.Equal(4, ledger.History().Count);
        Assert.All(importer.Preview(sheet, account, map), r => Assert.Null(r.Draft));
        Assert.Equal(500_000L - 25_060 + 123_456 - 50_000, ledger.Accounts().Single(a => a.Id == wallet).Balance);
    }

    [Fact]
    public void StatementMatchesBothCombinedAndSeparateTransferDebitsOnlyOnTheChargedAccount()
    {
        var transfer = ledger.Post(new Posting(Kind.Transfer, wallet, 100_000, Start.AddDays(1), pig,
            Fee: 5_000, Reference: "R42"));
        var importer = new StatementImporter(ledger);
        var accounts = ledger.Accounts().ToDictionary(a => a.Id);
        var map = new ImportMap(0, 1, 2, Reference: 3);
        var source = new StatementSheet(["Date", "Details", "Amount", "Reference"],
            [["2025-01-02", "ABC", "-1050", "R42"],
             ["2025-01-02", "ABC", "-1000", "R42"],
             ["2025-01-02", "Bank charge", "-50", "R42"],
             ["2025-01-02", "Another purchase", "-1050", "R43"]], false);
        var rows = importer.Preview(source, accounts[wallet], map);
        Assert.All(rows.Take(3), row =>
        {
            Assert.Equal("Duplicate or matched", row.Status);
            Assert.Null(row.Draft);
        });
        Assert.Equal("Possible match", rows[3].Status);
        Assert.NotNull(rows[3].Draft);

        var destination = new StatementSheet(source.Headers,
            [["2025-01-02", "ABC", "1000", "R42"], ["2025-01-02", "ABC", "1050", "R42"]], false);
        var credits = importer.Preview(destination, accounts[pig], map);
        Assert.Null(credits[0].Draft);
        Assert.Equal("Ready", credits[1].Status);

        ledger.Reverse(transfer, Start.AddDays(2), "Mistaken transfer");
        Assert.Equal("Ready", importer.Preview(source, accounts[wallet], map)[0].Status);
    }

    [Fact]
    public void BadBatchRollsBackEveryRow()
    {
        var sheet = new StatementSheet(["Date", "Details", "Value"],
            [["2025-01-02", "Deposit", "500.00"], ["2025-01-03", "Price", "-50000"]], false);
        var importer = new StatementImporter(ledger);
        var account = ledger.Accounts().Single(a => a.Id == wallet);
        var rows = importer.Preview(sheet, account, new ImportMap(0, 1, 2));
        Assert.Throws<InvalidOperationException>(() => ledger.PostBatch(rows.Select(r => r.Draft!).ToArray()));
        Assert.Single(ledger.History());
        Assert.Throws<ArgumentException>(() => importer.Preview(sheet, account, new ImportMap(0, 1, 1)));
    }

    [Theory]
    [InlineData("Added Rs. 100 to my piggy bank.", Kind.Transfer, 10_000)]
    [InlineData("කැටයට රුපියල් 100ක් දැම්මා.", Kind.Transfer, 10_000)]
    [InlineData("අද පර්ස් එකෙන් රුපියල් 850ක් කෑමට වියදම් කළා.", Kind.Expense, 85_000)]
    [InlineData("Spent Rs. 850 on food from my wallet today.", Kind.Expense, 85_000)]
    [InlineData("Transferred Rs. 5,000 from BOC to my wallet.", Kind.Transfer, 500_000)]
    public void LocalProviderPreparesButNeverPosts(string query, Kind kind, long minor)
    {
        ledger.CreateAccount(new Account("BOC", AccountKind.Current, profile, Created: Start));
        var proposed = new LocalAssistant(ledger).Ask(query, "LKR", profile, Start.AddDays(2)).Proposal;
        Assert.NotNull(proposed);
        Assert.Equal(kind, proposed.Kind);
        Assert.Equal(minor, proposed.Amount);
        if (kind == Kind.Expense) Assert.Equal("Food", proposed.Category);
        Assert.Single(ledger.History());
    }

    [Fact]
    public void ReportQueriesFilterProfileAndReversals()
    {
        var second = ledger.CreateProfile("ACS Films", true);
        var business = ledger.CreateAccount(new Account("Cash", AccountKind.BusinessCash, second, Created: Start));
        ledger.Post(new Posting(Kind.Income, business, 12_000, Start, Category: "Tickets"));
        ledger.Post(new Posting(Kind.Expense, business, 2_000, Start.AddDays(1), Category: "Food"));
        ledger.Post(new Posting(Kind.Expense, wallet, 1_000, Start.AddDays(1), Category: "Food"));
        var original = ledger.Post(new Posting(Kind.Expense, wallet, 5_000, Start.AddDays(2), Category: "Food"));
        ledger.Reverse(original, Start.AddDays(3), "Incorrect entry");
        var service = new LocalAssistant(ledger);
        Assert.Equal(1_000, service.Ask("How much did I spend on food this month?", "LKR", profile, Start.AddDays(3)).Amount);
        Assert.Equal(10_000, service.Ask("What was the profit of ACS Films this month?", "LKR", profile, Start.AddDays(3)).Amount);
        Assert.True(service.Ask("What bills are due this week?", "LKR", profile, Start).Bills);
        Assert.Null(service.Ask("I spent 300 and 400", "LKR", profile, Start).Proposal);
    }

    public void Dispose() => Directory.Delete(folder, true);

    [Theory]
    [InlineData("Test Store\nSubtotal 7,000.00\nGrand total Rs. 7,500.25", 750025L)]
    [InlineData("Test Store\nඑකතුව රුපියල් ?\nඑකතුව 100", 10000L)]
    [InlineData("Test Store\nTotal 700\nAmount due 850", null)]
    [InlineData("Test Store\nSubtotal 850", null)]
    [InlineData("Test Store\nTotal 99.999", null)]
    public void ReceiptRecognizesOnlyUnambiguousTotals(string text, long? amount)
    {
        var result = ReceiptFields.Parse(text);
        Assert.Equal("Test Store", result.Merchant);
        Assert.Equal(amount, result.Total);
    }
}
