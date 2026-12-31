using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    void ShowAssistant()
    {
        IAssistantProvider provider = new LocalAssistant(Db, Sinhala);
        var input = Box();
        input.MaxLength = 512;
        var output = Stack();
        void Ask()
        {
            output.Children.Clear();
            if (Private) { Info("Show balances before preparing entries."); return; }
            var result = provider.Ask(input.Text, Currency, ProfileId, DateTime.Now);
            var response = Stack(Heading(Local(result.Message)));
            if (result.Bills)
            {
                var due = Plans.Due(result.Profile, DateTime.Today)
                    .Where(item => item.Plan.Bill && item.Date >= result.From && item.Date <= result.To && item.Currency == Currency).ToList();
                Append(response, [Txt(Tr($"{result.From:d} – {result.To:d}   ·   {due.Count} next unpaid bills",
                    $"{DateLabel(result.From!.Value)} – {DateLabel(result.To!.Value)}   ·   නොගෙවූ බිල්පත් {due.Count}"), 13, Muted)], 8, 0);
                foreach (var item in due)
                    Append(response, [Apart(Txt($"{DateLabel(item.Date)}    {item.Name}"), Txt(Money(item.Remaining)))], 8, 0);
                Append(response, [Row(Btn("Bills & subscriptions", () => Go("Bills")))], 10, 0);
            }
            if (result.Amount is long total) Append(response, [Txt(Money(total), 23, Good, FontWeights.SemiBold)], 8, 0);
            if (result.Proposal is Posting draft)
            {
                var existing = Db.History(draft.Date.Date, Finance.End(draft.Date)).Any(j => !j.Reversed && j.Data.Kind == draft.Kind
                    && j.Data.AccountId == draft.AccountId && j.Data.Amount == draft.Amount);
                Append(response, [Txt($"{Money(draft.Amount)}    ·    {Stamp(draft.Date)}", 18, Good, FontWeights.SemiBold)], 10, 0);
                if (existing) Append(response, [Txt(Local("A similar transaction already exists on this day."), 14, Bad)], 8, 0);
                Append(response, [Txt(Local("Check the account, currency and amount before posting."), 13, Muted),
                    Row(Btn(Tr("Review draft", "යෝජනාව බලන්න"), () =>
                    {
                        if (draft.Kind == Kind.Transfer)
                        {
                            var accounts = Accounts(true);
                            Transfer(accounts.Single(a => a.Id == draft.AccountId), accounts.Single(a => a.Id == draft.OtherId), draft);
                        }
                        else EditTransaction(draft);
                    }, true))], 10, 0);
            }
            output.Children.Add(Card(response));
        }
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Safe(Ask); } };
        Button Example(string caption, string prompt) => Btn(caption, () => { input.Text = prompt; Ask(); });
        Add(Card(Stack(Apart(Heading(Tr("Ask about your money", "මුදල් ගැන විමසන්න")), Pill(Tr("Offline rules", "නොබැඳි රීති"))),
            Txt(Tr("Ask about income, spending, bills or profit. Describe a payment or transfer to prepare a draft.",
                "ආදායම, වියදම්, බිල්පත් හෝ ලාභය ගැන විමසන්න. ගෙවීමක් හෝ මාරුවක් විස්තර කරන්න."), 14, Muted),
            Apart(input, Btn(Tr("Ask", "විමසන්න"), Ask, true)),
            Row(Example(Tr("Food spending", "ආහාර වියදම"), Tr("How much did I spend on food this month?", "මේ මාසයේ කෑමට වියදම් කළ මුදල කීයද?")),
                Example(Tr("Bills this week", "සතියේ බිල්පත්"), Tr("What bills are due this week?", "මේ සතියේ ගෙවිය යුතු බිල්පත් මොනවාද?")),
                Example(Tr("Draft an expense", "වියදමක්"), Tr("Spent Rs. 850 on food from my wallet today.", "අද පර්ස් එකෙන් රුපියල් 850ක් කෑමට වියදම් කළා.")),
                Example(Tr("Piggy bank", "කැටය"), Tr("Added Rs. 100 to my piggy bank.", "කැටයට රුපියල් 100ක් දැම්මා."))))), output);

        var now = DateTime.Now;
        var start = new DateTime(now.Year, now.Month, 1);
        var previous = start.AddMonths(-1);
        var scope = new Scope(ProfileId, Currency);
        var history = Db.History(previous, now);
        var current = Summary.Calculate(scope, [], history.Where(j => j.Data.Date >= start));
        var past = Summary.Calculate(scope, [], history.Where(j => j.Data.Date < start));
        var trend = checked(current.Expenses - past.Expenses);
        var notes = Stack(Heading(now.ToString("MMMM yyyy", DisplayCulture)),
            Row(Pill($"{Tr("Income", "ආදායම")}   {Money(current.Income)}"), Pill($"{Tr("Expenses", "වියදම්")}   {Money(current.Expenses)}", Ink, Ground)),
            Txt(trend == 0 ? Local("Expenses so far match last month's full total.") :
                Tr($"Expenses so far are {Money(Math.Abs(trend))} {(trend > 0 ? "above" : "below")} last month's full total.",
                   $"මේ දක්වා වියදම පසුගිය මාසයේ මුළු වියදමට වඩා {Money(Math.Abs(trend))}කින් {(trend > 0 ? "වැඩියි" : "අඩුයි")}."), 14, Muted));
        var costs = current.Flows.Where(e => e.Bucket == "Expense").GroupBy(e => e.Category)
            .Select(g => (Category: g.Key, Amount: g.Sum(e => e.Amount))).Where(g => g.Amount > 0).OrderByDescending(g => g.Amount).Take(4);
        foreach (var line in costs) Append(notes, [Apart(Txt(line.Category), Txt(Money(line.Amount), 14, Ink, FontWeights.SemiBold))], 8, 0);
        var checks = Stack(Heading(Tr("Review suggestions", "සමාලෝචන යෝජනා")));
        var typical = past.Flows.Where(e => e.Bucket == "Expense" && e.Amount > 0).Select(e => e.Amount).Order().ToList();
        if (typical.Count >= 5)
        {
            var median = (typical[(typical.Count - 1) / 2] + (decimal)typical[typical.Count / 2]) / 2m;
            var unusual = current.Flows.Where(e => e.Bucket == "Expense" && e.Amount > 3m * median).MaxBy(e => e.Amount);
            if (unusual != null) Append(checks, [Txt(Tr($"{unusual.Category} · {Money(unusual.Amount)} exceeds three times last month's median expense line.",
                $"{unusual.Category} · {Money(unusual.Amount)} පසුගිය මාසයේ වියදම්වල මධ්‍යස්ථ අගය මෙන් තුන් ගුණය ඉක්මවයි."), 14, Muted)], 10, 0);
        }
        var repeats = current.Journals.Where(j => j.Data.Kind == Kind.Expense && !j.Reversed)
            .GroupBy(j => (j.Data.Date.Date, j.Data.AccountId, j.Data.Amount, j.Data.Category)).Count(g => g.Count() > 1);
        if (repeats > 0) Append(checks, [Txt(Tr($"{repeats} possible duplicate expense groups on the same day.",
            $"එකම දිනයේ නැවත ඇතුළත් වූවා විය හැකි වියදම් කාණ්ඩ {repeats}ක් ඇත."), 14, Bad)], 10, 0);
        var missing = Accounts().Where(a => a.Currency == Currency && a.Spendable && (a.VerifiedAt is null || a.VerifiedAt < now.AddDays(-30))).ToList();
        if (missing.Count > 0) Append(checks, [Txt(Tr($"{missing.Count} accounts have no verification in the last 30 days. Compare a count or statement to find missing entries.",
            $"ගිණුම් {missing.Count}ක් පසුගිය දින 30 තුළ තහවුරු කර නැත. මඟහැරුණු සටහන් සොයා ගැනීමට මුදල් ගණනයක් හෝ ගිණුම් ප්‍රකාශයක් සසඳන්න."), 14, Muted)], 10, 0);
        if (checks.Children.Count == 1) Append(checks, [Txt(Local("No review suggestions for this period."), 14, Muted)], 10, 0);
        Append(checks, [Row(Btn("Transactions", () => Go("Transactions")), Btn("Reconcile", () => Go("Reconciliation")))], 10, 0);
        Add(Pair(Card(notes), Card(checks)),
            Card(Stack(Heading(Tr("Import a receipt", "රිසිට්පතක් එක් කරන්න")),
                Txt(OfflineOcr.Available
                    ? Tr("Local OCR is available. Review all recognized values.",
                        "මෙම පරිගණකයේ OCR පහසුකම ඇත. හඳුනාගත් සියලු අගයන් පරීක්ෂා කරන්න.")
                    : Tr("View a receipt image and enter the details manually. Local OCR is unavailable.",
                        "රිසිට්පත බලා විස්තර අතින් ඇතුළත් කරන්න. මෙම පරිගණකයේ OCR පහසුකම නොමැත."), 13, Muted),
                Row(Btn("Choose receipt", ReadReceipt), Btn("Import bank statement", ImportStatement)))));
    }
}
