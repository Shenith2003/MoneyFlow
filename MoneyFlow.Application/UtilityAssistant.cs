using System.Globalization;
using System.Text.RegularExpressions;
using MoneyFlow.Domain;

namespace MoneyFlow.Application;

public record AssistantResult(string Message, Posting? Proposal = null, long? Amount = null,
    bool Bills = false, DateTime? From = null, DateTime? To = null, long? Profile = null);

public interface IAssistantProvider
{
    AssistantResult Ask(string question, string currency, long? profileId, DateTime now);
}

public static class Categorizer
{
    static readonly (string Category, string[] Keywords)[] map =
    [
        ("Groceries", ["groceries", "keells", "cargills", "food city", "arpico", "supermarket"]),
        ("Food", ["food", "lunch", "coffee", "restaurant", "dinner", "breakfast", "කෑම", "ආහාර"]),
        ("Transport", ["bus", "taxi", "uber", "pickme", "fuel", "petrol", "ගමන්"]),
        ("Utilities", ["electricity", "water bill", "slt", "internet", "dialog", "mobitel", "විදුලි"]),
        ("Health", ["doctor", "pharmacy", "hospital", "බෙහෙත්"]),
        ("Housing", ["rent", "housing", "නිවාස"]),
        ("Education", ["school", "tuition", "education", "පන්ති"]),
        ("Salary", ["salary", "payroll", "වැටුප්", "පඩි"])
    ];
    static bool ContainsWord(string text, string keyword)
    {
        for (int start = 0; start < text.Length; )
        {
            int i = text.IndexOf(keyword, start, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return false;
            start = i + keyword.Length;
            if (keyword[0] > 127 || (i == 0 || !char.IsLetterOrDigit(text[i - 1])) &&
                (start == text.Length || !char.IsLetterOrDigit(text[start]))) return true;
        }
        return false;
    }
    public static string? Identify(string text) => map.FirstOrDefault(x =>
        x.Keywords.Any(k => ContainsWord(text, k))).Category;

    public static string Suggest(string text, bool income, IReadOnlyDictionary<string, string>? known = null)
    {
        if (known?.TryGetValue(text.Trim(), out var learned) == true) return learned;
        var match = Identify(text);
        return income ? match == "Salary" ? match : "Other income" : match ?? "Other expenses";
    }

    public static Dictionary<string, string> Learn(IEnumerable<Journal> history, Kind type)
        => history.Where(j => !j.Reversed && j.Data.Kind == type && j.Data.Category != "")
            .OrderByDescending(j => j.Data.Date)
            .SelectMany(j => new[] { j.Data.Party, j.Data.Description }.Select(s => (name: s.Trim(), j.Data.Category)))
            .Where(x => x.name.Length > 1).GroupBy(x => x.name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Category, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Only recognized intents yield a draft. Queries read signed ledger entries, including reversals.</summary>
public sealed class LocalAssistant(ILedger ledger, bool sinhala = false) : IAssistantProvider
{
    public AssistantResult Ask(string question, string currency, long? profileId, DateTime now)
    {
        string input = question.Trim().ToLowerInvariant();
        bool Has(params string[] needles) => needles.Any(input.Contains);
        if (input.Length is 0 or > 512) return new("Enter a short request, up to 512 characters.");
        var profile = ledger.Profiles().Where(p => Has(p.Name.ToLowerInvariant())).MaxBy(p => p.Name.Length);
        long? scope = profile?.Id ?? profileId;
        var accounts = ledger.Accounts().Where(a => !a.Archived && !a.Closed && a.Currency == currency &&
            (scope is null || a.ProfileId == scope) && a.Liquid).ToList();
        var month = new DateTime(now.Year, now.Month, 1);
        var start = month;
        var end = month.AddMonths(1);
        if (Has("today", "අද")) { start = now.Date; end = start.AddDays(1); }
        if (Has("yesterday", "ඊයේ")) { start = now.Date.AddDays(-1); end = now.Date; }
        if (Has("week", "සතිය", "සති "))
        {
            int first = ledger.Get("week", "Monday") == "Monday" ? 1 : 0;
            start = now.Date.AddDays(-((int)now.DayOfWeek + 7 - first) % 7);
            if (Has("last week", "පසුගිය සතිය", "ගිය සතිය")) start = start.AddDays(-7);
            if (Has("next week", "ලබන සතිය", "ඊළඟ සතිය")) start = start.AddDays(7);
            end = start.AddDays(7);
        }
        if (Has("last month", "පසුගිය මාස")) { start = month.AddMonths(-1); end = month; }
        if (Has("this year", "මේ වසර"))
        {
            int first = int.TryParse(ledger.Get("year", "1"), out int m) && m is >= 1 and <= 12 ? m : 1;
            start = new DateTime(now.Year - (now.Month < first ? 1 : 0), first, 1);
            end = start.AddYears(1);
        }
        if (Has("bills", "due", "බිල්"))
            return new("Bills due", Bills: true, From: start, To: end.AddTicks(-1), Profile: scope);
        if (Has("how much", "profit", "my spending", "total ", "what ", "කීය", "ලාභ", "?"))
        {
            var category = Categorizer.Identify(input);
            var lines = ledger.History(start, end.AddTicks(-1)).SelectMany(j => j.Entries)
                .Where(e => e.Currency == currency && (scope is null || e.ProfileId == scope)).ToList();
            if (category == null)
                category = CategoryFilter.Labels(lines.Select(e => e.Category)).Where(c => c.Length > 1 && Has(c.ToLowerInvariant())).MaxBy(c => c.Length);
            long Sum(string bucket, bool all = false) => lines.Where(e => e.Bucket == bucket &&
                (all || category is null || CategoryFilter.Matches(e.Category, category))).Sum(e => e.Amount);
            var range = sinhala ? $"{start:yyyy-MM-dd} – {end.AddDays(-1):yyyy-MM-dd}" : $"{start:d} – {end.AddDays(-1):d}";
            if (Has("profit", "ලාභ")) return new(sinhala ? $"ශුද්ධ ආදායම · {range}" : $"Net income · {range}", Amount: checked(-Sum("Income", true) - Sum("Expense", true)));
            if (Has("income", "earn", "ආදාය")) return new(sinhala ? $"{category ?? "සියලු"} ආදායම් · {range}" : $"{category ?? "All"} income · {range}", Amount: checked(-Sum("Income")));
            if (Has("spend", "spent", "expense", "වියද")) return new(sinhala ? $"{category ?? "සියලු"} වියදම් · {range}" : $"{category ?? "All"} expenses · {range}", Amount: Sum("Expense"));
            return new("Ask about income, expenses, profit or bills due. Include a category or profile name to narrow the result.");
        }
        if (accounts.Count == 0) return new("Add a cash or bank account for this profile and currency first.");
        var numbers = Regex.Matches(input, @"(?<![\d,.-])(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d{1,2})?(?!\d|[,.]\d)");
        if (numbers.Count != 1 || !decimal.TryParse(numbers[0].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal amount)
            || amount <= 0 || amount > long.MaxValue / 100m)
            return new("Use one positive amount with at most two decimal places, for example Rs. 850.");
        long minor = decimal.ToInt64(amount * 100);
        var date = Has("yesterday", "ඊයේ") ? now.AddDays(-1) : now;
        var named = accounts.Where(a => Has(a.Name.ToLowerInvariant()))
            .OrderBy(a => input.IndexOf(a.Name, StringComparison.OrdinalIgnoreCase)).ThenByDescending(a => a.Name.Length).ToList();
        if (scope == null && named.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            return new("The account name occurs in several profiles. Choose one profile before drafting.");
        var preferred = ledger.Get("wallet");
        var wallet = accounts.FirstOrDefault(a => a.Id.ToString(CultureInfo.InvariantCulture) == preferred)
            ?? accounts.FirstOrDefault(a => a.Kind == AccountKind.Wallet);
        if (Has("transfer", "piggy", "කැට", "මාරු"))
        {
            var target = named.Skip(1).FirstOrDefault();
            if (Has("piggy", "කැට")) target ??= named.FirstOrDefault(a => a.Physical) ?? accounts.FirstOrDefault(a => a.Physical);
            if (target == null && Has("wallet", "පර්ස්")) target = wallet;
            var source = named.FirstOrDefault(a => a != target) ?? wallet;
            if (target == null || source == null || source == target)
                return new("Name both accounts, with the source first. Check the selected profile and currency.");
            return new($"{(sinhala ? "මාරුව බලන්න" : "Review transfer")} · {source.Name} → {target.Name}", new Posting(Kind.Transfer, source.Id, minor,
                date, target.Id, Description: question));
        }
        bool income = Has("received", "earned", "income", "salary", "ලැබුණ", "ලැබු");
        if (!income && !Has("spent", "paid", "expense", "bought", "වියද", "ගෙව්"))
            return new("Try “Spent Rs. 850 on food from my wallet today” or “Transferred Rs. 5,000 from BOC to my wallet”.");
        var account = named.FirstOrDefault() ?? wallet ?? accounts[0];
        var kind = income ? Kind.Income : Kind.Expense;
        var categoryName = Categorizer.Suggest(input, income);
        var review = sinhala ? income ? "ආදායම බලන්න" : "වියදම බලන්න" : $"Review {kind}";
        return new($"{review} · {account.Name} · {categoryName}", new Posting(kind, account.Id, minor, date,
            Category: categoryName, Description: question));
    }
}
