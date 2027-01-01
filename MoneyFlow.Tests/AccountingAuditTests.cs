using System.Globalization;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    // Fixed synthetic January and February books. All expectations below are
    // independently calculated in minor units, without calling the posting rules.
    [Fact]
    public void AccountingAudit_TrialBalanceAgreesWithTwoCurrencyStatementsAfterReopen()
    {
        var shop = ledger.CreateProfile("Shop", true);
        var bank = Add(AccountKind.Current, 100_000);
        var cash = Add(AccountKind.Wallet, 5_000);
        var loan = Add(AccountKind.Loan, -20_000);
        var card = Add(AccountKind.CreditCard);
        var advance = Add(AccountKind.Receivable);
        var jar = Add(AccountKind.CoinJar, restricted: true, sealedBox: true);
        var usd = Add(AccountKind.ForeignCurrency, currency: "USD");
        var till = Add(AccountKind.BusinessCash, 10_000, owner: shop);
        var feb = Start.AddMonths(1);
        var cutoff = feb.AddTicks(-1);

        ledger.Post(new(Kind.Income, bank, 30_000, Day));
        ledger.Post(new(Kind.AtmWithdrawal, bank, 8_000, Day.AddDays(1), cash, Fee: 50));
        ledger.Post(new(Kind.PrincipalPaid, bank, 5_000, Day.AddDays(2), loan, Fee: 20));
        ledger.Post(new(Kind.InterestExpense, bank, 250, Day.AddDays(3)));
        ledger.Post(new(Kind.Transfer, cash, 2_000, Day.AddDays(4), till));
        var split = ledger.Post(new(Kind.Split, cash, 2_400, Day.AddDays(5),
            Payments: [new(cash, 1_000), new(till, 1_400)],
            Categories: [new("Food", 1_500), new("Supplies", 900)]));
        ledger.Post(new(Kind.Refund, till, 700, Day.AddDays(6), OriginalId: split));
        ledger.Post(new(Kind.CardPurchase, card, 3_600, Day.AddDays(7)));
        ledger.Post(new(Kind.CardSettlement, bank, 2_600, Day.AddDays(8), card));
        ledger.Post(new(Kind.SavingsDeposit, cash, 5_000, Day.AddDays(9), jar));
        ledger.Post(new(Kind.Advance, bank, 7_500, Day.AddDays(10), advance));
        ledger.Post(new(Kind.Reimbursement, bank, 2_500, Day.AddDays(11), advance));
        ledger.Post(new(Kind.Exchange, bank, 10_050, Day.AddDays(12), usd, Fee: 35, Rate: .01m, Received: 102));
        ledger.Post(new(Kind.OwnerCapital, till, 1_200, Day.AddDays(13)));
        ledger.Post(new(Kind.OwnerWithdrawal, till, 500, Day.AddDays(14)));
        var pending = ledger.Post(new(Kind.Pending, bank, 8_000, cutoff, till, Fee: 10));

        ledger.Complete(pending, feb);
        var count = new Reconciliation(jar, 5_000, 4_900, feb.AddDays(1), "Short by one coin",
            Approve: true, Open: true, Close: true, Distribute: [new(cash, 2_400), new(bank, 2_500)],
            Items: [new(100, 49, true)], Key: "count");
        Assert.Throws<InvalidOperationException>(() => ledger.Reconcile(count with { Approve = false }));
        var countId = ledger.Reconcile(count);
        ledger.Reverse(pending, feb.AddDays(2), "Bank returned the transfer and its fee");
        ledger.Post(new(Kind.Exchange, bank, 10_150, feb.AddDays(3), usd, Fee: 15, Rate: .01m, Received: 98));
        ledger.SetShares(bank, new Dictionary<long, int> { [shop] = 3_333 });

        var reopened = new Ledger(path);
        Assert.Equal(countId, reopened.Reconcile(count));
        Assert.Single(reopened.Counts(jar));
        var january = reopened.Snapshot(Day, cutoff);
        var closing = reopened.Snapshot(Day, feb.AddMonths(1).AddTicks(-1));
        var first = Summary.Calculate(new(null, "LKR"), january.Accounts, january.History);
        var local = Summary.Calculate(new(null, "LKR"), closing.Accounts, closing.History);
        var foreign = Summary.Calculate(new(null, "USD"), closing.Accounts, closing.History);
        Assert.Equal(8_000, Assert.Single(first.Accounts, a => a.Kind == AccountKind.InTransit).Balance);
        Assert.Equal((125_985L, 16_000L, 109_985L, 107_985L, 30_000L, 5_665L),
            (first.Assets, first.Liabilities, first.Net, first.Available, first.Income, first.Expenses));
        Assert.Equal((115_730L, 16_000L, 99_730L, 110_730L, 30_000L, 5_670L),
            (local.Assets, local.Liabilities, local.Net, local.Available, local.Income, local.Expenses));
        Assert.Equal((200L, 2L, 4L), (foreign.Net, foreign.Income, foreign.Expenses));
        // Opening equity + net owner funding + operating result - FX principal - shortage.
        Assert.Equal(95_000 + 700 + local.Income - local.Expenses - 20_200 - 100, local.Net);
        Assert.Equal(100 + 102 + foreign.Income - foreign.Expenses, foreign.Net);
        var shares = reopened.Allocations(DateTime.MaxValue).Where(s => s.Account.Id == bank).ToList();
        Assert.Equal(30_440, shares.Single(s => s.ProfileId == shop).Amount);
        Assert.Equal(60_890, shares.Single(s => s.ProfileId == profile).Amount);
        Assert.Equal(91_330, shares.Sum(s => s.Amount));

        // Compare raw persisted account lines independently of the snapshot queries.
        var expected = new Dictionary<long, long>
        {
            [bank] = 91_330, [cash] = 7_400, [loan] = -15_000, [card] = -1_000,
            [advance] = 5_000, [jar] = 0, [usd] = 200, [till] = 12_000,
            [first.Accounts.Single(a => a.Kind == AccountKind.InTransit).Id] = 0
        };
        using var db = reopened.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT TransactionId,Currency,AccountId,Amount FROM LedgerEntries ORDER BY Id";
        var balances = new Dictionary<long, long>();
        var trial = new Dictionary<(long Id, string Currency), decimal>();
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
            {
                var key = (rows.GetInt64(0), rows.GetString(1));
                var amount = rows.GetInt64(3);
                trial[key] = trial.GetValueOrDefault(key) + amount;
                if (rows.IsDBNull(2)) continue;
                var account = rows.GetInt64(2);
                balances[account] = balances.GetValueOrDefault(account) + amount;
            }
        }
        // 4 openings, 16 January events, 6 February journals, 2 extra currency partitions.
        Assert.Equal(28, trial.Count);
        Assert.All(trial.Values, value => Assert.Equal(0m, value));
        Assert.Equal(expected.OrderBy(x => x.Key), balances.OrderBy(x => x.Key));
        Assert.Equal(expected.OrderBy(x => x.Key), closing.Accounts.ToDictionary(a => a.Id, a => a.Balance).OrderBy(x => x.Key));

        // Exact quotes are 100.5 and 101.5. Ties-to-even gives 100 and 102.
        command.CommandText = "SELECT RoundingMinor,GainLossMinor FROM ExchangeRates ORDER BY TransactionId";
        using var rates = command.ExecuteReader();
        Assert.True(rates.Read());
        Assert.Equal((.5m, 2L), (decimal.Parse(rates.GetString(0), CultureInfo.InvariantCulture), rates.GetInt64(1)));
        Assert.True(rates.Read());
        Assert.Equal((-.5m, -4L), (decimal.Parse(rates.GetString(0), CultureInfo.InvariantCulture), rates.GetInt64(1)));
        Assert.False(rates.Read());
    }

    [Fact]
    public void AccountingAudit_BackdatedSettlementCannotOverpayBeforeALaterPurchase()
    {
        var bank = Add(AccountKind.Current, 2_000);
        var card = Add(AccountKind.CreditCard);
        ledger.Post(new(Kind.CardPurchase, card, 1_000, Day));
        ledger.Post(new(Kind.CardSettlement, bank, 700, Day.AddDays(2), card));
        ledger.Post(new(Kind.CardPurchase, card, 400, Day.AddDays(3)));
        var backdated = new Posting(Kind.CardSettlement, bank, 301, Day.AddDays(1), card, Fee: 5);
        Assert.Throws<InvalidOperationException>(() => ledger.Post(backdated));
        Assert.Equal(1_300, Balance(bank));
        Assert.Equal(0, Totals().Flows.Where(e => e.Category == "Transfer fee").Sum(e => e.Amount));

        ledger.Post(backdated with { Amount = 300 });
        Assert.Equal(0, Balance(card, Day.AddDays(2)));
        Assert.Equal(-400, Balance(card));
        Assert.Equal(995, Balance(bank));
        Assert.Equal(1_405, Totals().Expenses);
    }

    [Fact]
    public void AccountingAudit_MovingSettlementEarlierKeepsReversalAndRefundCredit()
    {
        var bank = Add(AccountKind.Current, 2_000);
        var card = Add(AccountKind.CreditCard);
        var purchase = ledger.Post(new(Kind.CardPurchase, card, 1_000, Day));
        var payment = ledger.Post(new(Kind.CardSettlement, bank, 600, Day.AddDays(2), card));
        ledger.Post(new(Kind.CardSettlement, bank, 400, Day.AddDays(2), card));
        ledger.Correct(payment, new(Kind.CardSettlement, bank, 600, Day.AddDays(1), card), "Wrong date");
        ledger.Post(new(Kind.Refund, card, 100, Day.AddDays(3), OriginalId: purchase));
        Assert.Equal(-400, Balance(card, Day.AddDays(1)));
        Assert.Equal(0, Balance(card, Day.AddDays(2)));
        Assert.Equal(100, Balance(card));
        Assert.Equal(1_000, Balance(bank));
        Assert.Equal(900, Totals().Expenses);
    }

    [Fact]
    public void AccountingAudit_SameInstantRefundCorrectionReleasesItsReservedAmount()
    {
        var cash = Add(AccountKind.Wallet, 1_000);
        var purchase = ledger.Post(new(Kind.Expense, cash, 600, Day, Category: "Supplies"));
        var credit = new Posting(Kind.Refund, cash, 600, Day.AddDays(2), OriginalId: purchase);
        var refund = ledger.Post(credit);
        ledger.Correct(refund, credit with { Date = Day.AddDays(1) }, "Date corrected");
        Assert.Equal(1_000, Balance(cash, Day.AddDays(1)));
        Assert.Equal(1_000, Balance(cash));
        Assert.Equal(0, Totals().Expenses);
        Assert.Throws<InvalidOperationException>(() =>
            ledger.Post(credit with { Amount = 1, Date = Day.AddDays(3) }));
    }

    [Fact]
    public void AccountingAudit_RefundConsumesRepeatedCategoriesInInvoiceOrder()
    {
        var cash = Add(AccountKind.Wallet, 1_000);
        var invoice = ledger.Post(new(Kind.Split, cash, 300, Day,
            Payments: [new(cash, 300)],
            Categories: [new("Food", 100), new("Travel", 100), new("Food", 100)]));
        var later = ledger.Post(new(Kind.Refund, cash, 150, Day.AddDays(3), OriginalId: invoice));
        Assert.Equal(new[] { ("Food", -100L), ("Travel", -50L) }, Categories(later));

        // Reserve both later category credits when an earlier refund is entered.
        var earlier = ledger.Post(new(Kind.Refund, cash, 90, Day.AddDays(1), OriginalId: invoice));
        Assert.Equal(new[] { ("Travel", -50L), ("Food", -40L) }, Categories(earlier));
        Assert.Throws<InvalidOperationException>(() =>
            ledger.Post(new(Kind.Refund, cash, 61, Day.AddDays(2), OriginalId: invoice)));
        var last = ledger.Post(new(Kind.Refund, cash, 60, Day.AddDays(4), OriginalId: invoice));
        Assert.Equal(new[] { ("Food", -60L) }, Categories(last));
        Assert.Equal(1_000, Balance(cash));
        Assert.All(Totals().Flows.GroupBy(e => e.Category), g => Assert.Equal(0, g.Sum(e => e.Amount)));

        (string Category, long Amount)[] Categories(long id) => ReadJournal(id).Entries
            .Where(e => e.Bucket == "Expense").Select(e => (e.Category, e.Amount)).ToArray();
    }
}
