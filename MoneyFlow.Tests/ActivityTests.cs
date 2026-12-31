using MoneyFlow.Application;
using MoneyFlow.Domain;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void RegisterValueUsesSelectedCurrencyAccountAndCombinedFee()
    {
        var bank=Add(AccountKind.Current,10000);
        var other=Add(AccountKind.ForeignCurrency,currency:"USD");
        var journal=ReadJournal(ledger.Post(new(Kind.Exchange,bank,500,Day,other,Fee:20,Rate:3m)));
        Assert.Equal((-520L,false),new Scope(null,"LKR",bank).RegisterValue(journal));
        Assert.Equal((1500L,false),new Scope(null,"USD").RegisterValue(journal));
        var cash=Add(AccountKind.Wallet,1000);
        journal=ReadJournal(ledger.Post(new(Kind.Split,bank,1000,Day,
            Payments:[new(bank,400),new(cash,600)],Categories:[new("Food",1000)])));
        Assert.Equal((-600L,false),new Scope(null,"LKR",cash).RegisterValue(journal));
        Assert.Equal((-1000L,false),new Scope(null,"LKR").RegisterValue(journal));
    }

    [Fact]
    public void SavingsExcludesRemovedDepositsReversedWithdrawalsFeesAndInternalMovements()
    {
        var cash=Add(AccountKind.Wallet,10000);
        var a=Add(AccountKind.PiggyBank);
        var b=Add(AccountKind.CoinJar);
        var wrong=ledger.Post(new(Kind.SavingsDeposit,cash,500,Day,a));
        ledger.RemoveJournal(wrong,"Mistake");
        ledger.Post(new(Kind.SavingsDeposit,cash,1000,Day,a,Fee:10));
        var move=ledger.Post(new(Kind.SavingsDeposit,a,400,Day,b));
        var withdrawn=ledger.Post(new(Kind.SavingsWithdrawal,b,100,Day,cash));
        ledger.Reverse(withdrawn,Day.AddMinutes(15),"Mistake");
        ledger.Post(new(Kind.SavingsWithdrawal,a,200,Day.AddMinutes(30),cash,Fee:5));
        var totals=Activity.SavingsMovements(ledger.History(),new HashSet<long>{a,b}).ToArray();
        Assert.Equal(2,totals.Length);
        Assert.Equal([ -200L, 1000L ],totals.Select(x=>x.Amount));
        Assert.Equal((400L,true),new Scope(null,"LKR").RegisterValue(ReadJournal(move)));
        Assert.Equal((400L,false),new Scope(null,"LKR",b).RegisterValue(ReadJournal(move)));
    }
}
