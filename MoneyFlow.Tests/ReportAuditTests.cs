using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    // Expected amounts are independent scenario totals in minor units. Use the
    // same bounded SQLite snapshot and monthly calculations as the report view.
    [Fact]
    public void ReportAuditLeapDayAndPartialMonthReconcileDebtCashAndRestrictedSavings()
    {
        var from = new DateTime(2024, 2, 29, 13, 0, 0);
        var march = new DateTime(2024, 3, 1);
        var end = march.AddHours(2);
        long Open(AccountKind kind, long amount, bool restricted = false, bool closedBox = false) =>
            ledger.CreateAccount(new(kind.ToString(), kind, profile, Created: from.AddDays(-2),
                Restricted: restricted, Sealed: closedBox), amount);
        long wallet = Open(AccountKind.Wallet, 10_000);
        long savings = Open(AccountKind.Savings, 1_000, restricted: true);
        Open(AccountKind.MoneyBox, 2_000, closedBox: true);
        long loan = Open(AccountKind.Loan, -3_000);
        ledger.Post(new(Kind.Income, wallet, 125, from.AddTicks(-1)));
        var purchase = ledger.Post(new(Kind.Expense, wallet, 300, from));
        ledger.Post(new(Kind.SavingsDeposit, wallet, 1_000, march.AddTicks(-1), savings, Fee: 10));
        ledger.Post(new(Kind.PrincipalPaid, wallet, 700, march, loan, Fee: 3));
        ledger.Post(new(Kind.InterestExpense, wallet, 45, march.AddHours(1)));
        ledger.Reverse(purchase, end, "Returned order");
        ledger.Post(new(Kind.Income, wallet, 777, end.AddTicks(1)));

        var snapshot = new Ledger(path).Snapshot(from, end);
        var totals = Summary.Calculate(new(profile, "LKR"), snapshot.Accounts, snapshot.History);
        // Wallet closes at 10,000 + 125 - 300 - 1,010 - 703 - 45 + 300.
        Assert.Equal((8_367L, 12_367L, 2_300L, 10_067L),
            (totals.Available, totals.Assets, totals.Liabilities, totals.Net));
        Assert.Equal((0L, 58L), (totals.Income, totals.Expenses));
        Assert.Equal(5, totals.Journals.Count);
        Assert.Equal(new[]
        {
            new MonthPoint(march, end, 0, -252, -448, 10_067, 4_000),
            new MonthPoint(from, march.AddTicks(-1), 0, 310, -310, 9_815, 4_000)
        }, Analytics.Months(totals, from, end));
        var february = ledger.Snapshot(from, march.AddTicks(-1));
        Assert.False(february.History.Single(j => j.Id == purchase).Reversed);
        Assert.True(snapshot.History.Single(j => j.Id == purchase).Reversed);
    }

    [Fact]
    public void ReportAuditCrossProfileSplitRefundAndFeeReconcileToCombinedReport()
    {
        var studio = ledger.CreateProfile("Studio", true);
        long wallet = Add(AccountKind.Wallet, 10_000);
        long till = Add(AccountKind.BusinessCash, 5_000, owner: studio);
        long card = Add(AccountKind.CreditCard, owner: studio);
        var invoice = ledger.Post(new(Kind.Split, wallet, 3_000, Day,
            Payments: [new(wallet, 1_200), new(till, 1_800)],
            Categories: [new("Supplies / Paper", 1_500), new("Supplies / Ink", 1_500)]));
        ledger.Post(new(Kind.Refund, card, 400, Day.AddHours(1), OriginalId: invoice));
        ledger.Post(new(Kind.Transfer, wallet, 600, Day.AddHours(2), till, Fee: 9));

        var snapshot = ledger.Snapshot(Day, Day.AddHours(2));
        Summary Report(long? owner, long? account = null) =>
            Summary.Calculate(new(owner, "LKR", account), snapshot.Accounts, snapshot.History);
        var business = Report(studio);
        var personal = Report(profile);
        var all = Report(null);
        Assert.Equal((1_209L, 8_191L), (personal.Expenses, personal.Net));
        Assert.Equal((1_400L, 4_200L, 3_800L), (business.Expenses, business.Net, business.Available));
        Assert.Equal((2_609L, 12_391L), (all.Expenses, all.Net));
        Assert.Equal(0, all.Income);
        Assert.Equal(0, all.Liabilities);
        Assert.Equal(400, Report(studio, card).Assets);
        Assert.Equal(-400, Report(studio, card).Expenses);
        Assert.Equal(1_800, Report(studio, till).Expenses);
        Assert.Equal(9, personal.Flows.Single(e => e.Category == "Transfer fee").Amount);
        // Studio funded the last 300 of Paper and all Ink. The refund consumes
        // 300 of Paper and then 100 of Ink, independently of the other owner.
        Assert.Equal(0, business.Flows.Where(e => e.Category == "Supplies / Paper").Sum(e => e.Amount));
        Assert.Equal(1_400, business.Flows.Where(e => e.Category == "Supplies / Ink").Sum(e => e.Amount));
        Assert.Equal(2_600, all.Flows.Where(e => CategoryFilter.Matches(e.Category, "Supplies")).Sum(e => e.Amount));
    }

    [Theory]
    [InlineData(99, 0, 1)]
    [InlineData(102, 2, 0)]
    public void ReportAuditFxRoundToEvenAndReversalStayInTheirOwnCurrency(
        long proceeds, long gain, long loss)
    {
        long source = Add(AccountKind.Current, 100_000);
        long target = Add(AccountKind.ForeignCurrency, 250, currency: "USD");
        var before = new DateTime(2026, 1, 31, 23, 59, 59);
        var after = before.AddSeconds(1);
        // 30,000 x .00335 = 100.5. Half to even quotes 100 units.
        long exchange = ledger.Post(new(Kind.Exchange, source, 30_000, before, target,
            Fee: 39, Rate: .00335m, Received: proceeds));
        ledger.Reverse(exchange, after, "Exchange returned");
        var snapshot = ledger.Snapshot(before, after);
        IReadOnlyList<MonthPoint> Months(string currency)
        {
            var report = Summary.Calculate(new(profile, currency), snapshot.Accounts, snapshot.History);
            return Analytics.Months(report, before, after);
        }
        Assert.Equal(new[]
        {
            new MonthPoint(after, after, 0, -39, 30_039, 100_000, 0),
            new MonthPoint(before, after.AddTicks(-1), 0, 39, -30_039, 69_961, 0)
        }, Months("LKR"));
        Assert.Equal(new[]
        {
            new MonthPoint(after, after, -gain, -loss, -proceeds, 250, 0),
            new MonthPoint(before, after.AddTicks(-1), gain, loss, proceeds, 250 + proceeds, 0)
        }, Months("USD"));
    }

    [Fact]
    public void ReportAuditHistoricalBillStatusUsesStatementCutoffAndDoesNotProjectFutureDelinquency()
    {
        var bill = new Plan(PlanType.Bill, "Water", profile, "LKR", new(Day, 1_000), []);
        var partial = new BillCycle(bill, Day, 350);
        Assert.Equal("Partially paid", partial.Status(Day.AddDays(2), Finance.End(Day)));
        Assert.Equal("Partially paid · overdue", partial.Status(Day.AddDays(2), Day.AddDays(1)));
        Assert.Equal("Partially paid", partial.Status(Day, Day.AddDays(10)));
        Assert.Equal("Paid", (partial with { Paid = 1_000 }).Status(Day.AddDays(2), Day));
        Assert.Equal("Cancelled", (partial with { Plan = bill with { CancelledAt = Day } })
            .Status(Day.AddDays(2), Day));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void ReportAuditBillCannotBeOverpaidBeforeAnExistingReversal(int offset, bool link)
    {
        var plans = new Planner(ledger);
        long wallet = Add(AccountKind.Wallet, 10_000);
        var id = plans.Add(new(PlanType.Bill, "Water", profile, "LKR", new(Start, 1_000), []));
        var initial = plans.Pay(id, Start, wallet, 700, Day, "first");
        var reversed = Day.AddDays(2);
        ledger.Reverse(initial, reversed, "Returned payment");
        var proposed = Start.AddDays(offset);
        if (link)
        {
            var expense = ledger.Post(new(Kind.Expense, wallet, 301, proposed));
            Assert.Throws<ArgumentException>(() => plans.Link(id, Start, expense));
            Assert.Equal(9_699, Balance(wallet));
        }
        else
        {
            Assert.Throws<ArgumentException>(() => plans.Pay(id, Start, wallet, 301, proposed, "excess"));
            Assert.Equal(10_000, Balance(wallet));
        }
        Assert.Single(plans.Payments());
        plans.Pay(id, Start, wallet, 300, proposed, "partial");
        plans.Pay(id, Start, wallet, 700, reversed, "replacement");
        var bill = Assert.Single(plans.All());
        long Left(DateTime asOf) =>
            Assert.Single(plans.Cycles(bill, asOf, plans.Payments(asOf))).Remaining;
        Assert.Equal(0, Left(reversed.AddTicks(-1)));
        Assert.Equal(0, Left(reversed));
    }
}
