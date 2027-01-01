using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Theory]
    [InlineData(250, 50, 70)]
    [InlineData(190, 0, 10)]
    public void InstallmentPreviewRecalculatesCreditWhenAnEarlierUnpricedDateChanges(
        long advance, long originalCredit, long revisedCredit)
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 1_000);
        var id = planner.Add(new(PlanType.Bill, "Phone", profile, "LKR",
            new(Start, 300, Cycle.Monthly), [], Provider: "KOKO Pay", Installments: 3));
        planner.Pay(id, Start, wallet, advance, Day, "advance");
        var third = BillRows(planner, id, 3).Last();
        Assert.Equal(originalCredit, third.CreditIn);
        var preview = planner.PreviewInstallment(third, planner.Payments());
        Assert.Throws<ArgumentException>(() => preview(201));
        var revised = preview(120);
        Assert.Equal(revisedCredit, revised.CreditIn);
        Assert.Equal(120 - revisedCredit, revised.Remaining);
        Assert.Equal(third, preview(100));
        Assert.Equal(100, BillRows(planner, id, 3)[1].Amount);
        Assert.Single(planner.Payments());
        planner.Pay(id, third.Date, wallet, revised.Remaining, Day, "complete", 120, third.Plan.Revision);
        var rows = BillRows(planner, id, 3);
        Assert.Equal(80, rows[1].Amount);
        Assert.Equal(revisedCredit, rows[2].CreditIn);
        Assert.Equal(0, rows[2].Remaining);
        Assert.Equal(700, Balance(wallet));
    }

    [Theory]
    [InlineData(300, 0)]
    [InlineData(325, 25)]
    public void FinishedInstallmentsShowOnlyTheCreditAfterAllDates(long paid, long credit)
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 1_000);
        var id = planner.Add(new(PlanType.Bill, "Phone", profile, "LKR",
            new(Start, 300, Cycle.Monthly), [], Provider: "Mint Pay", Installments: 3));
        planner.Pay(id, Start, wallet, paid, Day, "advance");
        Assert.Null(planner.Unpaid(Assert.Single(planner.All()), planner.Payments(), out var closing));
        Assert.Equal(credit, closing);
    }

    [Fact]
    public void ACombinedAdvanceLargerThanTheSupportedRangeRollsBack()
    {
        var planner=new Planner(ledger);
        var a=Add(AccountKind.Wallet,long.MaxValue);
        var b=Add(AccountKind.Current,100);
        var id=planner.Add(new(PlanType.Bill,"Router",profile,"LKR",new(Start,100,Cycle.Monthly),[]));
        planner.Pay(id,Start,a,long.MaxValue,Start,"large");
        Assert.Throws<ArgumentException>(()=>planner.Pay(id,Start.AddMonths(1),b,1,Day,"would overflow"));
        Assert.Equal(100,Balance(b));
        Assert.Single(planner.Payments());
    }

    // All values are minor units. Always reload the plan after a payment or edit.
    static BillCycle[] BillRows(Planner planner, long id, int months, DateTime? asOf = null) =>
        planner.Cycles(planner.All().Single(p => p.Id == id), Start.AddMonths(months - 1),
            planner.Payments(asOf)).ToArray();

    [Fact]
    public void DiscountSettlesTheGrossInvoiceButOnlyActualCashLeavesTheWallet()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 1_000_000);
        var id = planner.Add(new(PlanType.Bill, "Router", profile, "LKR", new(Start, 540_100, Cycle.Monthly), []));
        var journal = planner.Pay(id, Start, wallet, 402_500, Day, "router", discount: 137_600);

        var reopened = new Planner(new Ledger(path));
        var rows = BillRows(reopened, id, 2);
        Assert.Equal((540_100L, 402_500L, 137_600L, 0L, 0L),
            (rows[0].Amount, rows[0].Paid, rows[0].Discount, rows[0].Remaining, rows[0].CreditOut));
        Assert.Equal("Paid", rows[0].Status(Day));
        Assert.Equal(540_100, rows[1].Remaining);
        Assert.Equal(Start.AddMonths(1), Assert.Single(reopened.Due(profile, Day)).Date);
        Assert.Equal(137_600, Assert.Single(reopened.Payments()).Discount);
        Assert.Equal(402_500, ReadJournal(journal).Data.Amount);
        Assert.Equal(597_500, Balance(wallet));
        Assert.Equal(402_500, Totals().Expenses);
        Assert.Equal(0, Totals().Income);
        Assert.Equal(2, ledger.History().Count);
    }

    [Theory]
    [InlineData(PlanType.Bill)]
    [InlineData(PlanType.Subscription)]
    public void OverpaymentSkipsCoveredMonthsAndRecalculatesWhenActualBillChanges(PlanType type)
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 10_000);
        var id = planner.Add(new(type, "Router", profile, "LKR", new(Start, 1_000, Cycle.Monthly), []));
        planner.Pay(id, Start, wallet, 2_751, Day, "advance");

        var rows = BillRows(planner, id, 4);
        Assert.Equal(new long[] { -1_751, -751, 249, 1_000 }, rows.Select(row => row.Remaining));
        Assert.Equal(new long[] { 0, 1_751, 751, 0 }, rows.Select(row => row.CreditIn));
        Assert.Equal(new long[] { 1_751, 751, 0, 0 }, rows.Select(row => row.CreditOut));
        Assert.Equal(new long[] { 2_751, 0, 0, 0 }, rows.Select(row => row.Paid));
        Assert.Equal("Credit", rows[0].Status(Day));
        Assert.Equal("Credit", rows[1].Status(Day));
        var due = Assert.Single(planner.Due(profile, Day));
        Assert.Equal((Start.AddMonths(2), 249L), (due.Date, due.Remaining));

        planner.ChangeBillTotal(rows[1], 1_100);
        var revised = BillRows(planner, id, 3);
        Assert.Equal(new long[] { -1_751, -651, 349 }, revised.Select(row => row.Remaining));
        Assert.Equal(349, Assert.Single(planner.Due(profile, Day)).Remaining);
        planner.Pay(id, Start.AddMonths(2), wallet, 349, Day, "remaining");
        Assert.Equal(Start.AddMonths(3), Assert.Single(planner.Due(profile, Day)).Date);
        Assert.Equal(3_100, Totals().Expenses);
        Assert.Equal(6_900, Balance(wallet));
        Assert.Equal(3, ledger.History().Count);
    }

    [Fact]
    public void PartialPaymentsCombineDiscountsAndIncomingCreditWithoutDuplicatePostings()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 10_000);
        var id = planner.Add(new(PlanType.Bill, "Water", profile, "LKR", new(Start, 1_000, Cycle.Monthly), []));
        var feb = Start.AddMonths(1);
        planner.Pay(id, Start, wallet, 1_150, Day, "first");
        planner.Pay(id, feb, wallet, 300, Day, "part", billTotal: 1_200, discount: 50);
        Assert.Equal(700, Assert.Single(planner.Due(profile, Day)).Remaining);
        var expense = ledger.Post(new(Kind.Expense, wallet, 600, Day));
        planner.Link(id, feb, expense, discount: 100);
        var settled = BillRows(planner, id, 2).Last();
        Assert.Equal((1_200L, 150L, 900L, 150L, 0L),
            (settled.Amount, settled.CreditIn, settled.Paid, settled.Discount, settled.Remaining));
        Assert.Equal(4, ledger.History().Count);
        Assert.Equal(2_050, Totals().Expenses);
        Assert.Equal(7_950, Balance(wallet));
    }

    [Fact]
    public void CardDiscountAndCreditFollowThePaymentAndReversalCutoffs()
    {
        var planner = new Planner(ledger);
        var card = Add(AccountKind.CreditCard);
        var id = planner.Add(new(PlanType.Subscription, "Phone", profile, "LKR", new(Start, 1_000, Cycle.Monthly), []));
        var journal = planner.Pay(id, Start, card, 1_150, Day, "card", discount: 50);
        var reversal = Day.AddDays(2);
        ledger.Reverse(journal, reversal, "Reversed charge");

        var before = BillRows(planner, id, 2, Day.AddTicks(-1));
        var paid = BillRows(planner, id, 2, reversal.AddTicks(-1));
        var after = BillRows(planner, id, 2, reversal);
        Assert.Equal(new long[] { 1_000, 1_000 }, before.Select(row => row.Remaining));
        Assert.Equal(new long[] { -200, 800 }, paid.Select(row => row.Remaining));
        Assert.Equal(new long[] { 1_000, 1_000 }, after.Select(row => row.Remaining));
        Assert.Equal((0L, 50L, 0L), (before[0].Discount, paid[0].Discount, after[0].Discount));
        Assert.Equal(800, Assert.Single(planner.Due(profile, Day)).Remaining);
        Assert.Equal(Start, Assert.Single(planner.Due(profile, reversal)).Date);
        Assert.Equal(Kind.CardPurchase, ReadJournal(journal).Data.Kind);
        Assert.Equal(-1_150, Balance(card, Day));
        Assert.Equal(0, Balance(card));
        Assert.Equal(0, Totals().Expenses);
        Assert.Throws<ArgumentException>(() => planner.ChangeDiscount(Assert.Single(planner.All()), journal, 25));
    }

    [Fact]
    public void UnlinkRemovesDiscountAndCreditFromOnlyTheSelectedSchedule()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 5_000);
        var plan = new Plan(PlanType.Bill, "Router", profile, "LKR", new(Start, 1_000, Cycle.Monthly), []);
        var first = planner.Add(plan);
        var other = planner.Add(plan with { Name = "Phone" });
        var expense = ledger.Post(new(Kind.Expense, wallet, 1_250, Day));
        planner.Link(first, Start, expense, discount: 100);
        Assert.Equal(650, BillRows(planner, first, 2).Last().Remaining);
        Assert.Equal(new long[] { 1_000, 1_000 }, BillRows(planner, other, 2).Select(row => row.Remaining));
        Assert.Throws<ArgumentException>(() => planner.Link(other, Start, expense));

        planner.UnlinkPayment(planner.All().Single(p => p.Id == first), expense);
        planner.Link(other, Start, expense);
        Assert.Equal(new long[] { 1_000, 1_000 }, BillRows(planner, first, 2).Select(row => row.Remaining));
        Assert.Equal(750, BillRows(planner, other, 2).Last().Remaining);
        Assert.Equal(0, Assert.Single(planner.Payments()).Discount);
        Assert.Equal(2, ledger.History().Count);
        Assert.Equal(3_750, Balance(wallet));
    }

    [Fact]
    public void DiscountCorrectionReopensBillWithoutEditingTheExpenseAndRejectsStaleRevision()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 1_000_000);
        var id = planner.Add(new(PlanType.Bill, "Router", profile, "LKR", new(Start, 540_100, Cycle.Monthly), []));
        var journal = planner.Pay(id, Start, wallet, 402_500, Day, "router");
        var initial = Assert.Single(planner.All());
        Assert.Equal(137_600, Assert.Single(planner.Due(profile, Day)).Remaining);
        planner.ChangeDiscount(initial, journal, 137_600);
        Assert.Equal(Start.AddMonths(1), Assert.Single(planner.Due(profile, Day)).Date);
        Assert.Throws<InvalidOperationException>(() => planner.ChangeDiscount(initial, journal, 0));
        planner.ChangeDiscount(Assert.Single(planner.All()), journal, 0);
        Assert.Equal(137_600, Assert.Single(planner.Due(profile, Day)).Remaining);
        Assert.Equal(402_500, ReadJournal(journal).Data.Amount);
        Assert.Equal(2, ledger.History().Count);
        Assert.Equal(597_500, Balance(wallet));
    }

    [Fact]
    public void PayingALaterInvoiceEarlyNeverAppliesCreditToEarlierArrears()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 5_000);
        var id = planner.Add(new(PlanType.Bill, "Water", profile, "LKR", new(Start, 1_000, Cycle.Monthly), []));
        planner.Pay(id, Start.AddMonths(1), wallet, 2_000, Day, "early");
        var rows = BillRows(planner, id, 4);
        Assert.Equal(new long[] { 1_000, -1_000, 0, 1_000 }, rows.Select(row => row.Remaining));
        Assert.Equal("Paid", rows[2].Status(Day));
        Assert.Equal(Start, Assert.Single(planner.Due(profile, Day)).Date);
        planner.Pay(id, Start, wallet, 1_000, Day, "arrears");
        Assert.Equal(Start.AddMonths(3), Assert.Single(planner.Due(profile, Day)).Date);
        Assert.Equal(3_000, Totals().Expenses);
    }

    [Fact]
    public void ReversalReleasesTheDiscountAtItsEffectiveTimeOnly()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 5_000);
        var id = planner.Add(new(PlanType.Bill, "Water", profile, "LKR", new(Start, 1_000, Cycle.Monthly), []));
        var first = planner.Pay(id, Start, wallet, 300, Day, "initial", discount: 700);
        var reversal = Day.AddDays(1);
        ledger.Reverse(first, reversal, "Returned payment");
        Assert.Throws<ArgumentException>(() => planner.Pay(id, Start, wallet, 600,
            reversal.AddTicks(-1), "overlapping", discount: 400));
        planner.Pay(id, Start, wallet, 600, reversal, "replacement", discount: 400);
        var before = Assert.Single(BillRows(planner, id, 1, reversal.AddTicks(-1)));
        var after = Assert.Single(BillRows(planner, id, 1, reversal));
        Assert.Equal((300L, 700L, 0L), (before.Paid, before.Discount, before.Remaining));
        Assert.Equal((600L, 400L, 0L), (after.Paid, after.Discount, after.Remaining));
        Assert.Equal(4_400, Balance(wallet));
        Assert.Equal(2, planner.Payments().Count);
    }

    [Fact]
    public void InvalidDiscountsRollBackTheJournalInvoiceAndPlanRevision()
    {
        var planner = new Planner(ledger);
        var wallet = Add(AccountKind.Wallet, 5_000);
        var id = planner.Add(new(PlanType.Bill, "Water", profile, "LKR", new(Start, 1_000, Cycle.Monthly), []));
        var revision = Assert.Single(planner.All()).Revision;
        Assert.Throws<ArgumentException>(() => planner.Pay(id, Start, wallet, 200, Day, "negative", discount: -1));
        Assert.Throws<ArgumentException>(() => planner.Pay(id, Start, wallet, 200, Day, "excess", 900, discount: 901));
        Assert.Equal(revision, Assert.Single(planner.All()).Revision);
        Assert.False(planner.HasBillAmounts(id));
        Assert.Single(ledger.History());

        var first = planner.Pay(id, Start, wallet, 100, Day, "partial", discount: 100);
        Assert.Throws<ArgumentException>(() => planner.Pay(id, Start, wallet, 100, Day, "excess-total", discount: 901));
        Assert.Throws<ArgumentException>(() => planner.ChangeDiscount(Assert.Single(planner.All()), first, -1));
        Assert.Equal(800, Assert.Single(planner.Due(profile, Day)).Remaining);
        Assert.Equal(100, Assert.Single(planner.Payments()).Discount);
        Assert.Equal(4_900, Balance(wallet));
        Assert.Equal(2, ledger.History().Count);
    }
}
