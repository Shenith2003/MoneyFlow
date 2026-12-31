using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void AllocationsPreserveTheLedgerAndEveryCentAtEachEffectiveDate()
    {
        var cash=Add(AccountKind.Wallet,10001);
        long work=ledger.CreateProfile("Work",true), study=ledger.CreateProfile("Study",false);
        var original=ledger.History().Count;
        ledger.SetShares(cash,new Dictionary<long,int>{{work,3333},{study,3333}});
        var rows=new Ledger(path).Allocations();
        Assert.Equal(3333,rows.Single(r=>r.ProfileId==study).Amount);
        Assert.Equal(3335,rows.Single(r=>r.ProfileId==profile).Amount);
        Assert.Equal(10001,rows.Sum(r=>r.Amount));
        Assert.Throws<InvalidOperationException>(()=>ledger.SetShares(cash,new Dictionary<long,int>{{work,7500},{study,2500}}));
        Assert.Throws<InvalidOperationException>(()=>ledger.SetShares(cash,new Dictionary<long,int>{{profile,1000}}));
        Assert.Equal(2,ledger.Shares(cash).Count);
        ledger.SetShares(cash,new Dictionary<long,int>());
        Assert.Single(ledger.Allocations());
        Assert.Equal(original,ledger.History().Count);
        Assert.Equal(10001,Balance(cash));
        Assert.Empty(ledger.Shares(cash,DateTime.MinValue));
    }

    [Fact]
    public void ContactsRemainProfileLocalAndEditsPreserveIdentity()
    {
        long business=ledger.CreateProfile("Business",true);
        long id=ledger.SaveContact(new(business,"A","Customer","Notes"));
        Assert.Empty(ledger.Contacts(profile));
        var contact=Assert.Single(ledger.Contacts(business));
        ledger.SaveContact(contact with{Name="Changed"});
        Assert.Equal(id,Assert.Single(new Ledger(path).Contacts()).Id);
        Assert.Equal("Changed",ledger.Contacts()[0].Name);
        Assert.Empty(ledger.History());
    }

    [Fact]
    public void MigrationFromFirstSchemaPreservesLedgerAndInstallsProfiles()
    {
        var account=Add(AccountKind.Wallet,10000);
        using(var db=ledger.Open())
        using(var cmd=db.CreateCommand())
        {
            cmd.CommandText="DROP TABLE AccountShares; DROP TABLE AllocationChanges; DROP TABLE Contacts; PRAGMA user_version=1;";
            cmd.ExecuteNonQuery();
        }
        var updated=new Ledger(path);
        Assert.Empty(updated.Contacts());
        Assert.Empty(updated.Shares(account));
        Assert.Equal(10000,updated.Allocations().Single().Amount);
    }

    [Fact]
    public void AccountFilteredFlowsAttributeEachCategoryAndEveryFeeExactly()
    {
        var one=Add(AccountKind.Wallet,600000);var two=Add(AccountKind.Current,800000);
        ledger.Post(new(Kind.Split,one,1000000,Day,Payments:[new(one,400000),new(two,600000)],
            Categories:[new("Groceries",600000),new("Household",300000),new("Care",100000)]));
        Summary Read(long id)=>Summary.Calculate(new Scope(null,"LKR",id),ledger.Accounts(),ledger.History());
        Assert.Equal(400000,Read(one).Expenses);
        Assert.Equal(200000,Read(two).Flows.Single(e=>e.Category=="Groceries").Amount);
        var fee=ledger.Post(new(Kind.Transfer,two,10000,Day.AddHours(1),one,Fee:80));
        Assert.Equal(600080,Read(two).Expenses);
        Assert.Equal(400000,Read(one).Expenses);
        ledger.Reverse(fee,Day.AddHours(2),"Cancelled");
        Assert.Equal(600000,Read(two).Expenses);
        Assert.Equal(400000,Read(one).Expenses);
    }

    [Theory]
    [InlineData("1.001")]
    [InlineData("1,00")]
    [InlineData("-1")]
    [InlineData("1e6")]
    [InlineData("92233720368547758.08")]
    public void MoneyRejectsAmbiguousOrOutOfRangeInput(string amount)
        => Assert.Throws<ArgumentException>(()=>Finance.Parse(amount));

    [Fact]
    public void MajorUnitsRoundTripExactly()
    {
        Assert.Equal(123456789,Finance.Parse("1,234,567.89"));
        Assert.Equal(long.MaxValue,Finance.Parse(Finance.Units(long.MaxValue)));
    }
}
