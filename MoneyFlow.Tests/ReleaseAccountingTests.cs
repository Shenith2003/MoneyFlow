using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using System.Globalization;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Theory]
    [InlineData("de-DE", "English")]
    [InlineData("si-LK", "සිංහල")]
    public void SavingsStatementAndExchangeSurviveRegionAndReopen(string culture, string language)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            ledger.Set("language", language);
            long wallet = Add(AccountKind.Wallet, 500_000), jar = Add(AccountKind.PiggyBank);
            long usd = Add(AccountKind.ForeignCurrency, currency: "USD");
            ledger.Post(new(Kind.Income, wallet, Finance.Parse("2,000.00"), Day, Category: "Salary"));
            ledger.Post(new(Kind.Expense, wallet, Finance.Parse("123.45"), Day.AddHours(1), Category: "Food / කෑම"));
            var deposit = ledger.Post(new(Kind.SavingsDeposit, wallet, 50_000, Day.AddHours(2), jar, Fee: 250));
            var withdrawal = ledger.Post(new(Kind.SavingsWithdrawal, jar, 10_000, Day.AddHours(3), wallet));
            ledger.Reverse(withdrawal, Day.AddHours(4), "Duplicate withdrawal");
            ledger.Reverse(deposit, Day.AddHours(5), "Duplicate deposit");
            var exchange = ledger.Post(new(Kind.Exchange, wallet, 30_000, Day.AddHours(6), usd,
                Fee: 100, Rate: 0.0035m, Received: 103));

            var reopened = new Ledger(path);
            Assert.Equal(language, reopened.Get("language"));
            var snapshot = reopened.Snapshot(Day, Finance.End(Day));
            var local = Summary.Calculate(new(profile, "LKR"), snapshot.Accounts, snapshot.History);
            var foreign = Summary.Calculate(new(profile, "USD"), snapshot.Accounts, snapshot.History);
            Assert.Equal((200_000L, 12_445L, 657_555L), (local.Income, local.Expenses, local.Net));
            Assert.Equal((0L, 2L, 103L), (foreign.Income, foreign.Expenses, foreign.Net));
            Assert.Equal("Food / කෑම", local.Flows.Single(e => e.Amount == 12_345).Category);
            Assert.Equal(0, local.Accounts.Single(a => a.Id == jar).Balance);
            Assert.Equal(2, snapshot.History.Count(j => j.Reversed));
            Assert.Equal(7, snapshot.History.Count);
            Assert.Equal(exchange, snapshot.History[0].Id);
            Assert.All(snapshot.History, j => Assert.True(Rules.Balanced(j.Entries)));
            long running = 500_000;
            var balances = snapshot.History.Reverse().Select(j =>
                running += j.Entries.Where(e => e.AccountId == wallet).Sum(e => e.Amount)).ToArray();
            Assert.Equal(new long[] { 700_000, 687_655, 637_405, 647_405, 637_405, 687_655, 657_555 }, balances);
            var interim = reopened.Snapshot(Day, Day.AddHours(3));
            Assert.Equal(647_405, interim.Accounts.Single(a => a.Id == wallet).Balance);
            Assert.Equal(40_000, interim.Accounts.Single(a => a.Id == jar).Balance);
            Assert.Equal(0, interim.Accounts.Single(a => a.Id == usd).Balance);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void ExchangeReversalPreservesFeesAndGainUntilReversalDate()
    {
        long wallet = Add(AccountKind.Wallet, 100_000);
        long foreign = Add(AccountKind.ForeignCurrency, currency: "USD");
        var fx = ledger.Post(new(Kind.Exchange, wallet, 30_000, Day, foreign, Fee: 50, Rate: 0.0035m, Received: 109));
        var reversal = ledger.Reverse(fx, Day.AddDays(1), "Exchange canceled");
        var before = ledger.Snapshot(Day, Finance.End(Day));
        var after = ledger.Snapshot(Day.AddDays(1), Finance.End(Day.AddDays(1)));
        Assert.Equal(69_950, before.Accounts.Single(a => a.Id == wallet).Balance);
        Assert.Equal(109, before.Accounts.Single(a => a.Id == foreign).Balance);
        Assert.Equal(4, Summary.Calculate(new(profile,"USD"), before.Accounts, before.History).Income);
        Assert.Equal(50, Summary.Calculate(new(profile,"LKR"), before.Accounts, before.History).Expenses);
        Assert.Equal(reversal, Assert.Single(after.History).Id);
        Assert.Equal(-4, Summary.Calculate(new(profile,"USD"), after.Accounts, after.History).Income);
        Assert.Equal(-50, Summary.Calculate(new(profile,"LKR"), after.Accounts, after.History).Expenses);
        Assert.Equal(100_000, Balance(wallet));
        Assert.Equal(0, Balance(foreign));
        Assert.Equal(0, Totals().Expenses);
        Assert.Equal(0, Totals(currency:"USD").Income);
    }
}
