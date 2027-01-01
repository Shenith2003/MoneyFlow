using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Theory]
    [InlineData(AccountKind.PiggyBank, 0)]
    [InlineData(AccountKind.PiggyBank, 300)]
    [InlineData(AccountKind.Loan, -900)]
    [InlineData(AccountKind.Current, 1200)]
    public void DeleteAccountRemovesOnlyUnusedAccountAndItsOpeningAndDoesNotRecycleIds(AccountKind kind, long amount)
    {
        var kept = Add(AccountKind.Wallet, 650);
        var id = Add(kind, amount);
        if (kind == AccountKind.Loan) ledger.AssignDebt(id, "Contact");
        var account = ReadAccount(id);
        ledger.Set("wallet", id.ToString());
        var last = ledger.History().Max(j => j.Id);
        Assert.Equal(AccountDeletionBlock.None, ledger.CheckAccountDeletion(account));
        ledger.DeleteAccount(account);
        Assert.Empty(ledger.Get("wallet"));
        Assert.Equal(kept, Assert.Single(ledger.Accounts()).Id);
        Assert.Equal(650, Assert.Single(ledger.History()).Data.Amount);
        if (kind == AccountKind.Loan) Assert.Empty(ledger.ContactDebts(Assert.Single(ledger.Contacts()).Id));
        var newId = Add(kind, amount == 0 ? 50 : amount);
        Assert.True(newId > id);
        Assert.True(ledger.History().Max(j => j.Id) > last);
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteAccount(account));
        Assert.Equal(2, new Ledger(path).Accounts().Count);
    }

    [Fact]
    public void DeleteAccountRechecksNamesBalancesAndZeroNetActivityUnderTheWriteLock()
    {
        var id = Add(AccountKind.Wallet, 100);
        var old = ReadAccount(id);
        ledger.UpdateAccount(old with { Name = "My own account" });
        Assert.Equal(AccountDeletionBlock.Changed, ledger.CheckAccountDeletion(old));
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteAccount(old));
        var account = ReadAccount(id);
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteAccount(account with { Balance = 0 }));
        Assert.Equal(AccountDeletionBlock.None, ledger.CheckAccountDeletion(account));
        var journal = ledger.Post(new(Kind.Expense, id, 100, Day));
        ledger.Reverse(journal, Day, "Incorrect");
        Assert.Equal(account, ReadAccount(id));
        Assert.Equal(AccountDeletionBlock.History, ledger.CheckAccountDeletion(account));
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteAccount(account));
        Assert.Equal(3, ledger.History().Count);
    }

    [Fact]
    public void DeleteAccountProtectsOpeningReceiptsZeroCountsAllocationHistoryAndStoppedPlans()
    {
        var cash = Add(AccountKind.Wallet, 300);
        ledger.Attach(Assert.Single(ledger.History()).Id, new("memo.pdf", [1]));
        var box = Add(AccountKind.PiggyBank);
        ledger.Reconcile(new(box, 0, 0, Day));
        var shared = Add(AccountKind.Current);
        ledger.SetShares(shared, new Dictionary<long,int>{{ledger.CreateProfile("Other", false), 500}});
        ledger.SetShares(shared, new Dictionary<long,int>());
        foreach (long id in new[]{cash, box, shared})
        {
            var account = ReadAccount(id);
            Assert.Equal(AccountDeletionBlock.History, ledger.CheckAccountDeletion(account));
            Assert.Throws<InvalidOperationException>(() => ledger.DeleteAccount(account));
        }
        var saving = Add(AccountKind.Savings);
        var plans = new Planner(ledger);
        var goal = plans.Add(new(PlanType.Goal, "Trip", profile, "LKR", new(Day, 500), [saving]));
        plans.Cancel(goal);
        Assert.Equal(AccountDeletionBlock.Plan, ledger.CheckAccountDeletion(ReadAccount(saving)));
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteAccount(ReadAccount(saving)));
    }

    [Fact]
    public void DeleteAccountProtectsAllSavedReferencesIncludingFundingSplits()
    {
        var id = Add(AccountKind.Wallet, 100);
        var other = Add(AccountKind.Current);
        var account = ReadAccount(id);
        Posting[] posts = [
            new(Kind.Income, id, 1, Day),
            new(Kind.Transfer, other, 1, Day, id),
            new(Kind.Split, other, 2, Day, Payments:[new(other,1), new(id,1)]),
            new(Kind.Refund, other, 1, Day, OriginalId:Assert.Single(ledger.History()).Id)
        ];
        foreach (var posting in posts)
        {
            ledger.SaveLibrary([new("test", "Draft", posting)]);
            Assert.Equal(AccountDeletionBlock.Library, ledger.CheckAccountDeletion(account));
            Assert.Throws<InvalidOperationException>(() => ledger.DeleteAccount(account));
        }
        ledger.SaveLibrary([]);
        ledger.DeleteAccount(account);
        Assert.Equal(other, Assert.Single(ledger.Accounts()).Id);
    }

    [Fact]
    public void DeleteAccountPreservesLoanWithOnlyAnInterestPaymentEvenAfterScheduleRemoval()
    {
        var cash = Add(AccountKind.Wallet, 100);
        var planner = new Planner(ledger);
        var loan = planner.StartLoan(new(PlanType.Loan, "Person", profile, "LKR", new(Day, 500), [],
            Principal:500), Start, AccountKind.Loan, null, "existing");
        var plan = Assert.Single(planner.All());
        var debt = ReadAccount(Assert.Single(plan.AccountIds));
        planner.Repay(loan, cash, 0, 40, Day, "interest");
        planner.Delete(plan);
        Assert.Equal(AccountDeletionBlock.History, ledger.CheckAccountDeletion(debt));
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteAccount(debt));
        Assert.Equal(60, Balance(cash));
    }

    [Fact]
    public void DeleteContactRequiresReviewOfAllCurrenciesArchivedAccountsAndCurrentReplacement()
    {
        var loan = Add(AccountKind.Loan, -400);
        var usd = Add(AccountKind.Receivable, 900, currency:"USD");
        ledger.AssignDebt(loan, "Original");
        var original = Assert.Single(ledger.Contacts());
        var first = ledger.ContactDebts(original.Id);
        ledger.AssignDebt(usd, "Original");
        ledger.UpdateAccount(ReadAccount(usd) with { Archived = true });
        var next = ledger.SaveContact(new(profile, "Another", "Customer", ""));
        var replacement = ledger.Contacts().Single(c => c.Id == next);
        var other = ledger.CreateProfile("Work", true);
        ledger.SaveContact(new(other, "Another", "Personal", ""));
        var links = ledger.ContactDebts(original.Id);
        Assert.Equal(new[] { loan, usd }, links);
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteContact(original));
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteContact(original, replacement, first));
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteContact(original, original, links));
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteContact(original, Assert.Single(ledger.Contacts(other)), links));
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteContact(original, replacement with { Name = "Stale" }, links));
        Assert.Equal(links, ledger.ContactDebts(original.Id));
        ledger.DeleteContact(original, replacement, links);
        Assert.Equal(replacement, Assert.Single(ledger.Contacts(profile)));
        Assert.Equal(links, ledger.ContactDebts(next));
        Assert.Equal(400, Assert.Single(ledger.DebtGroups(profile, "LKR")).ToPay);
        Assert.Equal(900, Assert.Single(ledger.DebtGroups(profile, "USD")).ToReceive);
    }

    [Fact]
    public void DeleteContactRejectsStaleEditsAndKeepsPastPayeesAndIdBoundaries()
    {
        var account = Add(AccountKind.Wallet);
        var id = ledger.SaveContact(new(profile, "Customer", "Personal", ""));
        var old = Assert.Single(ledger.Contacts());
        ledger.Post(new(Kind.Income, account, 30, Day, Party:old.Name));
        ledger.SaveContact(old with { Name = "CUSTOMER" });
        Assert.Throws<InvalidOperationException>(() => ledger.DeleteContact(old));
        ledger.DeleteContact(Assert.Single(ledger.Contacts()));
        Assert.Empty(ledger.Contacts());
        Assert.Equal(old.Name, Assert.Single(ledger.History()).Data.Party);
        Assert.True(ledger.SaveContact(old with { Id=0 }) > id);
    }
}
