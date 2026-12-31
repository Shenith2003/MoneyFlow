using Microsoft.Win32;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    sealed class StatementRow(ImportCandidate item, Account source, Dictionary<string, Account> transfers, bool sinhala)
    {
        public string Status => $"{item.Row} · {InterfaceText.Get(item.Status, sinhala)}";
        public string Day => item.Draft?.Date.ToString("yyyy-MM-dd") ?? "";
        public string Detail => item.Description;
        public string Value => Finance.Units(item.SignedAmount);
        public bool Include { get; set; } = item.Status == "Ready";
        public string Category { get; set; } = item.Draft?.Category ?? "";
        public string Target { get; set; } = item.Draft?.Kind == Kind.Transfer
            ? transfers.Single(x => x.Value.Id == (item.SignedAmount > 0 ? item.Draft!.AccountId : item.Draft!.OtherId)).Key
            : InterfaceText.Get("Income / expense", sinhala);
        public Posting Build()
        {
            var draft = item.Draft ?? throw new ArgumentException(sinhala
                ? $"{item.Row} පේළිය ගැළපී ඇත, නැවත ඇතුළත් වී ඇත හෝ වලංගු නොවේ. එය ඉවත් කරන්න."
                : $"Row {item.Row} is matched, duplicated or invalid. Exclude it.");
            if (transfers.TryGetValue(Target, out var other))
                return draft with { Kind = Kind.Transfer, AccountId = item.SignedAmount > 0 ? other.Id : source.Id,
                    OtherId = item.SignedAmount > 0 ? source.Id : other.Id, Category = "" };
            if (string.IsNullOrWhiteSpace(Category)) throw new ArgumentException(sinhala
                ? $"{item.Row} පේළියට කාණ්ඩයක් ඇතුළත් කරන්න." : $"Enter a category for row {item.Row}.");
            return draft with { Kind = item.SignedAmount > 0 ? Kind.Income : Kind.Expense,
                AccountId = source.Id, OtherId = null, Category = Category.Trim() };
        }
    }

    void ImportStatement()
    {
        if (Private) { Info("Show balances before reviewing statement amounts."); return; }
        var accounts = Accounts().Where(a => a.Liquid && !a.Physical).ToArray();
        if (accounts.Length == 0) { Info("Create a cash or bank account to import a statement."); return; }
        var picker = new OpenFileDialog { Filter = Tr("Bank statements", "බැංකු ප්‍රකාශ") + " (*.csv, *.xlsx)|*.csv;*.xlsx" };
        if (picker.ShowDialog(Host) != true) return;
        var profiles = Db.Profiles().ToDictionary(x => x.Id, x => x.Name);
        string AccountLabel(Account a) => $"{a.Name} · {a.Currency} · {profiles[a.ProfileId]}";
        var selected = Pick(accounts.Select(AccountLabel), AccountLabel(accounts.FirstOrDefault(a => a.Id == vm.AccountId) ?? accounts[0]));
        var skip = Box("0");
        var separator = LocalPick(new[] { "Auto", "Comma", "Tab", "Semicolon" });
        int offset = 0;
        if (!Dialog(Local("Statement source"), Stack(Txt(Path.GetFileName(picker.FileName), 15),
            Field("Destination account and currency", selected),
            Pair(Field("Rows before header", skip), Field("CSV delimiter", separator)),
            Txt(Local("Use UTF-8 CSV or the first sheet of an Excel workbook. Amounts must use a decimal point and optional comma grouping."), 13, Muted)),
            () =>
            {
                if (!int.TryParse(skip.Text, out offset) || offset < 0) throw new ArgumentException("Enter a nonnegative header offset.");
            }, "Map columns")) return;
        var account = accounts[selected.SelectedIndex];
        string delimiter = new[] { "", ",", "\t", ";" }[separator.SelectedIndex];
        string path = picker.FileName;
        var sheet = UtilityWork("Reading statement…", () => Tabular.Read(path, offset, delimiter));
        var template = "statement-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", sheet.Headers))));
        var saved = JsonSerializer.Deserialize<ImportMap?>(Db.Get(template, "null"));
        var names = sheet.Headers.Prepend(Local("None")).ToArray();
        ComboBox Column(int? remembered, params string[] hints)
        {
            int index = remembered ?? Array.FindIndex(sheet.Headers, h => hints.Any(s => h.Contains(s, StringComparison.OrdinalIgnoreCase)));
            var c = Pick(names);
            c.SelectedIndex = Math.Clamp(index + 1, 0, names.Length - 1);
            return c;
        }
        var day = Column(saved?.Date, "date", "දිනය");
        var payee = Column(saved?.Description, "description", "particular", "narration", "remark", "detail", "payee", "විස්තර", "විස්තරය");
        var debit = Column(saved?.Debit, "debit", "withdraw", "හර");
        var credit = Column(saved?.Credit, "credit", "deposit", "බැර");
        var signed = Column(saved?.Amount ?? (debit.SelectedIndex != 0 || credit.SelectedIndex != 0 ? -1 : null), "amount", "value", "මුදල", "අගය");
        var reference = Column(saved?.Reference, "ref", "යොමු");
        var pattern = Pick(new[] { "d/M/yyyy", "M/d/yyyy", "yyyy-MM-dd", "d-M-yyyy", "d-MMM-yyyy", "d.M.yyyy", "d/M/yyyy HH:mm:ss" }, saved?.DatePattern);
        pattern.IsEditable = true;
        var reverse = Check("Reverse signs (debits positive)", saved?.ReverseSign == true);
        var remember = Check("Save mapping for these column headers", true);
        var mapping = Stack(Txt(Tr($"{sheet.Rows.Count:N0} rows", $"පේළි {sheet.Rows.Count:N0}") + $" · {AccountLabel(account)}", 15, Ink, FontWeights.SemiBold),
            Pair(Field("Date column", day), Field("Date format", pattern)),
            Pair(Field("Description", payee), Field("Reference (optional)", reference)),
            Txt(Local("Map one signed amount or a debit and credit pair."), 13, Muted),
            Columns([1, 1, 1], Field("Signed amount", signed), Field("Debit", debit), Field("Credit", credit)), reverse, remember);
        List<ImportCandidate> preview = [];
        if (!Dialog(Local("Map statement columns"), mapping, () =>
        {
            var map = new ImportMap(day.SelectedIndex - 1, payee.SelectedIndex - 1, signed.SelectedIndex - 1, debit.SelectedIndex - 1,
                credit.SelectedIndex - 1, reference.SelectedIndex - 1, pattern.Text, reverse.IsChecked == true);
            preview = UtilityWork("Checking for matches…", () => new StatementImporter(Db).Preview(sheet, account, map));
            if (remember.IsChecked == true) Db.Set(template, JsonSerializer.Serialize(map));
        }, "Review rows", 670)) return;

        var options = Accounts(true).Where(a => a.Liquid && a.Id != account.Id && a.Currency == account.Currency)
            .ToDictionary(a => $"{a.Name} · {profiles[a.ProfileId]} (#{a.Id})", a => a);
        var rows = preview.Select(r => new StatementRow(r, account, options, Sinhala)).ToList();
        var grid = new DataGrid
        {
            ItemsSource = rows, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            Height = 360, RowHeight = 34, IsReadOnly = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            EnableRowVirtualization = true, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = Line
        };
        grid.Columns.Add(new DataGridCheckBoxColumn { Header = Local("Post"), Binding = new Binding("Include"), Width = 54 });
        void Col(string header, string field, int width, bool edit = false) => grid.Columns.Add(new DataGridTextColumn
            { Header = Local(header), Binding = new Binding(field), IsReadOnly = !edit, Width = width });
        Col("Row · status", "Status", 172);
        Col("Date", "Day", 104);
        Col("Description", "Detail", 190);
        Col(account.Currency, "Value", 106);
        grid.Columns.Add(new DataGridComboBoxColumn { Header = Local("Type or other account"), ItemsSource = options.Keys.Prepend(Local("Income / expense")).ToArray(),
            SelectedItemBinding = new Binding("Target"), Width = 195 });
        Col("Category", "Category", 154, true);
        var ready = rows.Count(r => r.Include);
        if (Dialog(Local("Review statement"), Stack(Heading($"{AccountLabel(account)}   ·   " +
            Tr($"{ready:N0} ready   ·   {rows.Count - ready:N0} held for review", $"සූදානම් {ready:N0}   ·   සමාලෝචනයට {rows.Count - ready:N0}")),
            Txt(Local("Double-click a cell to edit. For an internal transfer, choose the other account. Check possible matches before including them. Matched, duplicate and invalid rows stay excluded."), 13, Muted),
            grid), () =>
        {
            grid.CommitEdit(DataGridEditingUnit.Cell, true);
            grid.CommitEdit(DataGridEditingUnit.Row, true);
            var batch = rows.Where(x => x.Include).Select(x => x.Build()).OrderBy(x => x.Date)
                .ThenBy(x => x.Kind == Kind.Income || x.OtherId == account.Id ? 0 : 1).ToArray();
            if (batch.Length == 0) throw new ArgumentException("Select at least one valid row.");
            long change = batch.Sum(x => x.Kind == Kind.Income || x.OtherId == account.Id ? x.Amount : -x.Amount);
            int transfers = batch.Count(x => x.Kind == Kind.Transfer), income = batch.Count(x => x.Kind == Kind.Income);
            int expenses = batch.Count(x => x.Kind == Kind.Expense);
            RequireConsent(Tr(
                $"Post {batch.Length:N0} transactions to {AccountLabel(account)}?\n\n{transfers} transfers\n{income} income\n{expenses} expenses\n\nNet movement   {Money(change, account.Currency)}",
                $"{AccountLabel(account)} වෙත ගනුදෙනු {batch.Length:N0}ක් සටහන් කරන්නද?\n\nමාරු {transfers}\nආදායම් {income}\nවියදම් {expenses}\n\nශුද්ධ වෙනස   {Money(change, account.Currency)}"));
            UtilityWork("Posting validated transactions…", () => Db.PostBatch(batch));
        }, "Confirm batch", 1060)) Refresh();
    }
}
