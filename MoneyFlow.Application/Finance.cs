using System.Globalization;
using System.Text.RegularExpressions;
using MoneyFlow.Domain;

namespace MoneyFlow.Application;

public static partial class Finance
{
    [GeneratedRegex(@"^[+-]?(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)(?:\.[0-9]{1,2})?$")]
    private static partial Regex MoneyPattern();
    public static long Parse(string value, bool zero = false, bool signed = false)
    {
        value = value.Trim();
        if (value.Length > 32 || !MoneyPattern().IsMatch(value) ||
            !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ||
            (!signed && number < 0) || (!zero && number == 0) ||
            number > long.MaxValue/100m || number < -long.MaxValue/100m)
            throw new ArgumentException($"Enter {(signed ? "a signed" : "a positive")} amount in numbers with up to two decimal places{(zero ? " (zero allowed)" : "")}.");
        return (long)(number * 100m);
    }
    public static string Units(long minor) => (minor/100m).ToString("0.##", CultureInfo.InvariantCulture);
    public static DateTime End(DateTime value) => value.Date.AddDays(1).AddTicks(-1);
    public static (DateTime From, DateTime To) Period(string name, DateTime date, DayOfWeek first, int yearStart)
    {
        var today = date.Date;
        return (name switch {
            "Today" => today,
            "This week" => today.AddDays(-((7 + (int)today.DayOfWeek - (int)first) % 7)),
            "This year" => new DateTime(today.Year - (today.Month < yearStart ? 1 : 0), yearStart, 1),
            _ => new DateTime(today.Year, today.Month, 1)
        }, End(today));
    }
    public static bool IsTransfer(this Kind k) => k is Kind.Transfer or Kind.BankDeposit or Kind.AtmWithdrawal or Kind.SavingsDeposit or Kind.SavingsWithdrawal or Kind.Pending or Kind.Completion or Kind.Exchange;

    public static long Count(IEnumerable<CountItem> items) => items.Sum(i =>
        i.Quantity < 0 || i.Value <= 0 ? throw new ArgumentException("Check denomination and quantity.") : i.Value*i.Quantity);
}
public record Scope(long? ProfileId, string Currency, long? AccountId = null)
{
    public bool Contains(Account a) => a.Currency == Currency && (ProfileId == null || a.ProfileId == ProfileId) && (AccountId == null || a.Id == AccountId);
    public bool Contains(Entry e) => e.Currency == Currency && (ProfileId == null || e.ProfileId == ProfileId);
    public bool Matches(Journal j) => j.Entries.Any(e => Contains(e) && e.AccountId != null && (AccountId == null || e.AccountId == AccountId));
    // Each funding leg is followed by the exact category lines it funded.
    // Reversals preserve order. This also assigns a transfer fee to its source.
    public IEnumerable<Entry> Flows(Journal j)
    {
        long? funding = null;
        foreach (var line in j.Entries)
        {
            if (line.AccountId is long id) funding=id;
            if (line.Bucket is "Income" or "Expense" && Contains(line) && (AccountId==null || funding==AccountId))
                yield return line;
        }
    }
}
public record Summary(IReadOnlyList<Account> Accounts, IReadOnlyList<Journal> Journals, IReadOnlyList<Entry> Flows)
{
    public long Assets => Accounts.Where(a => a.Balance > 0).Sum(a => a.Balance);
    public long Liabilities => -Accounts.Where(a => a.Balance < 0).Sum(a => a.Balance);
    public long Net => Assets - Liabilities;
    public long Available => Accounts.Where(a => a.Spendable).Sum(a => a.Balance);
    public long Income => -Flows.Where(e => e.Bucket == "Income").Sum(e => e.Amount);
    public long Expenses => Flows.Where(e => e.Bucket == "Expense").Sum(e => e.Amount);
    public long Total(params AccountKind[] types) => Accounts.Where(a => types.Contains(a.Kind)).Sum(a => a.Balance);
    public static Summary Calculate(Scope scope, IEnumerable<Account> accounts, IEnumerable<Journal> journals)
    {
        var selected = journals.Where(scope.Matches).ToArray();
        return new(accounts.Where(scope.Contains).ToArray(), selected, selected.SelectMany(scope.Flows).ToArray());
    }
}
