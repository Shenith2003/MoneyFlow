using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using MoneyFlow.Application;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void PeriodSnapshotUsesMatchingJournalAndClosingDates()
    {
        var id=Add(AccountKind.Wallet,10000);
        var spend=ledger.Post(new(Kind.Expense,id,1500,Day,Category:"Travel"));
        var cut=Day.AddMinutes(1);
        ledger.Reverse(spend,Day.AddHours(1),"Wrong row");
        var view=ledger.Snapshot(Day,cut);
        Assert.Equal(8500,view.Accounts.Single(a=>a.Id==id).Balance);
        Assert.False(view.History.Single(x=>x.Id==spend).Reversed);
        Assert.Equal(10000,ledger.Snapshot(Day,Day.AddDays(1)).Accounts.Single(a=>a.Id==id).Balance);
        Assert.Throws<ArgumentException>(()=>ledger.Snapshot(cut,Day));
    }

    [Fact]
    public void RemovalAndRecoveryAreAtomicAndHistorical()
    {
        var id=Add(AccountKind.Wallet,10000);
        var spend=ledger.Post(new(Kind.Expense,id,1500,Day,Category:"Travel",Description:"Bus"));
        ledger.RemoveJournal(spend,"Wrong row");
        Assert.Equal(10000,Balance(id));
        Assert.Equal(0,Totals().Expenses);
        Assert.Equal(spend,Assert.Single(new Ledger(path).Removed()).Id);
        Assert.Throws<InvalidOperationException>(()=>ledger.RemoveJournal(spend,"Again"));
        var replacement=ledger.RestoreJournal(spend);
        Assert.NotEqual(spend,replacement);
        Assert.Contains(spend,ledger.DeletedEntryIds());
        Assert.DoesNotContain(replacement,ledger.DeletedEntryIds());
        Assert.Equal(2,ledger.DeletedEntryIds().Count);
        Assert.Throws<InvalidOperationException>(()=>ledger.RestoreJournal(spend));
        Assert.Empty(ledger.Removed());
        Assert.Equal(8500,Balance(id));
        Assert.Equal(1500,Totals().Expenses);
        Assert.Equal(4,ledger.History().Count);
    }

    [Fact]
    public void RecoveryRefusesToOverdrawAtAnyLaterPoint()
    {
        var source=Add(AccountKind.Wallet,500);
        var target=Add(AccountKind.HomeCash);
        var move=ledger.Post(new(Kind.Transfer,source,500,Day,target));
        ledger.RemoveJournal(move,"Mistake");
        ledger.Post(new(Kind.Expense,source,500,Day.AddHours(1)));
        Assert.Throws<InvalidOperationException>(()=>ledger.RestoreJournal(move));
        Assert.Single(ledger.Removed());
        Assert.Equal(0,Balance(source));
        Assert.Equal(0,Balance(target));
        Assert.Throws<InvalidOperationException>(()=>ledger.RemoveJournal(ledger.History().Last().Id,"Opening"));
    }

    [Fact]
    public void InvalidReceiptRollsBackFinancialEntryAndRetryIsIdempotent()
    {
        var id=Add(AccountKind.Wallet,10000);
        var request=new Posting(Kind.Expense,id,1500,Day,Key:"receipt-1"){NewReceipt=new("../bad.pdf",[1])};
        Assert.Throws<InvalidOperationException>(()=>ledger.Post(request));
        Assert.Equal(10000,Balance(id));
        var valid=request with{NewReceipt=new("receipt.pdf",[1,2,3])};
        var journal=ledger.Post(valid);
        Assert.Equal(journal,ledger.Post(valid));
        Assert.Throws<InvalidOperationException>(()=>ledger.Post(valid with{NewReceipt=new("receipt.pdf",[2])}));
        Assert.Single(ledger.Receipts(journal));
        ledger.RemoveJournal(journal,"Undo");
        var restored=ledger.RestoreJournal(journal);
        var file=Assert.Single(ledger.Receipts(restored));
        Assert.Equal(new byte[]{1,2,3},ledger.ReadReceipt(restored,file.Id).Content);
    }

    [Fact]
    public void EmbeddedReceiptsSurvivePortableRestore()
    {
        var id=Add(AccountKind.Wallet,5000);
        var j=ledger.Post(new Posting(Kind.Expense,id,100,Day){NewReceipt=new("receipt.csv","Receipt,450"u8.ToArray())});
        var directory=Directory.CreateTempSubdirectory("MoneyFlow-Receipt-");
        try
        {
            var vault=new BackupVault(path);
            const string password="test-only-passphrase";
            var backup=vault.Create(directory.FullName,password);
            ledger.Attach(j,new("Second.pdf",[4,5]));
            vault.Restore(backup,password,directory.FullName);
            var reopened=new Ledger(path);
            var file=Assert.Single(reopened.Receipts(j));
            Assert.Equal("Receipt,450"u8.ToArray(),reopened.ReadReceipt(j,file.Id).Content);
        }
        finally{directory.Delete(true);}
    }

    [Fact]
    public void ParentCategoryIncludesChildrenWithoutIncludingUnrelatedNames()
    {
        var wallet=Add(AccountKind.Wallet,10000);
        ledger.SaveCategories(profile,[new(profile,"Food","Cafe"),new(profile,"Food","Market")]);
        Assert.Throws<InvalidOperationException>(()=>ledger.SaveCategories(profile,[new(profile,"Food","Bad/child")]));
        Assert.Equal(2,ledger.Categories(profile).Count);
        ledger.Post(new(Kind.Expense,wallet,100,Day,Category:"Food / Cafe"));
        ledger.Post(new(Kind.Expense,wallet,300,Day,Category:"Food / Market"));
        ledger.Post(new(Kind.Expense,wallet,200,Day,Category:"Foodstuff"));
        Plan plan=new(PlanType.Budget,"Plan",profile,"LKR",new(Start,1000,Cycle.Monthly),[],"Food");
        Assert.Equal(400,Planner.Budget(plan,Day,ledger.History()).Spent);
        Assert.Equal(100,Planner.Budget(plan with{Category="Food / Cafe"},Day,ledger.History()).Spent);
    }

    [Fact]
    public void FutureCalendarOccurrencesAreProjectionsAndRemainAnchored()
    {
        var item=new SavedEntry("bill","Monthly",new(Kind.Expense,1,100,new DateTime(2024,1,31)));
        Assert.Equal(new[]{new DateTime(2024,2,29),new DateTime(2024,3,31)},
            item.Between(new DateTime(2024,2,1),new DateTime(2024,3,31)).ToArray());
        Assert.Equal(31,(item with{Frequency="Daily"}).Between(new DateTime(2027,1,1),new DateTime(2027,1,31)).Count());
        Assert.Empty(ledger.History());
    }

    [Fact]
    public void InvalidSettingsRollBackOtherChanges()
    {
        ledger.Set("theme","Dark");
        Assert.Throws<ArgumentException>(()=>ledger.SetMany(new Dictionary<string,string>{{"theme","Light"},{" ","bad"}}));
        Assert.Equal("Dark",ledger.Get("theme"));
    }
}
