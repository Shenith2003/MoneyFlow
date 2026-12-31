using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Theory]
    [InlineData(AccountKind.PiggyBank)]
    [InlineData(AccountKind.CoinJar)]
    [InlineData(AccountKind.MoneyBox)]
    [InlineData(AccountKind.Envelope)]
    [InlineData(AccountKind.Emergency)]
    [InlineData(AccountKind.Locker)]
    [InlineData(AccountKind.DailySavings)]
    [InlineData(AccountKind.CustomContainer)]
    public void EmptyContainersAreAssetAccountsWithoutIncomeOrOpeningJournals(AccountKind kind)
    {
        var id = ledger.CreateAccount(new("New computer", kind, profile, Created: Start,
            Target: 15_000_000, TargetDate: Start.AddMonths(9), Purpose: "School", Location: "Shelf"));
        Assert.Empty(ledger.History());
        Assert.True(ReadAccount(id).Physical);
        Assert.Equal(0, Totals().Net);
        Assert.Equal(15_000_000, ReadAccount(id).Target);
        Assert.Equal(Start.AddMonths(9), ReadAccount(id).TargetDate);
        Assert.Equal("Shelf", ReadAccount(id).Location);
        Assert.Equal("School", ReadAccount(id).Purpose);
    }

    [Fact]
    public void SavingsDepositsAndWithdrawalsNeverBecomeIncomeOrExpenses()
    {
        var wallet = Add(AccountKind.Wallet, 1_000_000);
        var piggy = Add(AccountKind.PiggyBank, 200_000);
        var jar = Add(AccountKind.CoinJar);
        var posting = new Posting(Kind.SavingsDeposit, wallet, 50_000, Day, piggy,
            Denominations: [new(10_000, 4, false), new(5_000, 2, false)]);
        Assert.Throws<InvalidOperationException>(() => ledger.Post(posting with { Amount = 51_000 }));
        var deposit = ledger.Post(posting);
        Assert.Equal(posting.Denominations, ReadJournal(deposit).Data.Denominations);
        Assert.Equal(950_000, Balance(wallet));
        Assert.Equal(250_000, Balance(piggy));
        Assert.Equal(1_200_000, Totals().Net);
        ledger.Post(new(Kind.SavingsDeposit, piggy, 100_000, Day, jar));
        Assert.Equal(150_000, Balance(piggy));
        Assert.Equal(100_000, Balance(jar));
        ledger.Post(new(Kind.SavingsWithdrawal, jar, 100_000, Day, wallet));
        Assert.Equal(1_050_000, Balance(wallet));
        Assert.Equal(0, Balance(jar));
        Assert.Equal(1_200_000, Totals().Net);
        Assert.Equal(0, Totals().Income);
        Assert.Equal(0, Totals().Expenses);
    }

    [Fact]
    public void RestrictedAndSealedBalancesAreOwnedButNotSpendable()
    {
        Add(AccountKind.Wallet, 60_000);
        var id = Add(AccountKind.PiggyBank, 70_000, restricted: true);
        Add(AccountKind.MoneyBox, 75_000, sealedBox: true);
        var jar = Add(AccountKind.CoinJar, 20_000);
        ledger.UpdateAccount(ReadAccount(id) with { Target = 100_000 });
        ledger.UpdateAccount(ReadAccount(jar) with { Target = 200_000 });
        Assert.Equal(225_000, Totals().Net);
        Assert.Equal(80_000, Totals().Available);
        ledger.UpdateAccount(ReadAccount(jar) with { Archived = true });
        Assert.Equal(60_000, Totals().Available);
        Assert.Equal(225_000, Totals().Net);
    }

    [Fact]
    public void SealedCanReceiveButCannotBeEmptiedOrMarkedVerifiedOutsideOpeningWorkflow()
    {
        var box = Add(AccountKind.MoneyBox, 1_000, sealedBox: true);
        var cash = Add(AccountKind.Wallet, 2_000);
        var deposit = ledger.Post(new(Kind.SavingsDeposit, cash, 300, Day, box));
        Assert.Equal(1_300, Balance(box));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Transfer, box, 1, Day, cash)));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Expense, box, 10, Day)));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.Adjustment, box, -10, Day, Notes: "Missing")));
        Assert.Throws<InvalidOperationException>(() => ledger.Reverse(deposit, Day, "Undo"));
        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(new(box, 1_300, 1_300, Day)));
        Assert.Throws<InvalidOperationException>(() => ledger.UpdateAccount(ReadAccount(box) with { Sealed = false }));
        Assert.Null(ReadAccount(box).VerifiedAt);
        ledger.Reconcile(new(box, 1_300, 1_300, Day, Open: true));
        Assert.False(ReadAccount(box).Sealed);
        Assert.Equal(Day, ReadAccount(box).VerifiedAt);
        ledger.Post(new(Kind.SavingsWithdrawal, box, 200, Day.AddDays(1), cash));
        Assert.Equal(1_100, Balance(box));
        Assert.Equal(1_300, ReadAccount(box).Verified);
        Assert.Equal(1_900, Balance(cash));
    }

    [Fact]
    public void CountingIsExactAndDoesNotChangeBalance()
    {
        var cash = Add(AccountKind.HomeCash, 10_000);
        CountItem[] items = [new(2_000, 3, false), new(2_000, 2, true), new(200, 4, true)];
        Assert.Equal(10_800, Rules.Count(items));
        Assert.Throws<InvalidOperationException>(() => Rules.Count([new(200, -1, false)]));
        Assert.Throws<InvalidOperationException>(() => Rules.Count([new(200, 1, true), new(200, 1, true)]));
        Assert.Throws<OverflowException>(() => Rules.Count([new(long.MaxValue, 2, false)]));
        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(new(cash, 10_000, 10_700, Day, Items: items)));
        ledger.Reconcile(new(cash, 10_000, 10_800, Day, Items: items));
        var count = Assert.Single(ledger.Counts(cash));
        Assert.Equal(items, count.Items);
        Assert.Equal(10_800, count.Actual);
        Assert.Equal(10_000, count.Expected);
        Assert.Null(count.AdjustmentId);
        Assert.Equal(10_000, Balance(cash));
        Assert.Equal(10_800, ReadAccount(cash).Verified);
        Assert.Null(ReadAccount(cash, Start).Verified);
        Assert.Single(ledger.History());
    }

    [Fact]
    public void CountAdjustmentRequiresFreshBalanceExplicitApprovalAndReason()
    {
        var cash = Add(AccountKind.Wallet, 1_250_000);
        var request = new Reconciliation(cash, 1_250_000, 1_170_000, Day, Approve: true);
        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(request));
        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(request with { Notes = "Short", Expected = 0 }));
        Assert.Empty(ledger.Counts(cash));
        ledger.Reconcile(request with { Notes = "Verified shortage" });
        var count = Assert.Single(ledger.Counts(cash));
        var journal = ReadJournal(count.AdjustmentId!.Value);
        Assert.Equal(Kind.Adjustment, journal.Data.Kind);
        Assert.Equal(-80_000, journal.Data.Amount);
        Assert.Equal("Verified shortage", journal.Data.Notes);
        Assert.Equal(1_170_000, Balance(cash));
        Assert.Equal(0, Totals().Expenses);
        Assert.Equal(0, Totals().Income);
    }

    [Fact]
    public void BreakAdjustAndSplitIntoMultipleDestinationsIsAtomicAndIdempotent()
    {
        var box = Add(AccountKind.MoneyBox, 1_845_000, sealedBox: true);
        var bank = Add(AccountKind.Current);
        var wallet = Add(AccountKind.Wallet);
        var piggy = Add(AccountKind.PiggyBank, sealedBox: true);
        var request = new Reconciliation(box, 1_845_000, 1_850_000, Day, "Verified extra 50 rupees",
            Approve: true, Open: true, Close: true,
            Distribute: [new(bank, 1_500_000), new(wallet, 300_000), new(piggy, 50_000)],
            Items: [new(500_000, 3, false), new(100_000, 3, false), new(50_000, 1, false)], Key: "count-1");

        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(request with { Approve = false }));
        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(request with
        {
            Distribute = [new(bank, 1_500_000), new(wallet, 300_000), new(100_001, 50_000)]
        }));
        Assert.Equal(1_845_000, Balance(box));
        Assert.True(ReadAccount(box).Sealed);
        Assert.False(ReadAccount(box).Closed);
        Assert.Equal(0, Balance(bank));
        Assert.Equal(0, Balance(wallet));
        Assert.Empty(ledger.Counts(box));
        Assert.Single(ledger.History());

        var count = ledger.Reconcile(request);
        Assert.Equal(count, ledger.Reconcile(request));
        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(request with { Actual = 0 }));
        Assert.Equal(0, Balance(box));
        Assert.True(ReadAccount(box).Closed);
        Assert.False(ReadAccount(box).Sealed);
        Assert.Equal(1_500_000, Balance(bank));
        Assert.Equal(300_000, Balance(wallet));
        Assert.Equal(50_000, Balance(piggy));
        Assert.Equal(1_850_000, Totals().Net);
        Assert.Equal(0, Totals().Income);
        Assert.Equal(0, Totals().Expenses);
        Assert.Equal(1_845_000, Balance(box, Start));
        Assert.Equal(5, ledger.History().Count);
        Assert.Equal(5_000, ReadJournal(Assert.Single(ledger.Counts(box)).AdjustmentId!.Value).Data.Amount);
        Assert.Throws<InvalidOperationException>(() => ledger.Post(new(Kind.SavingsDeposit, wallet, 1, Day, box)));

        var restarted = new Ledger(path);
        var persisted = restarted.Accounts().Single(a => a.Id == box);
        Assert.True(persisted.Closed);
        Assert.Equal(1_850_000, persisted.Verified);
        Assert.Equal(request.Items, Assert.Single(restarted.Counts(box)).Items);
        Assert.Equal(5, restarted.History().Count);
    }

    [Fact]
    public void OpeningCanRetainRemainderWithoutClosingAndPreserveEachCount()
    {
        var box = Add(AccountKind.MoneyBox, 5_000, sealedBox: true);
        var wallet = Add(AccountKind.Wallet);
        var open = new Reconciliation(box, 5_000, 5_000, Day, Open: true, Distribute: [new(wallet, 1_000)]);
        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(open with { Close = true }));
        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(open with { Distribute = [new(wallet, 5_001)] }));
        ledger.Reconcile(open);
        Assert.Equal(4_000, Balance(box));
        Assert.Equal(5_000, ReadAccount(box).Verified);
        Assert.False(ReadAccount(box).Closed);
        Assert.False(ReadAccount(box).Sealed);
        ledger.Reconcile(new(box, 4_000, 4_000, Day.AddDays(1)));
        Assert.Equal(4_000, ReadAccount(box).Verified);
        Assert.Equal(5_000, ReadAccount(box, Day).Verified);
        Assert.Equal(2, ledger.Counts(box).Count);
    }

    [Fact]
    public async Task ConcurrentDuplicateSubmissionsCommitOneDeposit()
    {
        var cash = Add(AccountKind.Wallet, 10_000);
        var piggy = Add(AccountKind.PiggyBank);
        var deposit = new Posting(Kind.SavingsDeposit, cash, 2_000, Day, piggy, Key: "user-click-1");
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => ledger.Post(deposit))));
        Assert.Single(results.Distinct());
        Assert.Equal(8_000, Balance(cash));
        Assert.Equal(2_000, Balance(piggy));
        Assert.Throws<InvalidOperationException>(() => ledger.Post(deposit with { Amount = 3_000 }));
        Assert.Equal(2, ledger.History().Count);
        var undo = ledger.Reverse(results[0], Day.AddDays(1), "Incorrect destination", "undo-click-1");
        Assert.Equal(undo, ledger.Reverse(results[0], Day.AddDays(1), "Incorrect destination", "undo-click-1"));
        Assert.Equal(0, Balance(piggy));
        Assert.Equal(10_000, Balance(cash));
        Assert.Equal(2_000, Balance(piggy, Day));
        Assert.Equal(3, ledger.History().Count);
    }

    [Fact]
    public async Task ParallelDistinctTransfersCannotOverdrawOneWallet()
    {
        var cash = Add(AccountKind.Wallet, 10_000);
        var jar = Add(AccountKind.CoinJar);
        var destination = Add(AccountKind.Savings);
        var results = await Task.WhenAll(new[] { jar, destination }.Select(id => Task.Run(() =>
        {
            try { ledger.Post(new(Kind.Transfer, cash, 8_000, Day, id)); return true; }
            catch (InvalidOperationException) { return false; }
        })));
        Assert.Single(results, x => x);
        Assert.Equal(2_000, Balance(cash));
        Assert.Equal(8_000, Balance(jar) + Balance(destination));
    }
}
