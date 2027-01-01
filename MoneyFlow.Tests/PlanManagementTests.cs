using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void BudgetEditsAndRestoresRespectPeriodUniquenessAndRevisions()
    {
        var planner = new Planner(ledger);
        var draft = new Plan(PlanType.Budget,"Food",profile,"LKR",new(Day,1_000,Cycle.Monthly),[],"Food");
        var id = planner.Add(draft);
        Plan Read() => planner.All().Single(p=>p.Id==id);
        var old = Read();
        planner.Edit(old with { Name = "Market", Schedule = new(Day,2_000,Cycle.Yearly), Carry = true, Reminder = false });
        var revised = Read();
        Assert.Equal(new Schedule(Start,2_000,Cycle.Yearly),revised.Schedule);
        Assert.True(revised.Carry);
        Assert.False(revised.Reminder);
        Assert.Throws<InvalidOperationException>(()=>planner.Edit(old));
        Assert.Throws<InvalidOperationException>(()=>planner.Delete(old));
        Assert.Throws<ArgumentException>(()=>planner.Cancel(old));
        var other = planner.Add(draft);
        Assert.Throws<ArgumentException>(()=>planner.Edit(revised with { Schedule = draft.Schedule }));
        planner.Cancel(revised);
        var stopped = Read();
        var conflict = planner.Add(draft with { Schedule = revised.Schedule });
        Assert.Throws<ArgumentException>(()=>planner.Restore(stopped));
        planner.Delete(planner.All().Single(x=>x.Id==conflict));
        planner.Restore(stopped);
        Assert.True(Read().Active);
        Assert.Throws<InvalidOperationException>(()=>planner.Delete(stopped));
        planner.Delete(Read());
        Assert.Equal(other, Assert.Single(planner.All()).Id);
        Assert.Empty(ledger.History());
    }

    [Fact]
    public void EditingAndDeletingAGoalOnlyChangesItsLinks()
    {
        var planner = new Planner(ledger);
        var bank = Add(AccountKind.Savings,1_000);
        var wallet = Add(AccountKind.Wallet,3_000);
        var foreign = Add(AccountKind.Wallet,2_000,"Travel",currency:"USD");
        var other = Add(AccountKind.Savings,1_500,"Studio",owner:ledger.CreateProfile("Other",true));
        planner.Add(new(PlanType.Goal,"Trip",profile,"LKR",new(Start,4_000),[wallet,bank]));
        var old = Assert.Single(planner.All());
        foreach (var invalid in new[] { foreign,other })
            Assert.Throws<ArgumentException>(()=>planner.Edit(old with { Name = "Bad", AccountIds = [bank,invalid] }));
        Assert.Equal("Trip",Assert.Single(planner.All()).Name);
        Assert.Equal(2,Assert.Single(planner.All()).AccountIds.Count);
        planner.Edit(old with { Name = "Save", AccountIds = [bank], Schedule = new(Day,5_000) });
        var revised = Assert.Single(planner.All());
        var goal = Planner.Goal(revised,ledger.Accounts(),ledger.History(),Day);
        Assert.Equal(4_000,goal.Remaining);
        planner.Delete(revised);
        Assert.Empty(planner.All());
        Assert.Equal(1_000,Balance(bank));
        Assert.Equal(3_000,Balance(wallet));
        Assert.Equal(4,ledger.History().Count);
    }

    [Fact]
    public void StoppedChallengesCanBeRestoredOrDeletedWithoutAffectingDeposits()
    {
        var planner = new Planner(ledger);
        var jar = Add(AccountKind.CoinJar);
        var wallet = Add(AccountKind.Wallet,3_000);
        ledger.Post(new(Kind.Transfer,wallet,500,Day,jar));
        var initial = new Plan(PlanType.Challenge,"Jar",profile,"LKR",new(Start,400,Cycle.Monthly),[jar]);
        planner.Add(initial);
        var old = Assert.Single(planner.All());
        planner.Edit(old with { Schedule = new(Day,500,Cycle.Weeks52), Reminder = false });
        var revised = Assert.Single(planner.All());
        Assert.Equal(1,planner.Progress(revised,ReadAccount(jar),Day).Streak);
        planner.Cancel(revised);
        var stopped = Assert.Single(planner.All());
        planner.Add(initial);
        Assert.Throws<ArgumentException>(()=>planner.Restore(stopped));
        planner.Delete(planner.All().Single(x=>x.Active));
        planner.Restore(stopped);
        Assert.True(Assert.Single(planner.All()).Active);
        planner.Delete(Assert.Single(planner.All()));
        Assert.Equal(500,Balance(jar));
        Assert.Equal(2_500,Balance(wallet));
    }

    [Fact]
    public void DeletingInstallmentsKeepsPostedPaymentsAndRetiresThePlanId()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet,10_000);
        var draft = new Plan(PlanType.Bill,"Phone",profile,"LKR",new(Start,3_000,Cycle.Monthly),[],
            Provider:"KOKO Pay",Installments:3);
        var id = planner.Add(draft);
        var old = Assert.Single(planner.All());
        var payment = planner.Pay(id,Start,wallet,700,Day,"first",900);
        Assert.Throws<InvalidOperationException>(()=>planner.Delete(old));
        planner.Cancel(Assert.Single(planner.All()));
        var stopped = Assert.Single(planner.All());
        planner.Restore(stopped);
        Assert.Equal(200,Assert.Single(planner.Due(null,Day)).Remaining);
        planner.Delete(Assert.Single(planner.All()));
        Assert.Empty(planner.Due(null,Day));
        Assert.Empty(planner.Payments());
        Assert.False(planner.HasBillAmounts(id));
        Assert.Equal(700,ReadJournal(payment).Data.Amount);
        Assert.Equal(9_300,Balance(wallet));
        var reopened = new Planner(new Ledger(path));
        Assert.True(reopened.Add(draft)>id);
        Assert.Equal(1_000,Assert.Single(reopened.Due(null,Day)).Remaining);
        Assert.Throws<InvalidOperationException>(()=>planner.Delete(old));
    }

    [Fact]
    public void UnlinkingAnExpensePreservesInvoiceAndLetsUserCorrectItsBill()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet,10_000);
        var draft = new Plan(PlanType.Subscription,"Internet",profile,"LKR",new(Start,2_000,Cycle.Monthly),[]);
        var first = planner.Add(draft);
        var second = planner.Add(draft with { Name = "Water" });
        var expense = ledger.Post(new(Kind.Expense,wallet,600,Day));
        planner.Link(first,Start,expense,1_700);
        var linked = planner.All().Single(p=>p.Id==first);
        Assert.Throws<ArgumentException>(()=>planner.UnlinkPayment(planner.All().Single(p=>p.Id==second),expense));
        planner.UnlinkPayment(linked,expense);
        Assert.Throws<InvalidOperationException>(()=>planner.Delete(linked));
        planner.Link(second,Start,expense);
        var totals = planner.Due(null,Day).ToDictionary(d=>d.Plan.Id,d=>d.Remaining);
        Assert.Equal(1_700,totals[first]);
        Assert.Equal(1_400,totals[second]);
        Assert.Equal(9_400,Balance(wallet));
        Assert.Equal(2,ledger.History().Count);
    }

    [Fact]
    public void LoanTermsDoNotRewritePrincipalPaymentsOrInterestWhenDeleted()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet,10_000);
        var draft = new Plan(PlanType.Loan,"Lender",profile,"LKR",new(Day,1_000,Cycle.Monthly),[],Principal:3_000);
        var id = planner.StartLoan(draft,Start,AccountKind.Loan,wallet,"start");
        var original = Assert.Single(planner.All());
        long account = original.AccountIds.Single();
        planner.Repay(id,wallet,500,50,Day,"partial");
        Assert.Throws<ArgumentException>(()=>planner.Edit(original with { Principal = 8_000 }));
        Assert.Throws<ArgumentException>(()=>planner.Edit(original with { AccountIds = [wallet] }));
        Assert.Throws<ArgumentException>(()=>planner.Edit(original with { Schedule = new(Start.AddDays(-1),3_000) }));
        Assert.Throws<ArgumentException>(()=>planner.Edit(original with { Schedule = new(Day,3_001,Cycle.Monthly) }));
        planner.Edit(original with { Schedule = new(Day,500,Cycle.CustomDays,Interval:14), Reminder = false, Notes = "New terms" });
        var revised = Assert.Single(planner.All());
        Assert.Equal("New terms",revised.Notes);
        Assert.False(revised.Reminder);
        Assert.Equal(Day.AddDays(14),Assert.Single(planner.Due(null,Day)).Date);
        planner.Delete(revised);
        Assert.Empty(planner.Due(null,Day));
        Assert.Equal(-2_500,Balance(account));
        Assert.Equal(12_450,Balance(wallet));
        var archived = planner.RetiredLoanReference(account);
        Assert.Equal($"Loan/{id}",archived);
        Assert.Equal(50,ledger.History().Single(j=>j.Data.Kind==Kind.InterestExpense && j.Data.Plan==archived).Data.Amount);
        Assert.True(planner.StartLoan(draft,Start,AccountKind.Loan,wallet,"again")>id);
        Assert.Equal(2,Assert.Single(ledger.DebtGroups(profile,"LKR")).Accounts.Count);
    }
}
