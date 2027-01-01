using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed class DebtContactTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("MoneyFlow-Debt-");
    static readonly DateTime Day = new(2024, 7, 5);
    readonly Ledger ledger;
    readonly Planner planner;
    readonly long profile, wallet;

    public DebtContactTests()
    {
        ledger = new(Path.Combine(root.FullName, "loans.db"));
        planner = new(ledger);
        profile = ledger.CreateProfile("Household", false);
        wallet = ledger.CreateAccount(new("Wallet", AccountKind.Wallet, profile, Created: Day), 50_000);
    }

    public void Dispose() => root.Delete(true);

    Plan Loan(string name, long amount = 5_000) =>
        new(PlanType.Loan, name, profile, "LKR", new(Day.AddMonths(1), amount), [], Principal: amount);

    [Fact]
    public void SamePersonHasSeparateBalancesHistoryAndRepaymentsInEachDirection()
    {
        var a = planner.StartLoan(Loan("Amal"), Day, AccountKind.Loan, wallet, "a");
        var b = planner.StartLoan(Loan(" amal "), Day, AccountKind.Loan, wallet, "b");
        var c = planner.StartLoan(Loan("Amal"), Day, AccountKind.Receivable, wallet, "c");
        planner.StartLoan(Loan("Amal"), Day, AccountKind.Payable, null, "d", reference: "Supplier");
        var id = planner.All().ToDictionary(x => x.Id, x => x.AccountIds.Single());
        var group = Assert.Single(ledger.DebtGroups(profile,"LKR"));
        Assert.Equal(Assert.Single(ledger.Contacts()), group.Person);
        Assert.Equal(4, group.Accounts.Select(x => x.Id).Distinct().Count());
        Assert.Equal(4, group.Accounts.Select(x => x.Name).Distinct().Count());
        Assert.Contains(group.Accounts, x => x.Name == "Amal · Supplier");
        Assert.Equal(15_000, group.ToPay);
        Assert.Equal(5_000, group.ToReceive);

        planner.Repay(b, wallet, 2_000, 150, Day, "payment-b");
        planner.Repay(c, wallet, 5_000, 50, Day, "payment-c");
        var reopened = new Ledger(ledger.Path);
        var saved = Assert.Single(reopened.DebtGroups(null,"LKR"));
        Assert.Equal(13_000, saved.ToPay);
        Assert.Equal(0, saved.ToReceive);
        Assert.Equal(-5_000, saved.Accounts.Single(x => x.Id == id[a]).Balance);
        Assert.Equal(-3_000, saved.Accounts.Single(x => x.Id == id[b]).Balance);
        Assert.Equal(0, saved.Accounts.Single(x => x.Id == id[c]).Balance);
        Assert.Equal(57_900, reopened.Accounts().Single(x => x.Id == wallet).Balance);
        Assert.Equal(3, new Planner(reopened).Due(null, Day).Count);
        Assert.All(reopened.History().Where(j => j.Data.Plan.StartsWith("Loan/")),
            j => Assert.Equal("Amal", j.Data.Party));
        reopened.Verify();
    }

    [Fact]
    public void ContactIdSurvivesRenamesWhileProfilesAndCurrenciesStaySeparate()
    {
        var other = ledger.CreateProfile("Business", true);
        var name = "නිමල්";
        var person = new Contact(profile, name, "Supplier", "Terms");
        long id = ledger.SaveContact(person);
        var loan = planner.StartLoan(Loan(name), Day, AccountKind.Loan, wallet, "same", id);
        planner.StartLoan(Loan(name) with { Currency = "USD" }, Day, AccountKind.Payable, null, "other-currency", id);
        planner.StartLoan(Loan(name) with { ProfileId = other }, Day, AccountKind.Receivable, null, "other-profile");
        Assert.Throws<InvalidOperationException>(() => planner.StartLoan(Loan(name) with { ProfileId = other },
            Day, AccountKind.Payable, null, "invalid-profile", id));
        ledger.SaveContact(person with { Id = id, Name = "Renamed" });
        planner.StartLoan(Loan("Renamed"), Day, AccountKind.Receivable, wallet, "second", id);
        planner.Repay(loan, wallet, 300, 10, Day, "renamed-payment");
        var groups = ledger.DebtGroups(null, "LKR");
        Assert.Equal(2, groups.Count);
        var own = groups.Single(g => g.ProfileId == profile);
        Assert.Equal(2, own.Accounts.Count);
        Assert.Equal("Renamed", own.Person!.Name);
        Assert.Equal("Terms", own.Person.Details);
        Assert.Equal(4_700, own.ToPay);
        Assert.Equal(5_000, own.ToReceive);
        Assert.Equal(5_000, Assert.Single(ledger.DebtGroups(null,"USD")).ToPay);
        Assert.Equal(name, groups.Single(g => g.ProfileId == other).Person!.Name);
        Assert.Equal(name, ledger.History().Single(x => x.Data.Key == "same").Data.Party);
        Assert.Equal("Renamed", ledger.History().Single(x => x.Data.Key == "renamed-payment").Data.Party);
        ledger.Verify();
    }

    [Fact]
    public void RepeatedOpeningKeyAndFailedCashMovementNeverCreateExtraDebtsOrContacts()
    {
        planner.StartLoan(Loan("Wallet"), Day, AccountKind.Payable, null, "existing");
        Assert.Throws<InvalidOperationException>(() =>
            planner.StartLoan(Loan("Wallet"), Day, AccountKind.Payable, null, "existing"));
        Assert.Throws<InvalidOperationException>(() =>
            planner.StartLoan(Loan("Other", 90_000), Day, AccountKind.Receivable, wallet, "insufficient"));
        Assert.Single(ledger.Contacts());
        Assert.Single(planner.All());
        var group = Assert.Single(ledger.DebtGroups(profile,"LKR"));
        Assert.Equal("Wallet (2)", Assert.Single(group.Accounts).Name);
        Assert.Equal(5_000, group.ToPay);
        Assert.Equal(2, ledger.History().Count);
        ledger.Verify();
    }

    [Fact]
    public void UnassignedAccountsCanJoinAnExistingContactWithoutChangingLedgerEntries()
    {
        var account = ledger.CreateAccount(new("Old invoice", AccountKind.Payable, profile, Created: Day), -700);
        Assert.Null(Assert.Single(ledger.DebtGroups(profile, "LKR")).Person);
        planner.StartLoan(Loan("Business"), Day, AccountKind.Receivable, null, "new");
        var before = ledger.History().Select(j => j.Data).ToArray();
        ledger.AssignDebt(account, "Business");
        var group = Assert.Single(ledger.DebtGroups(profile,"LKR"));
        Assert.Equal(700, group.ToPay);
        Assert.Equal(5_000, group.ToReceive);
        ledger.AssignDebt(account, "New business");
        Assert.Throws<InvalidOperationException>(() => ledger.AssignDebt(wallet, "Not a debt"));
        Assert.Equal(2, ledger.DebtGroups(profile, "LKR").Count);
        Assert.Equal(before, ledger.History().Select(j => j.Data));
        ledger.Verify();
    }

    [Fact]
    public void LegacyLoanMigratesOnceAndAdditionalLoansSurviveArchiveRecovery()
    {
        var loan = planner.StartLoan(Loan("Existing person"), Day, AccountKind.Receivable, wallet, "legacy");
        // Recreate v1's planning layout only inside this isolated test workspace.
        using (var db = ledger.Open())
        using (var sql = db.CreateCommand())
        {
            sql.CommandText = """
                DROP TABLE DebtContacts;
                DROP TABLE BillAmounts;
                ALTER TABLE Plans DROP COLUMN Revision;
                ALTER TABLE Plans DROP COLUMN Provider;
                ALTER TABLE Plans DROP COLUMN Installments;
                ALTER TABLE BillPayments DROP COLUMN Discount;
                DELETE FROM PlanningSchema WHERE Version>=2;
                DELETE FROM Contacts;
                """;
            sql.ExecuteNonQuery();
        }
        var upgraded = new Ledger(ledger.Path);
        var person = Assert.Single(upgraded.Contacts());
        Assert.Equal("Existing person", person.Name);
        new Planner(upgraded).StartLoan(Loan(person.Name), Day, AccountKind.Loan, wallet, "new", person.Id);
        var again = new Ledger(ledger.Path);
        Assert.Single(again.Contacts());
        var backup = new BackupVault(again.Path).Create(root.FullName, "debt test only");
        var fresh = new Ledger(Path.Combine(root.FullName, "restored.db"));
        new BackupVault(fresh.Path).Restore(backup, "debt test only", root.FullName);
        var restored = new Ledger(fresh.Path);
        var group = Assert.Single(restored.DebtGroups(profile, "LKR"));
        Assert.Equal(person, group.Person);
        Assert.Equal(2, group.Accounts.Count);
        Assert.Equal(5_000, group.ToPay);
        Assert.Equal(5_000, group.ToReceive);
        Assert.Contains(new Planner(restored).All(), p => p.Id == loan);
        restored.Verify();
    }
}
