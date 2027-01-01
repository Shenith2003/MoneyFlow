using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void ManageSharedReceiptsWithoutChangingHistoryOrOtherCopies()
    {
        var cash=Add(AccountKind.Wallet,1_000);
        var original=ledger.Post(new Posting(Kind.Expense,cash,400,Day){NewReceipt=new("first.pdf",[1,2])});
        var old=Assert.Single(ledger.Receipts(original));
        var next=ledger.Correct(original,new Posting(Kind.Expense,cash,350,Day){NewReceipt=new("same.pdf",[1,2])},"Amount");
        Assert.Single(ledger.Receipts(next));
        ledger.RemoveJournal(next,"Wrong entry");
        var restored=ledger.RestoreJournal(next);
        var shared=Assert.Single(ledger.Receipts(restored));
        var extra=ledger.Attach(restored,new("second.pdf",[3,4]));
        Assert.Throws<InvalidOperationException>(()=>ledger.ReplaceReceipt(restored,shared.Id,new("duplicate.pdf",[3,4])));
        Assert.Throws<InvalidOperationException>(()=>ledger.ReplaceReceipt(restored,shared.Id,new("invalid.exe",[4,5])));
        Assert.Throws<InvalidOperationException>(()=>ledger.DeleteReceipt(original,extra));
        Assert.Equal(2,ledger.Receipts(restored).Count);
        var updated=ledger.ReplaceReceipt(restored,shared.Id,new("updated.pdf",[5,6]));
        Assert.Equal(new byte[]{5,6},ledger.ReadReceipt(restored,updated).Content);
        Assert.Equal(new byte[]{1,2},ledger.ReadReceipt(next,shared.Id).Content);
        Assert.Equal(new byte[]{1,2},ledger.ReadReceipt(original,old.Id).Content);
        ledger.DeleteReceipt(restored,updated);
        var replacement=ledger.Attach(restored,new("new.pdf",[7,8]));
        Assert.NotEqual(updated,replacement);
        Assert.Throws<InvalidOperationException>(()=>ledger.DeleteReceipt(restored,updated));
        ledger.DeleteReceipt(restored,extra);
        Assert.Equal("new.pdf",Assert.Single(ledger.Receipts(restored)).Name);
        Assert.Equal(650,Balance(cash));
        new Ledger(path).Verify();
    }

    [Fact]
    public void ManageLegacyReceiptsAfterBackupRestoreRequiresExplicitDetachment()
    {
        var cash=Add(AccountKind.Wallet,1_000);
        var original=ledger.Post(new Posting(Kind.Expense,cash,400,Day){NewReceipt=new("first.pdf",[1,2])});
        var receipt=Assert.Single(ledger.Receipts(original));
        using(var db=ledger.Open())
        using(var cmd=db.CreateCommand())
        {
            cmd.CommandText="""
                DROP TRIGGER ReceiptPermanent;
                CREATE TRIGGER ReceiptPermanent BEFORE DELETE ON ReceiptFiles
                BEGIN SELECT RAISE(ABORT,'A journal receipt cannot be deleted.'); END;
                """;
            cmd.ExecuteNonQuery();
        }
        var folder=Directory.CreateTempSubdirectory("MoneyFlow-ReceiptMigration-");
        try
        {
            const string phrase="test-only-passphrase";
            var vault=new BackupVault(path);
            var copy=vault.Create(folder.FullName,phrase);
            vault.Restore(copy,phrase,folder.FullName);
            var reopened=new Ledger(path);
            using(var db=reopened.Open())
            using(var cmd=db.CreateCommand())
            {
                cmd.CommandText="DELETE FROM ReceiptFiles";
                Assert.Throws<SqliteException>(()=>cmd.ExecuteNonQuery());
            }
            reopened.DeleteReceipt(original,receipt.Id);
            Assert.Empty(reopened.Receipts(original));
            reopened.Verify();
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void ManageSavedEntriesKeepsAnchorRejectsStaleEditsAndResetsNewSchedules()
    {
        var wallet=ledger.CreateAccount(new("Cash",AccountKind.Wallet,profile,Created:new(2024,1,1)),1_000);
        var draft=new Posting(Kind.Expense,wallet,100,new(2024,1,31,9,0,0));
        var item=ledger.SaveEntry("Monthly",draft);
        ledger.PostScheduled(item,draft);
        var feb=Assert.Single(ledger.Library());
        var changed=ledger.SaveEntry("Monthly",feb.Data with{Amount=200},feb);
        Assert.Throws<InvalidOperationException>(()=>ledger.SaveEntry("Draft",draft,feb));
        Assert.Throws<InvalidOperationException>(()=>ledger.DeleteSavedEntry(feb));
        Assert.Throws<InvalidOperationException>(()=>ledger.PostScheduled(feb,feb.Data));
        ledger.PostScheduled(changed,changed.Data);
        var march=Assert.Single(ledger.Library());
        Assert.Equal(new DateTime(2024,3,31,9,0,0),march.Data.Date);
        Assert.Equal(200,march.Data.Amount);
        var reset=ledger.SaveEntry("Weekly",march.Data with{Date=march.Data.Date.AddDays(1)},march);
        Assert.NotEqual(march.Id,reset.Id);
        ledger.PostScheduled(reset,reset.Data);
        Assert.Equal(new DateTime(2024,4,8,9,0,0),Assert.Single(ledger.Library()).Data.Date);
        Assert.Equal(500,Balance(wallet));
    }

    [Fact]
    public void ManageTemplatesAndDraftsNeverPostsOrDuplicates()
    {
        var cash=Add(AccountKind.Wallet,1_000);
        var template=ledger.SaveEntry("Template",new(Kind.Expense,cash,200,Day));
        var draft=ledger.SaveEntry("Draft",new(Kind.Income,cash,300,Day));
        var updated=ledger.SaveEntry("Template",template.Data with{Amount=150},template);
        Assert.Throws<ArgumentException>(()=>ledger.SaveEntry("Draft",draft.Data with{NewReceipt=new("file.pdf",[1])},draft));
        Assert.Equal(2,ledger.Library().Count);
        ledger.DeleteSavedEntry(draft);
        Assert.Equal(updated,Assert.Single(ledger.Library()));
        Assert.Equal(150,updated.Data.Amount);
        ledger.DeleteSavedEntry(updated);
        Assert.Empty(ledger.Library());
        Assert.Equal(1_000,Balance(cash));
        Assert.Single(ledger.History());
    }

    [Fact]
    public void ManageDraftRejectsStaleAccountsWithoutReplacingTheOriginal()
    {
        var cash=Add(AccountKind.Wallet,1_000);
        var secondary=Add(AccountKind.HomeCash);
        var saved=ledger.SaveEntry("Draft",new(Kind.Expense,cash,300,Day));
        var split=new Posting(Kind.Split,cash,300,Day,Payments:[new(cash,200),new(secondary,100)]);
        ledger.DeleteAccount(ReadAccount(secondary));
        Assert.Throws<InvalidOperationException>(()=>ledger.SaveEntry("Draft",split,saved));
        Assert.Throws<InvalidOperationException>(()=>ledger.SaveEntry("Draft",new(Kind.Income,secondary,100,Day)));
        var debt=Add(AccountKind.Loan);
        ledger.UpdateAccount(ReadAccount(debt) with{Archived=true});
        Assert.Throws<InvalidOperationException>(()=>ledger.SaveEntry("Draft",new(Kind.PrincipalPaid,cash,100,Day,debt),saved));
        Assert.Equal(saved,Assert.Single(ledger.Library()));
    }

    [Fact]
    public void ManageRefundAndPurchaseInDependencyOrder()
    {
        var cash=Add(AccountKind.Wallet,1_000);
        var bought=ledger.Post(new(Kind.Expense,cash,400,Day));
        var returned=ledger.Post(new(Kind.Refund,cash,200,Day.AddDays(1),OriginalId:bought));
        Assert.Throws<InvalidOperationException>(()=>ledger.RemoveJournal(bought,"Refund pending"));
        ledger.RemoveJournal(returned,"Wrong refund");
        ledger.RemoveJournal(bought,"Wrong purchase");
        Assert.Equal(1_000,Balance(cash));
        Assert.Throws<InvalidOperationException>(()=>ledger.RestoreJournal(returned));
        var replacement=ledger.RestoreJournal(bought);
        Assert.Equal(600,Balance(cash));
        var refund=ledger.RestoreJournal(returned);
        Assert.Equal(replacement,ReadJournal(refund).Data.OriginalId);
        Assert.Equal(800,Balance(cash));
    }

    [Fact]
    public void ManageTransactionsKeepsReconciliationHistoryLinked()
    {
        var box=Add(AccountKind.MoneyBox,1_000,sealedBox:true);
        var cash=Add(AccountKind.Wallet);
        ledger.Reconcile(new(box,1_000,900,Day,"Shortage",Approve:true,Open:true,Distribute:[new(cash,300)]));
        var links=ledger.LinkedJournals();
        Assert.Equal(2,links.Count);
        foreach(var id in links)
        {
            Assert.Throws<InvalidOperationException>(()=>ledger.RemoveJournal(id,"Wrong"));
            Assert.Throws<InvalidOperationException>(()=>ledger.Correct(id,new(Kind.Income,cash,100,Day),"Wrong"));
        }
        Assert.Empty(ledger.Removed());
        Assert.Equal(600,Balance(box));
        Assert.Equal(300,Balance(cash));
    }

    [Fact]
    public void ManageTransfersSupportsPendingAndFeesButProtectsCompletedTransfers()
    {
        var cash=Add(AccountKind.Wallet,1_000);
        var bank=Add(AccountKind.Current);
        var sent=ledger.Post(new(Kind.Transfer,cash,990,Day,bank,10));
        var pending=ledger.Correct(sent,new(Kind.Pending,cash,970,Day,bank,20),"Held for review");
        Assert.Equal(10,Balance(cash));
        Assert.Equal(0,Balance(bank));
        ledger.RemoveJournal(pending,"Wrong date");
        Assert.Equal(1_000,Balance(cash));
        var restored=ledger.RestoreJournal(pending);
        ledger.Complete(restored,Day.AddHours(1));
        Assert.Throws<InvalidOperationException>(()=>ledger.RemoveJournal(restored,"Wrong"));
        Assert.Throws<InvalidOperationException>(()=>ledger.Correct(restored,new(Kind.Transfer,cash,400,Day,bank),"Wrong"));
        Assert.Equal(970,Balance(bank));
        Assert.Equal(10,Balance(cash));
    }
}
