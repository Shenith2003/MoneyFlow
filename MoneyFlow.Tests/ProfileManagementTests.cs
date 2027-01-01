using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void IndependentCountEditsKeepBalancesAndBreakdownsConsistent()
    {
        var cash=Add(AccountKind.Wallet,2000);
        ledger.Reconcile(new(cash,2000,1800,Day,Items:[new(100,18,false)]));
        var first=Assert.Single(ledger.Counts(cash));
        Assert.Throws<InvalidOperationException>(()=>ledger.EditCount(first,1700,"wrong",[new(100,18,false)]));
        ledger.EditCount(first,1600,"Recount",[new(200,8,false)]);
        Assert.Throws<InvalidOperationException>(()=>ledger.DeleteCount(first));
        var revised=Assert.Single(ledger.Counts(cash));
        Assert.Equal("Recount",revised.Notes);
        Assert.Equal(1600,Rules.Count(revised.Items));
        ledger.Verify();
        ledger.DeleteCount(revised);
        Assert.Empty(ledger.Counts(cash));
        Assert.Null(ReadAccount(cash).Verified);
        Assert.Equal(2000,Balance(cash));
        ledger.Reconcile(new(cash,2000,1800,Day,"Correction",Approve:true));
        var adjusted=Assert.Single(ledger.Counts(cash));
        Assert.True(adjusted.Id>first.Id);
        Assert.Throws<InvalidOperationException>(()=>ledger.EditCount(adjusted,1900,"",[]));
        Assert.Throws<InvalidOperationException>(()=>ledger.DeleteCount(adjusted));
        Assert.Equal(1800,Balance(cash));
    }

    [Fact]
    public void CountForOpeningASealedContainerStaysInItsHistory()
    {
        var jar=Add(AccountKind.PiggyBank,1200,sealedBox:true);
        ledger.Reconcile(new(jar,1200,1200,Day,Open:true));
        var first=Assert.Single(ledger.Counts(jar));
        Assert.True(first.OpenedContainer);
        Assert.Throws<InvalidOperationException>(()=>ledger.DeleteCount(first));
        Assert.Throws<InvalidOperationException>(()=>ledger.EditCount(first,0,"",[]));
    }

    [Fact]
    public void EditingAProfilePreservesItsIdentityAndRejectsStaleEdits()
    {
        var p=Assert.Single(ledger.Profiles());
        long wallet=Add(AccountKind.Wallet,1200);
        ledger.CreateProfile("Shop",true);
        Assert.Throws<InvalidOperationException>(()=>ledger.UpdateProfile(p," shop ",true));
        Assert.Throws<InvalidOperationException>(()=>ledger.UpdateProfile(p," ",true));
        ledger.UpdateProfile(p,"  නිවස  ",true);
        Assert.Equal(new Profile(profile,"නිවස",true),ledger.Profiles().First());
        Assert.Equal(1200,Balance(wallet));
        Assert.Throws<InvalidOperationException>(()=>ledger.UpdateProfile(p,"Stale",false));
        Assert.Throws<InvalidOperationException>(()=>ledger.ReviewProfileDeletion(p));
    }

    [Fact]
    public void DeletingOneProfileRemovesItsEntireHistoryAndOnlyItsOwnRecords()
    {
        long other=Add(AccountKind.Wallet,2000);
        long otherJournal=Assert.Single(ledger.History()).Id;
        ledger.Attach(otherJournal,new("keep.pdf",[42]));
        ledger.SaveEntry("Template",new(Kind.Expense,other,500,Day));
        var owner=ledger.CreateProfile("Studio",true);
        var p=ledger.Profiles().Last();
        long cash=Add(AccountKind.Wallet,9000,owner:owner);
        long usd=Add(AccountKind.ForeignCurrency,100,owner:owner,currency:"USD");
        ledger.SetMany(new Dictionary<string,string>{{"profile",owner.ToString()},{"wallet",cash.ToString()},
            {"categories."+owner,"Work"},{"categories."+profile,"Home"},{"language","සිංහල"}});
        ledger.SaveCategories(owner,[new(owner,"Food","Lunch")]);
        ledger.SaveContact(new(owner,"Sam","Customer","Private"));
        ledger.SaveEntry("Monthly",new(Kind.Expense,cash,240,Day));
        var planner=new Planner(ledger);
        var bill=planner.Add(new(PlanType.Bill,"Water",owner,"LKR",new(Start,200,Cycle.Monthly),[],"Water"));
        var paid=planner.Pay(bill,Start,cash,200,Day,"pay");
        ledger.Attach(paid,new("water.pdf",[11]));
        var spend=ledger.Post(new(Kind.Expense,cash,300,Day));
        ledger.RemoveJournal(spend,"Duplicate");
        ledger.Reconcile(new(cash,8800,8800,Day));
        ledger.UpdateAccount(ReadAccount(usd) with{Archived=true});
        var review=ledger.ReviewProfileDeletion(p);
        Assert.Equal((1L,2L,5L,1L,1L,1L,1),(review.Profiles,review.Accounts,review.Journals,
            review.Plans,review.Contacts,review.Receipts,review.Saved));
        Assert.Throws<InvalidOperationException>(()=>ledger.ClearWorkspace(review));
        ledger.DeleteProfile(review);
        var db=new Ledger(path);
        db.Verify();
        Assert.Equal(profile,Assert.Single(db.Profiles()).Id);
        Assert.Equal(2000,Assert.Single(db.Accounts()).Balance);
        Assert.Equal(otherJournal,Assert.Single(db.History()).Id);
        Assert.Equal("keep.pdf",Assert.Single(db.Receipts(otherJournal)).Name);
        Assert.Equal(other,Assert.Single(db.Library()).Data.AccountId);
        Assert.Empty(db.Contacts());
        Assert.Empty(db.Categories(owner));
        Assert.Empty(db.Removed());
        Assert.Empty(planner.All());
        Assert.Empty(planner.Payments());
        Assert.Empty(db.Get("profile")+db.Get("wallet")+db.Get("categories."+owner));
        Assert.Equal("Home",db.Get("categories."+profile));
        Assert.Equal("සිංහල",db.Get("language"));
        Assert.True(db.CreateProfile("Studio",true)>owner);
        Assert.True(Add(AccountKind.Current,400)>usd);
        Assert.True(ledger.History().Max(j=>j.Id)>spend);
        Assert.Throws<InvalidOperationException>(()=>db.DeleteProfile(review));
    }

    [Theory]
    [InlineData("transfer")]
    [InlineData("pending")]
    [InlineData("shares")]
    [InlineData("draft")]
    public void CrossProfileDependenciesCannotSilentlyChangeAnotherProfile(string link)
    {
        long other=ledger.CreateProfile("Work",true);
        long a=Add(AccountKind.Wallet,2000), b=Add(AccountKind.Current,1500,owner:other);
        if(link=="shares")ledger.SetShares(b,new Dictionary<long,int>{{profile,5000}});
        if(link=="transfer")ledger.Post(new(Kind.Transfer,a,500,Day,b));
        if(link=="pending")ledger.Post(new(Kind.Pending,a,500,Day,b));
        if(link=="draft")ledger.SaveEntry("Draft",new(Kind.Transfer,a,500,Day,b));
        var before=ledger.Accounts();
        foreach(var item in ledger.Profiles())
            Assert.Throws<InvalidOperationException>(()=>ledger.ReviewProfileDeletion(item));
        Assert.Equal(before,ledger.Accounts());
        Assert.Equal(2,ledger.Profiles().Count);
    }

    [Fact]
    public void ResetClearsEveryProfileAndAuditAndCanStartAgainWithSameProtectedStore()
    {
        long other=ledger.CreateProfile("Work",true);
        long a=Add(AccountKind.Wallet,9000), b=Add(AccountKind.Current,100,owner:other);
        ledger.SetShares(a,new Dictionary<long,int>{{other,3000}});
        var transfer=ledger.Post(new(Kind.Transfer,a,100,Day,b));
        ledger.Attach(transfer,new("receipt.pdf",[3]));
        ledger.Set("private","1");
        ledger.SaveEntry("Monthly",new(Kind.Expense,a,100,Day));
        ledger.SaveContact(new(profile,"Supplier","Supplier","memo"));
        var snapshot=ledger.ReviewWorkspaceReset();
        Assert.Throws<ArgumentNullException>(()=>ledger.DeleteProfile(snapshot));
        ledger.Post(new(Kind.Expense,a,300,Day));
        Assert.Throws<InvalidOperationException>(()=>ledger.ClearWorkspace(snapshot));
        var key=File.ReadAllBytes(path+".dpapi");
        ledger.ClearWorkspace(ledger.ReviewWorkspaceReset());
        var clean=new Ledger(path);
        Assert.Equal(key,File.ReadAllBytes(path+".dpapi"));
        Assert.Empty(clean.Accounts());
        Assert.Empty(clean.Profiles());
        Assert.Empty(clean.Library());
        Assert.Empty(clean.History());
        Assert.Empty(clean.Contacts());
        Assert.Empty(clean.Get("private"));
        using(var db=clean.Open())
        using(var cmd=db.CreateCommand())
        {
            cmd.CommandText="SELECT (SELECT count(*) FROM AuditLogs)+(SELECT count(*) FROM ReceiptFiles)+(SELECT count(*) FROM UserSettings)";
            Assert.Equal(0L,cmd.ExecuteScalar());
        }
        clean.CreateWorkspace("Fresh",false,"LKR","English");
        Assert.Equal("Fresh",Assert.Single(clean.Profiles()).Name);
        AssertProtectionAfterDelete();
    }

    [Fact]
    public void FailedRemovalRollsBackDataSettingsAndDeleteProtection()
    {
        Add(AccountKind.Wallet,7000);
        ledger.Set("language","සිංහල");
        using(var db=ledger.Open())
        using(var cmd=db.CreateCommand())
        {
            cmd.CommandText="CREATE TRIGGER StopRemoval BEFORE DELETE ON Profiles BEGIN SELECT RAISE(ABORT,'Simulated failure'); END;";
            cmd.ExecuteNonQuery();
        }
        Assert.Throws<SqliteException>(()=>ledger.ClearWorkspace(ledger.ReviewWorkspaceReset()));
        Assert.Equal(7000,Assert.Single(ledger.Accounts()).Balance);
        Assert.Equal("සිංහල",ledger.Get("language"));
        Assert.Single(ledger.History());
        AssertProtectionAfterDelete();
    }

    [Fact]
    public void LastProfileCanBeDeletedWithoutErasingSharedPreferences()
    {
        Add(AccountKind.Wallet,9000);
        ledger.Set("theme","Dark");
        ledger.DeleteProfile(ledger.ReviewProfileDeletion(Assert.Single(ledger.Profiles())));
        Assert.Empty(ledger.Profiles());
        Assert.Empty(ledger.History());
        Assert.Equal("Dark",ledger.Get("theme"));
        Assert.True(ledger.CreateWorkspace("New",false,"LKR","English")>profile);
        AssertProtectionAfterDelete();
    }

    void AssertProtectionAfterDelete()
    {
        if(ledger.Accounts().Count==0)
            ledger.CreateAccount(new("New",AccountKind.Wallet,ledger.Profiles().First().Id),100);
        using var db=ledger.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="DELETE FROM LedgerTransactions";
        Assert.Throws<SqliteException>(()=>cmd.ExecuteNonQuery());
        cmd.CommandText="DELETE FROM LedgerEntries";
        Assert.Throws<SqliteException>(()=>cmd.ExecuteNonQuery());
        cmd.CommandText="DELETE FROM AuditLogs";
        Assert.Throws<SqliteException>(()=>cmd.ExecuteNonQuery());
    }
}
