using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed class BillCreditBackupTests : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("MoneyFlow-Bill-Archive-");
    readonly string passphrase = Guid.NewGuid().ToString("N");
    static readonly DateTime Due = new(2025, 1, 1);

    public void Dispose() => folder.Delete(true);

    (Ledger Ledger, long Account, long Bill) Fixture()
    {
        var db = new Ledger(Path.Combine(folder.FullName, "sample.db"));
        long owner = db.CreateProfile("Test home", false);
        long cash = db.CreateAccount(new("Wallet", AccountKind.Wallet, owner, Created: Due), 2_000_000);
        long bill = new Planner(db).Add(new(PlanType.Bill, "Router", owner, "LKR",
            new(Due, 540_100, Cycle.Monthly), []));
        return (db, cash, bill);
    }

    static void ChangeFixture(Ledger ledger, string statement)
    {
        using var db = ledger.Open();
        using var command = db.CreateCommand();
        command.CommandText = statement;
        command.ExecuteNonQuery();
    }

    Ledger RoundTrip(Ledger original)
    {
        var source = new BackupVault(original.Path);
        var file = source.Create(folder.FullName, passphrase);
        Assert.Equal(original.History().Count, source.Verify(file, passphrase));
        var target = new Ledger(Path.Combine(folder.FullName, "restored.db"));
        new BackupVault(target.Path).Restore(file, passphrase, folder.FullName);
        var reopened = new Ledger(target.Path);
        reopened.Verify();
        return reopened;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OlderPlanningArchivesAcquireZeroDiscountsAndRetainAmounts(int version)
    {
        var (db, account, bill) = Fixture();
        long journal = new Planner(db).Pay(bill, Due, account, 402_500, Due, "legacy");
        ChangeFixture(db, """
            ALTER TABLE BillPayments DROP COLUMN Discount;
            DELETE FROM PlanningSchema WHERE Version=3;
            """);
        if (version == 1)
            ChangeFixture(db, """
                DROP TABLE BillAmounts;
                DROP TABLE DebtContacts;
                ALTER TABLE Plans DROP COLUMN Revision;
                ALTER TABLE Plans DROP COLUMN Provider;
                ALTER TABLE Plans DROP COLUMN Installments;
                DELETE FROM PlanningSchema WHERE Version=2;
                """);
        var migrated = RoundTrip(db);
        var planner = new Planner(migrated);
        var payment = Assert.Single(planner.Payments());
        Assert.Equal(journal, payment.JournalId);
        Assert.Equal(0, payment.Discount);
        var invoice = Assert.Single(planner.Cycles(Assert.Single(planner.All()), Due, [payment]));
        Assert.Equal(137_600, invoice.Remaining);
        Assert.Equal(1_597_500, Assert.Single(migrated.Accounts()).Balance);
    }

    [Fact]
    public void RestoreRetainsCashDiscountCreditAndWhenReversalsReleasedTheDiscount()
    {
        var (db, account, bill) = Fixture();
        var planner = new Planner(db);
        long first = planner.Pay(bill, Due, account, 402_500, Due, "first", discount:137_600);
        var replacementTime = Due.AddDays(3);
        db.Reverse(first, replacementTime, "Replace at this instant");
        planner.Pay(bill, Due, account, 200_000, replacementTime, "replacement", discount:400_000);
        var restored = RoundTrip(db);
        var plans = new Planner(restored);
        var plan = Assert.Single(plans.All());
        var earlier = Assert.Single(plans.Cycles(plan, Due, plans.Payments(replacementTime.AddTicks(-1))));
        Assert.Equal((402_500L, 137_600L, 0L), (earlier.Paid, earlier.Discount, earlier.Remaining));
        var invoices = plans.Cycles(plan, Due.AddMonths(1), plans.Payments()).ToArray();
        Assert.Equal((200_000L, 400_000L, -59_900L), (invoices[0].Paid, invoices[0].Discount, invoices[0].Remaining));
        Assert.Equal(59_900, invoices[1].CreditIn);
        Assert.Equal(480_200, invoices[1].Remaining);
        Assert.Equal(1_800_000, Assert.Single(restored.Accounts()).Balance);
    }

    [Theory]
    [InlineData("ALTER TABLE BillPayments DROP COLUMN Discount")]
    [InlineData("DELETE FROM PlanningSchema WHERE Version=3")]
    [InlineData("UPDATE BillPayments SET Discount=540101")]
    [InlineData("UPDATE BillPayments SET JournalId=(SELECT Id FROM LedgerTransactions WHERE Kind='Opening' LIMIT 1)")]
    [InlineData("UPDATE Plans SET Currency='USD'")]
    [InlineData("UPDATE Plans SET ProfileId=(SELECT MAX(Id) FROM Profiles)")]
    public void InvalidLinksAndPartialUpgradesFailBeforeBackup(string damage)
    {
        var (db, account, bill) = Fixture();
        db.CreateProfile("Other", true);
        new Planner(db).Pay(bill, Due, account, 402_500, Due, "discounted", discount:137_600);
        db.Verify();
        ChangeFixture(db, damage);
        AssertRejected(db);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HistoricalExcessDiscountFailsEvenWhenTodayIsWithinLimit(bool overflow)
    {
        var (db, account, bill) = Fixture();
        var plans = new Planner(db);
        long first = plans.Pay(bill, Due, account, 1, Due, "first", discount:100);
        plans.Pay(bill, Due, account, 1, Due, "second", discount:100);
        db.Reverse(first, Due.AddTicks(1), "Reversed later");
        db.Verify();
        // Neither individual discount exceeds the gross price. Together they
        // exceed it for one tick. The second fixture would also overflow SUM.
        ChangeFixture(db, overflow
            ? "UPDATE BillAmounts SET Amount=9223372036854775807; UPDATE BillPayments SET Discount=4611686018427387904;"
            : "UPDATE BillPayments SET Discount=300000;");
        AssertRejected(db);
    }

    void AssertRejected(Ledger db)
    {
        Assert.Throws<InvalidDataException>(db.Verify);
        Assert.Throws<InvalidDataException>(()=>new BackupVault(db.Path).Create(folder.FullName, passphrase));
        Assert.Empty(folder.GetFiles("*.mfb*"));
    }
}
