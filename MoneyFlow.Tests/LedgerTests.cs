using Microsoft.Data.Sqlite;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using Xunit.Abstractions;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"MoneyFlow-{Guid.NewGuid():N}.db");
    private readonly Ledger ledger;
    private readonly long profile;
    private static readonly DateTime Start = new(2026, 1, 1);
    private static readonly DateTime Day = Start.AddDays(1);

    private readonly ITestOutputHelper output;

    public LedgerTests(ITestOutputHelper output)
    {
        this.output = output;
        ledger = new(path);
        profile = ledger.CreateProfile("Personal", false);
    }

    // Every integration test also checks every posted journal, the SQLite
    // database, the count totals and referential integrity before cleanup.
    public void Dispose()
    {
        try { ledger.Verify(); }
        finally { File.Delete(path); File.Delete(path + ".dpapi"); }
    }

    private long Add(AccountKind kind, long opening = 0, string? name = null, bool restricted = false,
        bool sealedBox = false, long? owner = null, string currency = "LKR") =>
        ledger.CreateAccount(new(name ?? kind.ToString(), kind, owner ?? profile, currency,
            Created: Start, Restricted: restricted, Sealed: sealedBox), opening);

    private Account ReadAccount(long id, DateTime? date = null) => ledger.Accounts(date).Single(a => a.Id == id);
    private long Balance(long id, DateTime? date = null) => ReadAccount(id, date).Balance;
    private Journal ReadJournal(long id) => ledger.History().Single(x => x.Id == id);
    private Summary Totals(long? owner = null, string currency = "LKR") =>
        Summary.Calculate(new(owner, currency), ledger.Accounts(), ledger.History());

    [Fact]
    public void EmptyDatabaseHasNoFinancialData()
    {
        Assert.Empty(ledger.Accounts());
        Assert.Empty(ledger.History());
        Assert.Equal(0, Totals().Net);
        Assert.Equal(1, Assert.Single(ledger.Profiles()).Id);
    }

    [Fact]
    public void OpeningsUseEquityAndCanRepresentNegativeLiabilities()
    {
        Add(AccountKind.Current, 250_000);
        Add(AccountKind.Loan, -100_000);
        Assert.Equal(150_000, Totals().Net);
        Assert.Equal(100_000, Totals().Liabilities);
        Assert.Equal(0, Totals().Income);
        Assert.Equal(0, Totals().Expenses);
        Assert.All(ledger.History(), j =>
        {
            Assert.Equal(Kind.Opening, j.Data.Kind);
            Assert.Equal("Equity", j.Entries[1].Bucket);
            Assert.True(Rules.Balanced(j.Entries));
        });
        Assert.Throws<InvalidOperationException>(() => Add(AccountKind.Wallet, -100));
        Assert.Throws<InvalidOperationException>(() => Add(AccountKind.Payable, 100));
        Assert.Equal(2, ledger.Accounts().Count);
    }

    [Fact]
    public void IncomeExpensesInterestAndChargesNetExactly()
    {
        var a = Add(AccountKind.Wallet);
        ledger.Post(new(Kind.Income, a, 100_099, Day, Category: "Salary"));
        ledger.Post(new(Kind.Expense, a, 55_005, Day, Category: "Food"));
        ledger.Post(new(Kind.InterestIncome, a, 1_001, Day));
        ledger.Post(new(Kind.ServiceCharge, a, 100, Day));
        Assert.Equal(101_100, Totals().Income);
        Assert.Equal(55_105, Totals().Expenses);
        Assert.Equal(45_995, Balance(a));
        Assert.Equal(45_995, Totals().Net);
    }

    [Fact]
    public void BankDepositAndAtmOnlyAffectExpensesByTheFee()
    {
        var cash = Add(AccountKind.Wallet, 1_500_000);
        var bank = Add(AccountKind.Current, 5_000_000);
        ledger.Post(new(Kind.BankDeposit, cash, 500_000, Day, bank));
        Assert.Equal(1_000_000, Balance(cash));
        Assert.Equal(5_500_000, Balance(bank));
        Assert.Equal(6_500_000, Totals().Net);
        ledger.Post(new(Kind.AtmWithdrawal, bank, 500_000, Day, cash, Fee: 2_500));
        Assert.Equal(1_500_000, Balance(cash));
        Assert.Equal(4_997_500, Balance(bank));
        Assert.Equal(2_500, Totals().Expenses);
        Assert.Equal(0, Totals().Income);
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.BankDeposit, bank, 1, Day, cash)));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.AtmWithdrawal, cash, 1, Day, bank)));
    }

    [Fact]
    public void BorrowingLendingPrincipalAndInterestAreSeparate()
    {
        var cash = Add(AccountKind.Wallet);
        var loan = Add(AccountKind.Loan);
        var friend = Add(AccountKind.Receivable);
        ledger.Post(new(Kind.LoanReceived, cash, 100_000, Day, loan));
        ledger.Post(new(Kind.LoanGiven, cash, 45_000, Day, friend));
        ledger.Post(new(Kind.PrincipalReceived, cash, 15_000, Day, friend));
        ledger.Post(new(Kind.PrincipalPaid, cash, 50_000, Day, loan));
        Assert.Equal(0, Totals().Income);
        Assert.Equal(0, Totals().Expenses);
        Assert.Equal(0, Totals().Net);
        Assert.Equal(20_000, Balance(cash));
        Assert.Equal(30_000, Balance(friend));
        Assert.Equal(-50_000, Balance(loan));
        ledger.Post(new(Kind.InterestIncome, cash, 5_001, Day));
        ledger.Post(new(Kind.InterestExpense, cash, 3_000, Day));
        Assert.Equal(2_001, Totals().Net);
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.PrincipalReceived, cash, 30_001, Day, friend)));
        ledger.Post(new(Kind.Income, cash, 100_000, Day));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.PrincipalPaid, cash, 50_001, Day, loan)));
        Assert.Equal(-50_000, Balance(loan));
    }

    [Fact]
    public void AdvancesAndReimbursementsDoNotCreateRevenue()
    {
        var cash = Add(AccountKind.HomeCash, 30_000);
        var receivable = Add(AccountKind.Receivable);
        ledger.Post(new(Kind.Advance, cash, 10_000, Day, receivable));
        ledger.Post(new(Kind.Reimbursement, cash, 8_000, Day, receivable));
        Assert.Equal(2_000, Balance(receivable));
        Assert.Equal(28_000, Balance(cash));
        Assert.Equal(0, Totals().Income);
        Assert.Equal(0, Totals().Expenses);
        Assert.Equal(30_000, Totals().Net);
    }

    [Fact]
    public void CardSettlementsNeverDuplicateExpenseAndRefundsMayLeaveCredit()
    {
        var cash = Add(AccountKind.Current, 100_000);
        var card = Add(AccountKind.CreditCard);
        var purchase = ledger.Post(new(Kind.CardPurchase, card, 12_345, Day, Category: "Travel"));
        Assert.Equal(-12_345, Balance(card));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.CardSettlement, cash, 12_346, Day, card)));
        ledger.Post(new(Kind.CardSettlement, cash, 12_345, Day, card));
        Assert.Equal(0, Balance(card));
        Assert.Equal(12_345, Totals().Expenses);
        ledger.Post(new(Kind.Refund, card, 1_000, Day, OriginalId: purchase));
        Assert.Equal(1_000, Balance(card));
        Assert.Equal(11_345, Totals().Expenses);
        Assert.Equal(0, Totals().Income);
    }

    [Fact]
    public void RefundsCannotExceedUnreversedPurchasesEvenIfBackdated()
    {
        var cash = Add(AccountKind.Wallet, 100_000);
        var purchase = ledger.Post(new(Kind.Expense, cash, 10_000, Day, Category: "Clothes"));
        var first = ledger.Post(new(Kind.Refund, cash, 7_000, Day.AddDays(3), OriginalId: purchase));
        Assert.Equal("Clothes", ReadJournal(first).Entries[1].Category);
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Refund, cash, 3_001, Day, OriginalId: purchase)));
        Assert.Throws<InvalidOperationException>(() => ledger.Reverse(purchase, Day.AddDays(4), "Duplicate"));
        ledger.Reverse(first, Day.AddDays(4), "Payment declined");
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Refund, cash, 10_000, Day, OriginalId: purchase)));
        ledger.Post(new(Kind.Refund, cash, 10_000, Day.AddDays(5), OriginalId: purchase));
        Assert.Equal(0, Totals().Expenses);
        Assert.Equal(100_000, Balance(cash));
    }

    [Fact]
    public void OwnerMovementsAndProfileTransfersNeverBecomeOperatingIncome()
    {
        var business = ledger.CreateProfile("Studio", true);
        var wallet = Add(AccountKind.Wallet, 100_000);
        var till = Add(AccountKind.BusinessCash, owner: business);
        ledger.Post(new(Kind.OwnerCapital, till, 50_000, Day));
        ledger.Post(new(Kind.OwnerWithdrawal, till, 10_000, Day));
        ledger.Post(new(Kind.Transfer, wallet, 5_001, Day, till, Fee: 9));
        Assert.Equal(94_990, Totals(profile).Net);
        Assert.Equal(45_001, Totals(business).Net);
        Assert.Equal(139_991, Totals().Net);
        Assert.Equal(9, Totals(profile).Expenses);
        Assert.Equal(0, Totals(business).Expenses);
        Assert.Equal(0, Totals().Income);
    }

    [Fact]
    public void SplitRequiresBothSidesToEqualTheTotalAndRefundsReduceOriginalCategories()
    {
        var a = Add(AccountKind.Wallet, 600_000);
        var b = Add(AccountKind.Current, 900_000);
        var pay = new Posting(Kind.Split, a, 1_000_000, Day,
            Payments: [new(a, 400_000), new(b, 600_000)],
            Categories: [new("Food", 600_000), new("Home", 300_000), new("Care", 100_000)]);
        Assert.Throws<InvalidOperationException>(() => ledger.Post(pay with { Payments = [new(a, 999_999)] }));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(pay with { Categories = [new("A", 1_000_001)] }));
        var id = ledger.Post(pay);
        Assert.Equal(200_000, Balance(a));
        Assert.Equal(300_000, Balance(b));
        Assert.Equal(1_000_000, Totals().Expenses);
        Assert.Equal(600_000, Totals().Flows.Where(x => x.Category == "Food").Sum(x => x.Amount));
        ledger.Post(new(Kind.Refund, a, 700_000, Day, OriginalId: id));
        Assert.Equal(300_000, Totals().Expenses);
        Assert.Equal(0, Totals().Flows.Where(x => x.Category == "Food").Sum(x => x.Amount));
        Assert.Equal(200_000, Totals().Flows.Where(x => x.Category == "Home").Sum(x => x.Amount));
    }

    [Fact]
    public void PendingFundsStayOwnedAndCanBeCompletedOnlyOnce()
    {
        var a = Add(AccountKind.Current, 20_000);
        var b = Add(AccountKind.Savings);
        var transfer = ledger.Post(new(Kind.Pending, a, 5_000, Day, b, Fee: 200, Status: "Pending"));
        Assert.Equal(14_800, Balance(a));
        Assert.Equal(0, Balance(b));
        var transit = ledger.Accounts().Single(x => x.Kind == AccountKind.InTransit);
        Assert.Equal(5_000, transit.Balance);
        Assert.Equal(14_800, Totals().Available);
        Assert.Equal(19_800, Totals().Net);
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Expense, transit.Id, 100, Day)));
        Assert.Throws<InvalidOperationException>(() => ledger.UpdateAccount(ReadAccount(b) with { Archived = true }));
        var complete = ledger.Complete(transfer, Day.AddDays(1), "receive-1");
        Assert.Equal(complete, ledger.Complete(transfer, Day.AddDays(1), "receive-1"));
        Assert.Throws<InvalidOperationException>(() => ledger.Complete(transfer, Day.AddDays(1)));
        Assert.False(ledger.History(to: Day).Single(x => x.Id == transfer).Completed);
        Assert.True(ReadJournal(transfer).Completed);
        Assert.Equal(0, Balance(transit.Id));
        Assert.Equal(5_000, Balance(b));
        Assert.Equal(200, Totals().Expenses);
        ledger.Reverse(transfer, Day.AddDays(2), "Payment returned");
        Assert.True(ReadJournal(complete).Reversed);
        Assert.Equal(0, Balance(transit.Id));
        Assert.Equal(0, Balance(b));
        Assert.Equal(20_000, Balance(a));
        Assert.Equal(0, Totals().Expenses);
    }

    [Fact]
    public void CancelledPendingTransferClearsTransitWithoutTouchingDestination()
    {
        var a = Add(AccountKind.Current, 20_000);
        var b = Add(AccountKind.Savings);
        Add(AccountKind.Other, name: "In transit · LKR");
        var p = ledger.Post(new(Kind.Pending, a, 5_000, Day, b));
        Assert.DoesNotContain(ledger.Accounts(Start), x => x.Kind == AccountKind.InTransit);
        var earlier = ledger.Post(new(Kind.Pending, a, 1_000, Start, b));
        var transit = Assert.Single(ledger.Accounts(), x => x.Kind == AccountKind.InTransit);
        Assert.Equal(Start, transit.Created);
        Assert.Equal(1_000, Balance(transit.Id, Start));
        ledger.Reverse(earlier, Day, "Returned");
        ledger.Reverse(p, Day, "Bank rejected the transfer.");
        Assert.Throws<InvalidOperationException>(() => ledger.Complete(p, Day));
        Assert.Equal(20_000, Balance(a));
        Assert.Equal(0, Balance(b));
        Assert.Equal(0, Totals().Total(AccountKind.InTransit));
    }

    [Theory]
    [InlineData(303L, 2)]
    [InlineData(300L, -1)]
    [InlineData(null, 0)]
    public void ExchangeBalancesEachCurrencyAndBooksQuotedVariance(long? proceeds, long gain)
    {
        var source = Add(AccountKind.Current, 1_000);
        var target = Add(AccountKind.ForeignCurrency, currency: "USD");
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Transfer, source, 1, Day, target)));
        var id = ledger.Post(new(Kind.Exchange, source, 100, Day, target, Fee: 9, Rate: 3.014m, Received: proceeds));
        Assert.Equal(891, Balance(source));
        Assert.Equal(proceeds ?? 301, Balance(target));
        Assert.Equal(9, Totals().Expenses);
        Assert.Equal(Math.Max(gain, 0), Totals(currency: "USD").Income);
        Assert.Equal(Math.Max(-gain, 0), Totals(currency: "USD").Expenses);
        Assert.True(Rules.Balanced(ReadJournal(id).Entries));
        Assert.Equal((proceeds ?? 301, 0.4m, gain), Rules.Exchange(100, 3.014m, proceeds));
        ledger.Reverse(id, Day.AddHours(2), "Exchange cancelled");
        Assert.Equal(1_000, Balance(source));
        Assert.Equal(0, Balance(target));
        Assert.Equal(0, Totals().Expenses);
    }
}
