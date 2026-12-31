using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void AllReportNamesAndCommonHeadersUseSinhalaWithStableEnglishKeys()
    {
        string[] keys = ["Income & expenses", "Profit & loss", "Daily", "Weekly", "Monthly", "Annual",
            "Expense categories", "Cash flow", "Account statement", "Internal transfers", "Balance sheet",
            "Net worth history", "Savings growth", "Piggy banks", "Reconciliation", "Bills", "Budgets",
            "Loans", "Goals", "Receivables & payables", "Profile comparison", "Audit history",
            "Account", "Date", "Description", "Balance", "Category", "Status", "Net amount", "Closing balance"];
        foreach (var key in keys)
        {
            var label = InterfaceText.Get(key, true);
            Assert.Matches("[\u0D80-\u0DFF]", label);
            Assert.Equal(key, InterfaceText.Get(key, false));
            Assert.Equal(label, InterfaceText.Get(label, true));
        }
        Assert.Equal("wallet", InterfaceText.Get("wallet", true));
        Assert.Equal("Wallet – නව", InterfaceText.Get("Wallet – නව", true));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AmountValidationLocalizesAllSignAndZeroModes(bool allowZero, bool signed)
    {
        var error = Assert.Throws<ArgumentException>(() => Finance.Parse("10.234", allowZero, signed));
        Assert.NotEqual(error.Message, InterfaceText.Get(error.Message, true));
        Assert.Equal(error.Message, InterfaceText.Get(error.Message, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocalizedReportPreservesUserValuesIncludingNamesThatMatchUiKeys(bool excel)
    {
        var folder = Directory.CreateTempSubdirectory("MoneyFlow-language-");
        try
        {
            var path = Path.Combine(folder.FullName, excel ? "report.xlsx" : "report.csv");
            string[] columns = ["Account", "Category", "Balance"];
            var localized = columns.Select(key => InterfaceText.Get(key, true)).ToArray();
            string[] values = ["Wallet", "Food / කෑම", "රු. 2,500.00"];
            Tabular.Export(path, localized, [values], excel);
            var report = Tabular.Read(path);
            // The statement mapper numbers columns to disambiguate duplicate headers.
            Assert.Equal(localized.Select((label, i) => $"{i + 1} · {label}"), report.Headers);
            Assert.Equal(values, Assert.Single(report.Rows));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void ParentFiltersMatchDescendantsWithoutMatchingSimilarNames()
    {
        string[] labels = ["Food / Lunch", "Food / Lunch / Sunday", "FOOD", "Food court"];
        Assert.Equal(new[] { "Food", "Food / Lunch", "Food / Lunch / Sunday", "Food court" },
            CategoryFilter.Labels(labels));
        Assert.True(CategoryFilter.Matches(labels[1], "food"));
        Assert.True(CategoryFilter.Matches(labels[2], "Food"));
        Assert.False(CategoryFilter.Matches(labels[3], "Food"));
    }

    [Fact]
    public void SinhalaAssistantReturnsSameTotalsAndKeepsCanonicalDraftDetails()
    {
        var folder = Directory.CreateTempSubdirectory("MoneyFlow-language-");
        try
        {
            var day = new DateTime(2025, 1, 1);
            var ledger = new Ledger(Path.Combine(folder.FullName, "demo.db"));
            long owner = ledger.CreateProfile("Personal", false);
            long wallet = ledger.CreateAccount(new Account("Wallet", AccountKind.Wallet, owner, Created: day), 100_000);
            ledger.Post(new Posting(Kind.Expense, wallet, 5_000, day, Category: "Food / Lunch"));
            ledger.Post(new Posting(Kind.Expense, wallet, 1_000, day, Category: "Food court"));
            var service = new LocalAssistant(ledger, sinhala: true);
            var total = service.Ask("මේ මාසයේ කෑමට වියදම් කළ මුදල කීයද?", "LKR", owner, day);
            Assert.Equal(5_000, total.Amount);
            Assert.Contains("වියදම්", total.Message);
            var draft = service.Ask("අද පර්ස් එකෙන් රුපියල් 850ක් කෑමට වියදම් කළා.", "LKR", owner, day);
            Assert.Contains("Wallet", draft.Message);
            Assert.NotNull(draft.Proposal);
            Assert.Equal(Kind.Expense, draft.Proposal.Kind);
            Assert.Equal("Food", draft.Proposal.Category);
            Assert.Equal(85_000, draft.Proposal.Amount);
            Assert.Equal(3, ledger.History().Count);
        }
        finally { folder.Delete(true); }
    }
}
