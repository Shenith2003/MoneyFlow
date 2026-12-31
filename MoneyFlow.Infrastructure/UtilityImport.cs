using MoneyFlow.Application;
using MoneyFlow.Domain;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MoneyFlow.Infrastructure;

public record ImportMap(int Date, int Description, int Amount, int Debit = -1,
    int Credit = -1, int Reference = -1, string DatePattern = "d/M/yyyy", bool ReverseSign = false);

public record ImportCandidate(int Row, string Description, string Status, Posting? Draft, long SignedAmount = 0);

public sealed class StatementImporter(ILedger ledger)
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static long Parse(string value)
    {
        value = value.Trim();
        if (value == "") return 0;
        if (!Regex.IsMatch(value, @"^(?:-|\+)?(?:\d+|\d{1,3}(?:,\d{3})+)(?:\.\d{1,2})?$") ||
            !decimal.TryParse(value, NumberStyles.Number, Inv, out var parsed))
            throw new FormatException("Check amount format (1,234.56)");
        return checked((long)(parsed * 100));
    }

    static DateTime ParseDate(string text, string datePattern, bool excel)
    {
        if (excel && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, Inv, out var serial)
            && serial is >= 61 and < 2958465)
            return new DateTime(1899, 12, 30).AddTicks(decimal.ToInt64(decimal.Round(serial * TimeSpan.TicksPerDay)));
        if (!DateTime.TryParseExact(text, new[] { datePattern, "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss" }, Inv,
            DateTimeStyles.AllowWhiteSpaces, out var date))
            throw new FormatException("Check date format");
        return date;
    }

    // A bank may show a single debit including the fee or list both debits.
    // Sum only the selected account's legs within a single active journal.
    static IEnumerable<long> StatementAmounts(Journal journal, long accountId)
    {
        var amounts = journal.Entries.Where(e => e.AccountId == accountId).Select(e => e.Amount).ToArray();
        return amounts.Length < 2 ? amounts : amounts.Append(amounts.Sum()).Distinct();
    }

    public List<ImportCandidate> Preview(StatementSheet sheet, Account account, ImportMap map)
    {
        var columns = new[] { map.Date, map.Description, map.Amount, map.Debit, map.Credit, map.Reference }
            .Where(index => index >= 0).ToList();
        if (map.Date < 0 || map.Description < 0 || columns.Distinct().Count() != columns.Count ||
            columns.Max() >= sheet.Headers.Length ||
            (map.Amount < 0 ? map.Debit < 0 || map.Credit < 0 : map.Debit >= 0 || map.Credit >= 0))
            throw new ArgumentException("Choose separate columns for date and description, plus either a signed amount or both debit and credit.");
        var all = ledger.History();
        var known = all.Where(j => !j.Reversed && j.Data.Kind != Kind.Reversal)
            .SelectMany(j => StatementAmounts(j, account.Id), (j, amount) => (j.Data, Amount: amount))
            .ToLookup(x => (x.Data.Date.Date, x.Amount), x => x.Data);
        var keys = all.Select(j => j.Data.Key).Where(key => !string.IsNullOrEmpty(key)).ToHashSet();
        var history = all.Where(j => j.Entries.Any(e => e.ProfileId == account.ProfileId)).ToList();
        var incomeCategories = Categorizer.Learn(history, Kind.Income);
        var expenseCategories = Categorizer.Learn(history, Kind.Expense);
        var accounts = ledger.Accounts().Where(a => a.Id != account.Id && !a.Archived && !a.Closed &&
            a.Liquid && a.Currency == account.Currency && a.Name.Length >= 3).ToList();
        var results = new List<ImportCandidate>();
        for (int index = 0; index < sheet.Rows.Count; index++)
        {
            var fields = sheet.Rows[index];
            string Get(int i) => i < 0 ? "" : fields.ElementAtOrDefault(i)?.Trim() ?? "";
            string description = Get(map.Description);
            var reference = Get(map.Reference);
            int row = index + 2;
            try
            {
                if (description.Length == 0) throw new FormatException("Missing description");
                var date = ParseDate(Get(map.Date), map.DatePattern, sheet.Excel);
                if (date < account.Created) throw new FormatException("Before account opening");
                if (date > DateTime.Now) throw new FormatException("Future date");
                long value;
                if (map.Amount >= 0) value = Parse(Get(map.Amount));
                else
                {
                    long debit = Parse(Get(map.Debit)), credit = Parse(Get(map.Credit));
                    if (debit < 0 || credit < 0 || debit != 0 && credit != 0)
                        throw new FormatException("Expected one positive debit or credit");
                    value = checked(credit - debit);
                }
                if (map.ReverseSign) value = checked(-value);
                if (value == 0) throw new FormatException("Zero amount");
                var identity = FormattableString.Invariant($"{account.Id}|{date.Ticks}|{value}|{reference.ToUpperInvariant()}|{description.ToUpperInvariant()}");
                var key = "stmt-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
                var existing = known[(date.Date, value)];
                if (!keys.Add(key) || existing.Any(p =>
                    reference != "" && reference.Equals(p.Reference, StringComparison.OrdinalIgnoreCase) ||
                    description.Equals(p.Description.Trim(), StringComparison.OrdinalIgnoreCase)
                    && (reference == "" || p.Reference == "")))
                {
                    results.Add(new(row, description, "Duplicate or matched", null, value));
                    continue;
                }
                var matches = accounts.Where(a => description.Contains(a.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                var possibleTransfer = matches.Count > 0 || Regex.IsMatch(description, @"\b(?:transfer|xfer|atm|trf|withdrawal|deposit|ceft|cefts|slips)\b", RegexOptions.IgnoreCase);
                var category = Categorizer.Suggest(description, value > 0, value > 0 ? incomeCategories : expenseCategories);
                var draft = new Posting(value > 0 ? Kind.Income : Kind.Expense, account.Id, Math.Abs(value), date,
                    Description: description, Reference: reference, Category: category, Key: key, Method: "Statement");
                if (matches.Count == 1)
                    draft = draft with { Kind = Kind.Transfer, AccountId = value < 0 ? account.Id : matches[0].Id,
                        OtherId = value > 0 ? account.Id : matches[0].Id, Category = "" };
                var status = existing.Any() ? "Possible match" : possibleTransfer ? "Possible transfer" : "Ready";
                results.Add(new(row, description, status, draft, value));
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                results.Add(new(row, description, ex is FormatException ? ex.Message : "Amount out of range", null));
            }
        }
        return results;
    }
}
