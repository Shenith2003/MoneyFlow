using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void BillEditPreservesPaidAndPartPaidInvoicesWhileMovingFutureDueDates()
    {
        var planner = new Planner(ledger);
        long wallet = Add(AccountKind.Wallet, 50_000);
        long id = planner.Add(new(PlanType.Subscription, "Connection", profile, "LKR",
            new(Start, 1_000, Cycle.Monthly), [], "Phone"));
        var initial = Assert.Single(planner.All());
        long paid = planner.Pay(id, Start, wallet, 700, Day, "partial", billTotal: 1_500);
        var feb = Start.AddMonths(1);
        long expense = ledger.Post(new(Kind.Expense, wallet, 900, feb));
        planner.Link(id, feb, expense, billTotal: 900);
        var current = Assert.Single(planner.All());
        Assert.Throws<InvalidOperationException>(() => planner.EditBill(initial));
        var other = ledger.CreateProfile("Studio", true);
        Assert.Throws<ArgumentException>(() => planner.EditBill(current with { ProfileId = other }));
        var revised = current with { Name = "Internet", Notes = "New terms", Category = "Utilities",
            Type = PlanType.Bill, Reminder = false, Schedule = new(feb.AddDays(7), 1_200, Cycle.Weekly) };
        planner.EditBill(revised);
        var reopened = new Planner(new Ledger(path));
        var updated = Assert.Single(reopened.All());
        Assert.Equal(("Internet", "New terms", "Utilities", PlanType.Bill, false),
            (updated.Name, updated.Notes, updated.Category, updated.Type, updated.Reminder));
        Assert.Equal("Connection", ReadJournal(paid).Data.Description);
        Assert.Equal("Phone", ReadJournal(paid).Data.Category);
        var rows = reopened.Cycles(updated, feb.AddDays(14), reopened.Payments()).ToArray();
        Assert.Equal(new[] { Start, feb, feb.AddDays(7), feb.AddDays(14) }, rows.Select(x => x.Date));
        Assert.Equal(new long[] { 1_500, 900, 1_200, 1_200 }, rows.Select(x => x.Amount));
        Assert.Equal(new long[] { 800, 0, 1_200, 1_200 }, rows.Select(x => x.Remaining));
        Assert.Throws<InvalidOperationException>(() => planner.Pay(id, Start, wallet, 800, Day, "stale", 1_500, current.Revision));
        planner.Pay(id, Start, wallet, 800, Day, "settled", 1_500, updated.Revision);
        Assert.Equal(feb.AddDays(7), Assert.Single(planner.Due(profile, feb)).Date);
        ledger.Reverse(expense, feb.AddDays(1), "Returned payment");
        Assert.Equal(900, Assert.Single(planner.Due(profile, feb.AddDays(1))).Remaining);
        Assert.Equal(48_500, Balance(wallet));
    }

    [Fact]
    public void BillPriceChangeAndPaymentCommitTogetherWithRetryAndHistoricalLimits()
    {
        var planner = new Planner(ledger);
        long wallet = Add(AccountKind.Wallet, 1_000);
        long id = planner.Add(new(PlanType.Bill, "Water", profile, "LKR", new(Start, 700, Cycle.Monthly), []));
        long first = planner.Pay(id, Start, wallet, 600, Start, "first", 950);
        Assert.Throws<ArgumentException>(() => planner.Pay(id, Start, wallet, 600, Start, "first", 950));
        Assert.Throws<ArgumentException>(() => planner.Pay(id, Start, wallet, 200, Day, "invalid-discount", 750, discount:751));
        Assert.Throws<InvalidOperationException>(() => planner.Pay(id, Start, wallet, 500, Day, "funds", 2_000));
        Assert.Equal(350, Assert.Single(planner.Due(profile, Day)).Remaining);
        ledger.Reverse(first, Day, "Returned payment");
        Assert.Throws<ArgumentException>(() => planner.Pay(id, Start, wallet, 100, Day, "too-low", 0));
        Assert.Equal(950, Assert.Single(planner.Due(profile, Day)).Remaining);
        Assert.Single(planner.Payments());
        planner.Pay(id, Start, wallet, 800, Day, "repaid", 800);
        Assert.Equal(700, Assert.Single(planner.Due(profile, Day)).Remaining);
        Assert.Equal(200, Balance(wallet));
    }

    [Theory]
    [InlineData("KOKO Pay")]
    [InlineData("Mint Pay")]
    [InlineData("PayZy")]
    [InlineData("Other")]
    public void InstallmentAmountsRoundExactlyAndAdjustOpenDatesOnly(string provider)
    {
        var planner = new Planner(ledger);
        long wallet = Add(AccountKind.Wallet, 20_000);
        long id = planner.Add(new(PlanType.Bill, "Phone", profile, "LKR",
            new(Day, 10_001, Cycle.CustomDays, Interval: 14), [], Provider: provider, Installments: 3));
        BillCycle[] Invoices() => planner.Cycles(Assert.Single(planner.All()), DateTime.MaxValue, planner.Payments()).ToArray();
        Assert.Equal(new long[] { 3_334, 3_334, 3_333 }, Invoices().Select(x => x.Amount));
        Assert.Equal(new[] { Day, Day.AddDays(14), Day.AddDays(28) }, Invoices().Select(x => x.Date));
        Assert.Single(ledger.History());
        var first = planner.Pay(id, Day, wallet, 1_000, Day, "partial", 4_000);
        Assert.Equal(new long[] { 4_000, 3_001, 3_000 }, Invoices().Select(x => x.Amount));
        Assert.Equal(9_001, Invoices().Sum(x => x.Remaining));
        var plan = Assert.Single(new Planner(new Ledger(path)).All());
        Assert.Equal(provider, plan.Provider);
        Assert.Throws<ArgumentException>(() => planner.EditBill(plan with { Schedule = plan.Schedule with { Start = Start } }));
        Assert.Throws<ArgumentException>(() => planner.Pay(id, Day.AddDays(42), wallet, 1, Day, "fourth"));
        planner.Pay(id, Day, wallet, 3_000, Day, "finish");
        planner.Pay(id, Day.AddDays(14), wallet, 3_001, Day, "second");
        Assert.Throws<ArgumentException>(() => planner.Pay(id, Day.AddDays(28), wallet, 2_999, Day, "mismatch", 2_999));
        planner.Pay(id, Day.AddDays(28), wallet, 3_000, Day, "final");
        Assert.Equal(9_999, Balance(wallet));
        Assert.Empty(planner.Due(profile, Day));
        ledger.Reverse(first, Day, "Returned payment");
        Assert.Equal(1_000, Assert.Single(planner.Due(profile, Day)).Remaining);
        Assert.Equal(10_001, Invoices().Sum(x => x.Amount));
    }

    [Fact]
    public void FullyPaidBillCanReopenWithoutChangingItsPaymentOrAnotherMonth()
    {
        var planner = new Planner(ledger);
        long wallet = Add(AccountKind.Wallet, 4_000);
        var id = planner.Add(new(PlanType.Bill, "Electricity", profile, "LKR", new(Start, 800, Cycle.Monthly), []));
        var journal = planner.Pay(id, Start, wallet, 800, Day, "first");
        var settled = Assert.Single(planner.Cycles(Assert.Single(planner.All()), Start, planner.Payments()));
        planner.ChangeBillTotal(settled, 799);
        var reduced=planner.Cycles(Assert.Single(planner.All()),Start.AddMonths(1),planner.Payments()).ToArray();
        Assert.Equal(new long[]{-1,799},reduced.Select(c=>c.Remaining));
        planner.ChangeBillTotal(reduced[0], 950);
        Assert.Throws<InvalidOperationException>(() => planner.ChangeBillTotal(settled, 1_000));
        var cycles = planner.Cycles(Assert.Single(planner.All()), Start.AddMonths(1), planner.Payments());
        Assert.Equal(new long[] { 150, 800 }, cycles.Select(x => x.Remaining));
        Assert.Equal(journal, Assert.Single(planner.Payments()).JournalId);
        Assert.Equal(3_200, Balance(wallet));
    }

    [Fact]
    public void PlanningVersionOneMigratesWithOriginalInvoicePricesAndLinkedPayments()
    {
        var planner = new Planner(ledger);
        long wallet = Add(AccountKind.Wallet, 4_000);
        var id = planner.Add(new(PlanType.Subscription, "TV", profile, "LKR", new(Start, 800, Cycle.Monthly), []));
        planner.Pay(id, Start, wallet, 150, Day, "old-payment");
        // Recreate the previous strict planning schema in this disposable fixture.
        using (var db = ledger.Open())
        using (var sql = db.CreateCommand())
        {
            sql.CommandText = """
                DROP TABLE BillAmounts;
                DROP TABLE DebtContacts;
                ALTER TABLE Plans DROP COLUMN Revision;
                ALTER TABLE Plans DROP COLUMN Provider;
                ALTER TABLE Plans DROP COLUMN Installments;
                ALTER TABLE BillPayments DROP COLUMN Discount;
                DELETE FROM PlanningSchema WHERE Version>=2;
                """;
            sql.ExecuteNonQuery();
        }
        var upgraded = new Planner(new Ledger(path));
        var old = Assert.Single(upgraded.All());
        upgraded.EditBill(old with { Schedule = old.Schedule with { Amount = 2_000 } });
        var invoices = upgraded.Cycles(Assert.Single(upgraded.All()), Start.AddMonths(1), upgraded.Payments());
        Assert.Equal(new long[] { 650, 2_000 }, invoices.Select(c => c.Remaining));
        Assert.Equal(3_850, Balance(wallet));
    }
}
