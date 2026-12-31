using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void ScheduledPostIsAtomicAndStaysAnchoredToTheOriginalDay()
    {
        var id=ledger.CreateAccount(new("Pocket",AccountKind.Wallet,profile,Created:new(2024,1,1)),1000);
        var p=new Posting(Kind.Expense,id,100,new(2024,1,31,14,20,0));
        var item=new SavedEntry("rent","Monthly",p);
        ledger.SaveLibrary([item]);
        Assert.Single(ledger.History());
        Assert.Throws<InvalidOperationException>(()=>ledger.PostScheduled(item,p with{Amount=2000}));
        Assert.Equal(item,ledger.Library().Single());
        ledger.PostScheduled(item,p);
        Assert.Throws<InvalidOperationException>(()=>ledger.PostScheduled(item,p));
        var next=new Ledger(path).Library().Single();
        Assert.Equal(new DateTime(2024,2,29,14,20,0),next.Data.Date);
        ledger.PostScheduled(next,next.Data);
        Assert.Equal(new DateTime(2024,3,31,14,20,0),ledger.Library().Single().Data.Date);
        Assert.Equal(800,Balance(id));
    }

    [Fact]
    public void ADefiniteFutureDraftNeverPostsAndCanBeReviewedLater()
    {
        var wallet=Add(AccountKind.Wallet,1000);
        var draft=new SavedEntry("draft","Draft",new(Kind.Expense,wallet,100,DateTime.Today.AddDays(1)));
        ledger.SaveLibrary([draft]);
        Assert.Throws<ArgumentException>(()=>ledger.PostScheduled(draft,draft.Data));
        var pending=ledger.Library().Single();
        ledger.PostScheduled(pending,pending.Data with{Date=Day});
        Assert.Empty(ledger.Library());
        Assert.Equal(900,Balance(wallet));
    }
}
