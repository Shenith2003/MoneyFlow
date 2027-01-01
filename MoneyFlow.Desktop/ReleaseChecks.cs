using System.Globalization;
using System.IO;
using MoneyFlow.Infrastructure;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MoneyFlow.Application;
using MoneyFlow.Domain;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    // The smoke process owns a fresh, disposable ledger. No handler is attached
    // to normal dialogs. Sample submissions never require external confirmation.
    Action<Window>? releaseForm;

    void CheckFullScreen()
    {
        void Press(System.Windows.Input.Key key)
        {
            var e = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(this)!, Environment.TickCount, key)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            RaiseEvent(e);
            if (!e.Handled) throw new InvalidOperationException("Full screen shortcut was not handled.");
        }
        var style = WindowStyle;
        var resize = ResizeMode;
        foreach (var original in new[]{WindowState.Normal, WindowState.Maximized})
        {
            WindowState = original;
            Press(System.Windows.Input.Key.F11);
            if (!fullScreen || WindowState != WindowState.Maximized || WindowStyle != WindowStyle.None)
                throw new InvalidOperationException("F11 did not enter full screen.");
            Press(original == WindowState.Normal ? System.Windows.Input.Key.F11 : System.Windows.Input.Key.Escape);
            if (fullScreen || WindowState != original || WindowStyle != style || ResizeMode != resize)
                throw new InvalidOperationException("Full screen did not restore the previous window.");
        }
        WindowState = WindowState.Normal;
    }

    static IEnumerable<T> CheckControls<T>(DependencyObject parent) where T : FrameworkElement
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var nested in CheckControls<T>(child)) yield return nested;
        }
    }

    void SubmitSampleForm(Action open, Action<Window> fill, string submit)
    {
        if (!smoke || !demo || releaseForm != null) throw new InvalidOperationException("Expected an isolated smoke form.");
        Exception? failure = null;
        bool submitted = false;
        releaseForm = window =>
        {
            try
            {
                fill(window);
                var save = CheckControls<Button>(window).Single(b => Equals(b.Content, Local(submit)));
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, save));
                submitted = window.DialogResult == true;
            }
            catch (Exception ex) { failure = ex; }
            finally { if (window.IsVisible) window.DialogResult = false; }
        };
        try { open(); }
        finally { releaseForm = null; }
        if (!submitted) throw new InvalidOperationException($"Sample form did not save ({submit}).", failure);
    }

    void CheckSampleForms(long wallet, DateTime when)
    {
        long counted = 0;
        List<CountItem> breakdown = [];
        SubmitSampleForm(() => Counter((amount, rows) => { counted = amount; breakdown = rows; }), window =>
        {
            var quantities = CheckControls<TextBox>(window).ToList();
            quantities.First().Text = "2"; // Two 5,000-rupee notes
            quantities.Last().Text = "3";  // Three 1-rupee coins
        }, "Use count");
        if (counted != 1_000_300 || breakdown.Count != 2 || !breakdown.Last().Coin)
            throw new InvalidOperationException("Cash counter did not preserve the notes and coins.");

        var prior = Db.History().Count;
        SubmitSampleForm(() => EntryForm(new(Kind.Expense, wallet, 0, when, Category: "Food / Lunch")), window =>
        {
            T FieldByName<T>(string key) where T : Control
            {
                var field = CheckControls<T>(window).Single(control => AutomationProperties.GetName(control) == Local(key));
                RequireTabTarget(field, Local(key));
                return field;
            }
            FieldByName<TextBox>("Amount").Text = "123.45";
            FieldByName<TextBox>("Description").Text = "Lunch · දිවා ආහාරය";
            var status = FieldByName<ComboBox>("Status / save as");
            status.SelectedItem = "Draft";
            if (status.SelectedIndex != 2 || !Equals(status.SelectedItem, "Draft"))
                throw new InvalidOperationException("Draft status is unavailable.");
        }, "Review / save");
        var saved = Db.Library().Single(s => s.Data.AccountId == wallet);
        if (saved.Frequency != "Draft" || saved.Data.Kind != Kind.Expense || saved.Data.Date != when ||
            saved.Data.Category != "Food / Lunch" || saved.Data.Description != "Lunch · දිවා ආහාරය" ||
            saved.Data.Amount != 12_345 || Db.History().Count != prior)
            throw new InvalidOperationException("Saving a draft changed its values or posted prematurely.");
        Db.PostScheduled(saved, saved.Data);
        if (Db.Library().Any(s => s.Id == saved.Id)) throw new InvalidOperationException("Posted draft was retained.");
    }

    async Task CheckStatement(long account, string currency, params (long Change, long Balance)[] expected)
    {
        vm.Page = "Reports";
        vm.Currency = currency;
        vm.AccountId = account;
        report = "Account statement";
        Refresh();
        await pageReady;
        var rows = CheckControls<Grid>(Body)
            .Select(grid => grid.Children.OfType<TextBlock>().Select(cell => cell.Text).ToArray())
            .Where(cells => cells.Length == 5).ToList();
        string[] headings = ["When", "Account", "Journal", "Change", "Balance"];
        if (rows.Count != expected.Length + 1 || !rows[0].SequenceEqual(headings.Select(Local)))
            throw new InvalidOperationException($"Unexpected {currency} statement headings or row count ({rows.Count}).");
        var name = Db.Accounts().Single(a => a.Id == account).Name;
        for (int i = 0; i < expected.Length; i++)
        {
            var (change, balance) = expected[i];
            var row = rows[i + 1];
            if (row[1] != name || row[3] != Money(change) || row[4] != Money(balance))
                throw new InvalidOperationException($"Unexpected {currency} statement change or balance on row {i + 1}.");
        }
    }

    async Task CheckSampleArchive()
    {
        if (!demo || !smoke) throw new InvalidOperationException("Requires a sample workspace.");
        var input = SecretBox(archive: true);
        if (input.MaxLength != new PasswordBox().MaxLength)
            throw new InvalidOperationException("Recovery limits differ from the original backup prompt.");
        input.Password = new string('a', 520) + "උපස්ථ-" + Guid.NewGuid().ToString("N");
        string phrase = input.Password;
        input.Clear();
        if (phrase.Length <= 512) throw new InvalidOperationException("Recovery passphrase was truncated.");
        var folder = Directory.CreateTempSubdirectory("MoneyFlow-archive-test-");
        var path = Path.Combine(folder.FullName, "archive.db");
        await Task.Run(() =>
        {
            // Isolate both the source and the restore from every open window.
            var sample = new Ledger(path);
            var profile = sample.CreateProfile("Archive check", false);
            var day = new DateTime(2025, 1, 1);
            var cash = sample.CreateAccount(new("Cash", AccountKind.Wallet, profile, Created: day), 10_000);
            var archives = new BackupVault(path);
            var file = archives.Create(folder.FullName, phrase);
            if (archives.Verify(file, phrase) != 1) throw new InvalidDataException("Unexpected archive size.");
            sample.Post(new(Kind.Expense, cash, 3_500, day.AddDays(1), Category: "Food"));
            var safety = archives.Restore(file, phrase, folder.FullName);
            var restored = new Ledger(path);
            restored.Verify();
            if (restored.Accounts().Single().Balance != 10_000 || archives.Verify(safety, phrase) != 2)
                throw new InvalidDataException("Recovery or safety backup mismatch.");
        });
        foreach (var file in folder.GetFiles()) file.Delete();
        folder.Delete();
    }

    void CheckBillCreditForm(long owner)
    {
        if(!smoke || !demo)throw new InvalidOperationException("Requires sample data.");
        vm.ProfileId=owner;
        var first=new DateTime(2025,1,1);
        vm.From=first;
        vm.To=Finance.End(first.AddMonths(2));
        vm.SetPeriod("Custom range");
        var cash=Db.CreateAccount(new("Cash",AccountKind.Wallet,owner,Created:first),2_000_000);
        var id=Plans.Add(new(PlanType.Bill,"Router",owner,"LKR",new(first,540_100,Cycle.Monthly),[]));
        Db.Post(new(Kind.Expense,cash,402_500,first,Description:"Router"));
        Go("Bills");
        var invoice=Plans.Unpaid(Plans.All(owner).Single(),Plans.Payments())!;
        SubmitSampleForm(()=>PayCycle(invoice),window=>
        {
            var fields=CheckControls<TextBox>(window).ToArray();
            var paid=fields.Single(x=>AutomationProperties.GetName(x)==Tr("Amount paid now","දැන් ගෙවූ මුදල"));
            var discount=fields.Single(x=>AutomationProperties.GetName(x).StartsWith(Tr("Discount this payment","මෙවර වට්ටම"),StringComparison.Ordinal));
            discount.Text="1376";
            if(paid.Text!="4025.00")throw new InvalidOperationException("Cash suggestion ignored a discount.");
            discount.Text="0";
            paid.Text="6000";
            if(!CheckControls<TextBlock>(window).Any(x=>x.Text.Contains(Money(-59_900))))
                throw new InvalidOperationException("The payment preview did not show credit.");
            var link=CheckControls<CheckBox>(window).Single();
            link.IsChecked=true;
            var apply=CheckControls<Button>(window).Single(b=>Equals(b.Content,Tr("Use difference as discount","වෙනස වට්ටමක් ලෙස යොදන්න")));
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,apply));
            if(discount.Text!="1376.00")throw new InvalidOperationException("Unexpected discount on a linked expense.");
        },Tr("Confirm payment","ගෙවීම තහවුරු කරන්න"));
        var feb=first.AddMonths(1);
        Plans.Pay(id,feb,cash,600_000,feb,"sample-"+owner);
        var rows=PlanReport("Bills");
        if(rows.Length!=4 || rows[1][5]!=Money(137_600) || rows[1][6]!=Money(402_500) || rows[1][7]!=Money(0)
            || rows[2][7]!=Money(-59_900) || rows[3][4]!=Money(59_900) || rows[3][7]!=Money(480_200)
            || Db.Accounts().Single(x=>x.Id==cash).Balance!=997_500)
            throw new InvalidOperationException("Unexpected bill statement or wallet balance.");
        var events=CalendarLines(first,vm.To).Where(x=>x.Scheduled).ToArray();
        if(events.Length!=1 || events[0].Amount!=Money(480_200))
            throw new InvalidOperationException("Incorrect upcoming bill after credit.");
    }

    async Task ExerciseReleaseChecks()
    {
        if (!smoke || !demo) throw new InvalidOperationException("Sample workflows require a temporary workspace.");
        await CheckSampleArchive();
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        var previousReport = report;
        try
        {
            foreach (bool sinhala in new[] { false, true })
            {
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture =
                    CultureInfo.GetCultureInfo(sinhala ? "fr-FR" : "de-DE");
                vm.Sinhala = sinhala;
                vm.Currency = "LKR";
                vm.AccountId = null;
                var disposable = Db.CreateProfile("Temporary profile", false);
                var original = Db.Profiles().Single(p=>p.Id==disposable);
                SubmitSampleForm(()=>EditProfile(original),window=>
                {
                    CheckControls<TextBox>(window).Single().Text="Reviewed profile";
                },Tr("Save","සුරකින්න"));
                var changed = Db.Profiles().Single(p=>p.Id==disposable && p.Name=="Reviewed profile");
                CheckBillCreditForm(disposable);
                var delete = Tr("Delete profile","පැතිකඩ මකන්න");
                SubmitSampleForm(()=>ReviewClear(changed),window=>
                {
                    var input=CheckControls<TextBox>(window).Single();
                    var remove=CheckControls<Button>(window).Single(b=>Equals(b.Content,delete));
                    if(remove.IsEnabled)throw new InvalidOperationException("Delete enabled without confirmation.");
                    input.Text="CLEAR ALL";
                    if(remove.IsEnabled)throw new InvalidOperationException("Accepted the wrong deletion scope.");
                    input.Text="DELETE";
                },delete);
                if(Db.Profiles().Any(p=>p.Id==disposable))throw new InvalidOperationException("Profile was not deleted.");
                var owner = Db.CreateProfile(sinhala ? "පරීක්ෂණය" : "Release check", false);
                vm.ProfileId = owner;
                var day = new DateTime(2025, 2, 3);
                vm.From = day;
                vm.To = Finance.End(day);
                vm.SetPeriod("Custom range");
                var opening = day.AddDays(-1);
                var wallet = Db.CreateAccount(new("Main wallet", AccountKind.Wallet, owner, Created: opening), 500_000);
                var jar = Db.CreateAccount(new("Savings jar", AccountKind.PiggyBank, owner, Created: opening));
                var usd = Db.CreateAccount(new("USD account", AccountKind.ForeignCurrency, owner, "USD", Created: opening));
                Db.Post(new(Kind.Income, wallet, 200_000, day, Category: "Salary"));
                Go("Accounts");
                CheckSampleForms(wallet, day.AddHours(1));
                var deposit = Db.Post(new(Kind.SavingsDeposit, wallet, 50_000, day.AddHours(2), jar, Fee: 250));
                var withdrawal = Db.Post(new(Kind.SavingsWithdrawal, jar, 10_000, day.AddHours(3), wallet));
                Db.Reverse(withdrawal, day.AddHours(4), "Duplicate withdrawal");
                Db.Reverse(deposit, day.AddHours(5), "Duplicate deposit");
                Db.Post(new(Kind.Exchange, wallet, 30_000, day.AddHours(6), usd, Fee: 100, Rate: 0.0035m, Received: 103));

                var totals = vm.Summary();
                if (totals.Income != 200_000 || totals.Expenses != 12_445 || totals.Net != 657_555 ||
                    Money(totals.Net) != (sinhala ? "රු. 6,575.55" : "Rs. 6,575.55"))
                    throw new InvalidOperationException("Regional settings changed the Sri Lankan rupee totals.");
                await CheckStatement(wallet, "LKR", (-30_100, 657_555), (50_250, 687_655), (-10_000, 637_405),
                    (10_000, 647_405), (-50_250, 637_405), (-12_345, 687_655), (200_000, 700_000));
                await CheckStatement(jar, "LKR", (-50_000, 0), (10_000, 50_000), (-10_000, 40_000), (50_000, 50_000));
                await CheckStatement(usd, "USD", (103, 103));
                var foreign = vm.Summary();
                if (foreign.Income != 0 || foreign.Expenses != 2 || foreign.Net != 103)
                    throw new InvalidOperationException("The USD exchange loss was not isolated.");
            }
            Db.Verify();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
            report = previousReport;
            vm.Load();
        }
    }
}
