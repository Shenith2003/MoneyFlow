using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public class PlansTests : IDisposable
{
    private readonly string file = Path.Combine(Path.GetTempPath(), $"MoneyFlow-Plans-{Guid.NewGuid():N}.db");
    private readonly Ledger db;
    private readonly Planner planner;
    private readonly long profile, cash;
    private readonly DateTime day = new(2024, 1, 31);
    public PlansTests()
    {
        db = new(file);
        planner = new(db);
        profile = db.CreateProfile("A",false);
        cash = db.CreateAccount(new("Cash",AccountKind.Wallet,profile, Created:day),100_000);
    }

    public void Dispose()
    {
        try { db.Verify(); }
        finally { File.Delete(file); File.Delete(file + ".dpapi"); }
    }

    private Plan Bill() => new(PlanType.Subscription,"Internet",profile,"LKR",new(day,3500,Cycle.Monthly),[],"Services");

    [Fact]
    public void MonthEndScheduleIsAnchoredToTheOriginalDay()
    {
        var monthly = Bill().Schedule;
        Assert.Equal([31,29,31,30],monthly.Until(new(2024,4,30)).Select(x=>x.Due.Day));
        Assert.Equal(42000,monthly.AnnualRate);
        Assert.Throws<ArgumentException>(()=>new Schedule(day,0).Validate());
        Assert.Throws<ArgumentException>(()=>new Schedule(day,5,Cycle.CustomDays,Interval:0).Validate());
    }

    [Fact]
    public void ScheduledBillsAreNotExpensesAndLinkOnlyOnce()
    {
        long id = planner.Add(Bill());
        Assert.Single(db.History());
        Assert.Equal(3500,Assert.Single(planner.Due(null,day)).Remaining);
        long payment = db.Post(new(Kind.Expense,cash,2000,day,Category:"Services"));
        planner.Link(id,day,payment);
        Assert.Throws<ArgumentException>(()=>planner.Link(id,day,payment));
        Assert.Equal(1500,Assert.Single(planner.Due(profile,day)).Remaining);
        Assert.Throws<ArgumentException>(()=>planner.Pay(id,day,cash,1600,day,"invalid",discount:-1));
        Assert.Equal(2,db.History().Count);
        long last = planner.Pay(id,day,cash,1500,day,"complete");
        Assert.Equal(day.AddMonths(1),Assert.Single(planner.Due(profile,day)).Date);
        Assert.Equal(96500,db.Accounts().Single().Balance);
        db.Reverse(last,day,"correction");
        Assert.Equal(1500,Assert.Single(planner.Due(profile,day)).Remaining);
        planner.Cancel(id);
        var reopened = new Planner(new(file));
        Assert.Empty(reopened.Due(null,day.AddMonths(4)));
        Assert.Throws<ArgumentException>(()=>reopened.Pay(id,day,cash,1500,day,"closed"));
        Assert.Equal(2,reopened.Payments().Count);
        Assert.True(reopened.Payments().Single(p=>p.JournalId==last).Reversed);
    }

    [Fact]
    public void WrongProfileAndWrongCurrencyAreRejectedBeforePosting()
    {
        long foreign = db.CreateAccount(new("Travel",AccountKind.Wallet,profile,"USD",Created:day),10_000);
        long other = db.CreateProfile("Business",true);
        long bank = db.CreateAccount(new("Bank",AccountKind.Current,other,Created:day),10_000);
        long id = planner.Add(Bill());
        Assert.Throws<ArgumentException>(()=>planner.Pay(id,day,bank,1000,day,"x"));
        Assert.Throws<ArgumentException>(()=>planner.Pay(id,day,foreign,1000,day,"y"));
        Assert.Throws<ArgumentException>(()=>planner.Add(new(PlanType.Goal,"Car",profile,"LKR",new(day,50000),[cash,foreign])));
        Assert.Single(planner.All());
        Assert.Empty(planner.Payments());
        Assert.Equal(3,db.History().Count);
    }

    [Fact]
    public void CardPaymentAndReversalRespectStatementCutoffAndDoNotDoublePost()
    {
        long card = db.CreateAccount(new("Credit",AccountKind.CreditCard,profile,Created:day));
        long id = planner.Add(Bill());
        long journal = planner.Pay(id,day,card,3500,day,"one");
        Assert.Throws<ArgumentException>(()=>planner.Pay(id,day,card,3500,day,"one"));
        Assert.Throws<InvalidOperationException>(()=>planner.Pay(id,day,card,3500,day,"stale",expectedRevision:0));
        Assert.Throws<ArgumentException>(()=>planner.Pay(id,day.AddMonths(1),card,3500,DateTime.Today.AddDays(1),"future"));
        Assert.Equal(Kind.CardPurchase,db.History().Single(j=>j.Id==journal).Data.Kind);
        Assert.Equal(-3500,db.Accounts().Single(a=>a.Id==card).Balance);
        db.Reverse(journal,day.AddDays(1),"voided");
        Assert.Equal(day.AddMonths(1),Assert.Single(planner.Due(null,day)).Date);
        Assert.Equal(day,Assert.Single(planner.Due(null,day.AddDays(1))).Date);
        Assert.Single(planner.Payments());
        Assert.Equal(0,db.Accounts().Single(a=>a.Id==card).Balance);
    }

    [Fact]
    public void LoanPrincipalAndInterestAreAtomicAndDisplayedSeparately()
    {
        Plan loan = new(PlanType.Loan,"Business advance",profile,"LKR",new(day.AddMonths(1),10000,Cycle.Monthly),[],Principal:25000);
        long id = planner.StartLoan(loan,day,AccountKind.Loan,cash,"borrow");
        Assert.Equal(100_000,db.Accounts().Sum(a=>a.Balance));
        Assert.Equal(10000,Assert.Single(planner.Due(null,day)).Remaining);
        Assert.Throws<InvalidOperationException>(()=>planner.Repay(id,cash,1000,125000,day,"too much"));
        Assert.Equal(2,db.History().Count);
        planner.Repay(id,cash,16000,500,day,"partial");
        planner.Repay(id,cash,16000,500,day,"partial");
        var due = Assert.Single(planner.Due(null,day));
        Assert.Equal(loan.Schedule.Start.AddMonths(1),due.Date);
        Assert.Equal(4000,due.Remaining);
        Assert.Equal(-9000,db.Accounts().Single(a=>a.Kind==AccountKind.Loan).Balance);
        Assert.Equal(500,db.History().SelectMany(x=>x.Entries).Where(x=>x.Bucket=="Expense").Sum(x=>x.Amount));
        planner.Repay(id,cash,9000,0,day,"final");
        Assert.Empty(planner.Due(null,day));
        Assert.Equal(99500,db.Accounts().Sum(x=>x.Balance));
    }

    [Fact]
    public void FailedLendingRollsBackAccountAndSchedule()
    {
        Plan loan = new(PlanType.Loan,"Customer",profile,"LKR",new(day,200_000),[],Principal:200_000);
        Assert.Throws<InvalidOperationException>(()=>planner.StartLoan(loan,day,AccountKind.Receivable,cash,"insufficient"));
        Assert.Empty(planner.All());
        Assert.Single(db.Accounts());
        long id = planner.StartLoan(loan,day,AccountKind.Receivable,null,"existing");
        planner.Repay(id,cash,150000,500,day,"received");
        Assert.Equal(50000,Assert.Single(planner.Due(null,day)).Remaining);
        Assert.Equal(-500,db.History().SelectMany(j=>j.Entries).Where(e=>e.Bucket=="Income").Sum(e=>e.Amount));
    }

    [Fact]
    public void PositiveBudgetCarryUsesNetCategoryExpenseOnly()
    {
        Plan budget = new(PlanType.Budget,"Food",profile,"LKR",new(day,10000,Cycle.Monthly),[],"Food",Carry:true);
        planner.Add(budget);
        Assert.Throws<ArgumentException>(()=>planner.Add(budget));
        var saved = Assert.Single(planner.All());
        var buy = db.Post(new(Kind.Expense,cash,3000,day,Category:"food"));
        db.Post(new(Kind.Refund,cash,500,day,OriginalId:buy));
        db.Post(new(Kind.Expense,cash,1000,day,Category:"Household"));
        db.Post(new(Kind.Expense,cash,18000,day.AddMonths(1),Category:"FOOD"));
        var result = Planner.Budget(saved,day.AddMonths(1),db.History());
        Assert.Equal(7500,result.BroughtForward);
        Assert.Equal(-500,result.Remaining);
        Assert.Equal(0,Planner.Budget(saved,day.AddMonths(2),db.History()).BroughtForward);
    }

    [Fact]
    public void GoalsUseLinkedAssetsAndExcludeTransfersBetweenThem()
    {
        long jar = db.CreateAccount(new("Jar",AccountKind.CoinJar,profile,Created:day));
        long bank = db.CreateAccount(new("Bank",AccountKind.Savings,profile,Created:day));
        planner.Add(new(PlanType.Goal,"Laptop",profile,"LKR",new(day,10000),[jar,bank]));
        db.Post(new(Kind.Transfer,cash,5000,day,jar));
        db.Post(new(Kind.Transfer,jar,2000,day,bank));
        var goal = Planner.Goal(Assert.Single(planner.All()),db.Accounts(),db.History(),day);
        Assert.Equal(5000,goal.Balance);
        Assert.Equal(5000,goal.Remaining);
        Assert.Equal(5000,Assert.Single(goal.History).Amount);
        Assert.Equal(100_000,db.Accounts().Sum(a=>a.Balance));
    }

    [Fact]
    public void PhysicalChallengeMeasuresActualDepositsWithoutPosting()
    {
        long jar = db.CreateAccount(new("Jar",AccountKind.CoinJar,profile,Created:day,Target:10000));
        Plan challenge = new(PlanType.Challenge,"52 weeks",profile,"LKR",new(day,100,Cycle.Weeks52),[jar]);
        planner.Add(challenge);
        Assert.Throws<ArgumentException>(()=>planner.Add(challenge));
        Assert.Equal(52,challenge.Schedule.Until(day.AddYears(3)).Count());
        Assert.Equal(137800,challenge.Schedule.Until(day.AddYears(3)).Sum(x=>x.Amount));
        db.Post(new(Kind.Transfer,cash,100,day,jar));
        db.Post(new(Kind.Transfer,cash,300,day.AddDays(15),jar));
        var progress = Planner.Challenge(challenge,db.Accounts().Single(a=>a.Id==jar),db.History(),day.AddDays(17));
        Assert.Equal(600,progress.Expected);
        Assert.Equal(400,progress.Actual);
        Assert.Equal(1,progress.Missed);
        Assert.Equal(1,progress.Streak);
        Assert.Equal(3,db.History().Count);
    }

    [Fact]
    public void ChallengeProjectionExcludesValuationsAndReversalsAndRespectsEndDate()
    {
        long jar = db.CreateAccount(new("Envelope",AccountKind.Envelope,profile,Created:day),50);
        var until = day.AddDays(23);
        Plan challenge = new(PlanType.Challenge,"Ten days",profile,"LKR",
            new(day,100,Cycle.CustomDays,until,10,Increase:25),[jar]);
        long id = planner.Add(challenge);
        db.Post(new(Kind.Adjustment,jar,300,day,Notes:"count"));
        long voided = db.Post(new(Kind.Transfer,cash,100,day,jar));
        db.Reverse(voided,day.AddDays(3),"returned");
        db.Post(new(Kind.Transfer,cash,125,day.AddDays(10),jar));
        db.Post(new(Kind.Transfer,cash,150,day.AddDays(20),jar));
        db.Post(new(Kind.Transfer,cash,150,day.AddDays(27),jar));
        var jarAccount = db.Accounts().Single(a=>a.Id==jar);
        var projected = planner.Progress(challenge,jarAccount,day.AddDays(30));
        Assert.Equal(375,projected.Expected);
        Assert.Equal(275,projected.Actual);
        Assert.Equal(2,projected.Streak);
        Assert.Equal(1,projected.Missed);
        Assert.Equal(100,planner.Progress(challenge,jarAccount,day).Actual);
        planner.Cancel(id);
        planner.Add(challenge with { Schedule=new(until.AddDays(1),200,Cycle.Monthly) });
        Assert.Single(planner.All(),x=>x.Active);
    }

    [Fact]
    public void ValuationUsesAuditableDeltaAndChecksStaleBalance()
    {
        long car = db.CreateAccount(new("Vehicle",AccountKind.Vehicle,profile,Created:day),20_000);
        var original = db.Accounts().Single(a=>a.Id==car);
        planner.Revalue(original,15_000,true,"Appraisal","valuation");
        Assert.Throws<InvalidOperationException>(()=>planner.Revalue(original,14000,false,"Stale","stale"));
        Assert.Equal(15000,db.Accounts().Single(a=>a.Id==car).Balance);
        Assert.Equal(20000,db.Accounts(day).Single(a=>a.Id==car).Balance);
        Assert.Equal(-5000,db.History().Single(j=>j.Data.Kind==Kind.Valuation).Data.Amount);
        Assert.DoesNotContain(db.History().SelectMany(j=>j.Entries),e=>e.Bucket is "Expense" or "Income");
    }
}
