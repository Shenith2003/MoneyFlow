using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void MonthEndChartsCarryAcrossEmptyMonthsAndNeverCountGoalTargets()
    {
        var wallet=Add(AccountKind.Wallet,10000);
        var jar=ledger.CreateAccount(new("Jar",AccountKind.CoinJar,profile,Created:Start,Target:50000));
        ledger.Post(new(Kind.SavingsDeposit,wallet,2000,Day,jar,Fee:20));
        ledger.Post(new(Kind.Income,wallet,500,Day.AddMonths(2)));
        var s=Summary.Calculate(new Scope(profile,"LKR"),ledger.Accounts(),ledger.History());
        var points=Analytics.Months(s,Start,Day.AddMonths(2));
        Assert.Equal(3,points.Count);
        Assert.Equal(10480,points[0].NetWorth);
        Assert.Equal(500,points[0].LiquidChange);
        Assert.Equal(9980,points[1].NetWorth);
        Assert.Equal(0,points[1].Expenses);
        Assert.Equal(20,points[2].Expenses);
        Assert.All(points,p=>Assert.Equal(2000,p.Savings));
        var filtered=Summary.Calculate(new Scope(profile,"LKR",jar),ledger.Accounts(),ledger.History());
        var single=Analytics.Months(filtered,Start,Day.AddMonths(2));
        Assert.Equal(0,single[2].Expenses);
        Assert.Equal(2000,single[2].LiquidChange);
    }
}
