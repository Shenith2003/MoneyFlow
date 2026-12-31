using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    Planner Plans => new(Db);
    List<Plan> CurrentPlans() => Plans.All(ProfileId).Where(p => p.Currency == Currency).ToList();
    DateTime PlanDate(DatePicker picker) => picker.SelectedDate?.Date ?? throw new ArgumentException(Tr("Select a date.","දිනයක් තෝරන්න."));
    DateTime PlanPostingTime(DatePicker picker)
    {
        var date=PlanDate(picker);
        var now=DateTime.Now;
        if (date>now.Date) throw new ArgumentException(Tr("Choose today or earlier for a recorded payment.","අද හෝ පෙර දිනයක් තෝරන්න."));
        return date==now.Date ? now : date.AddDays(1).AddTicks(-1);
    }
    long PlanOwner(ComboBox box) => (box.SelectedItem as Profile)?.Id ?? throw new ArgumentException(Tr("Choose a profile.","පැතිකඩක් තෝරන්න."));
    Account PlanAccount(ComboBox box) => box.SelectedItem as Account
        ?? throw new ArgumentException(Tr("Choose an active account in the same profile and currency.","එම පැතිකඩ සහ මුදල් ඒකකය සහිත සක්‍රිය ගිණුමක් තෝරන්න."));
    static string PlanValue(long amount) => (amount / 100m).ToString("0.00", CultureInfo.InvariantCulture);
    static string PlanKey() => Guid.NewGuid().ToString("N");
    static readonly Cycle[] BillPeriods = [Cycle.Once, Cycle.Weekly, Cycle.Monthly, Cycle.Quarterly, Cycle.Yearly, Cycle.Daily];
    ComboBox PlanProfiles() => Pick(Db.Profiles().Where(p => ProfileId == null || p.Id == ProfileId).ToList());
    List<Account> PlanSources(long profile, bool card = false) =>
        Accounts().Where(a => a.ProfileId == profile && a.Currency == Currency &&
            (a.Spendable || card && a.Kind == AccountKind.CreditCard)).ToList();
    string PlanProfileName(Plan p) => Db.Profiles().Single(x => x.Id == p.ProfileId).Name;
    string PlanEnd(Plan p) => p.Schedule.End.HasValue ? DateLabel(p.Schedule.End.Value) : "—";
    void ClosePlan(Plan p)
    {
        RequireConsent(Tr($"Stop {p.Name}? Past payments and financial records will be kept.",
            $"{p.Name} නවත්වන්නද? පෙර ගෙවීම් සහ මූල්‍ය වාර්තා සුරැකෙනු ඇත."));
        Plans.Cancel(p.Id);
        Refresh();
    }

    void ShowBills()
    {
        var plans = CurrentPlans().Where(p => p.Bill).OrderByDescending(p => p.Active).ToList();
        var payments = Plans.Payments();
        var today = DateTime.Today;
        var subscriptions = plans.Where(p => p.Active && p.Type == PlanType.Subscription &&
            p.Schedule.Start.Date <= today && (p.Schedule.End == null || p.Schedule.End >= today));
        decimal annual = subscriptions.Sum(p => p.Schedule.AnnualRate);
        Add(Apart(Stack(Heading(Tr("Subscription costs","දායකත්ව වියදම්")),
                Txt($"{Money(checked((long)decimal.Round(annual / 12)))} / {Tr("month","මාසය")}   ·   " +
                    $"{Money(checked((long)decimal.Round(annual)))} / {Tr("year","වසර")}   ·   {Tr("Current run rate","වත්මන් අනුපාතය")}",14,Muted)),
            Btn(Tr("New bill","නව බිල්පත"), NewBill,true)));
        if (plans.Count == 0)
            Add(Empty(Tr("No scheduled payments","ගෙවීම් සැලසුම් කර නැත"),
                Tr("Set a due date for a bill or subscription. Record each payment when money changes hands.",
                   "බිල්පත් හෝ දායකත්ව සඳහා ගෙවිය යුතු දින සකසන්න. ගෙවීම සිදු වූ විට එය සටහන් කරන්න.")));
        foreach (var p in plans)
        {
            var next = Plans.Unpaid(p, payments);
            var status = PlanState(next?.Status(today) ?? (p.Active ? "Paid" : "Cancelled"));
            var buttons = new List<UIElement>();
            if (next != null) buttons.Add(Btn(Tr("Record payment","ගෙවීම සටහන් කරන්න"), () => PayCycle(next),true));
            buttons.Add(Btn(Tr("Schedule & history","කාලසටහන සහ ඉතිහාසය"), () => BillHistory(p)));
            if (p.Active && (next != null || p.Schedule.Cycle != Cycle.Once))
                buttons.Add(Btn(Tr("Cancel schedule","සැලසුම අවලංගු කරන්න"), () => ClosePlan(p)));
            Add(Card(Stack(Apart(Heading(p.Name), Pill(status, next?.Date < today ? Bad : Good)),
                Txt($"{PlanProfileName(p)}   ·   {PlanTypeName(p.Type)}   ·   {FrequencyName(p.Schedule.Cycle)}   ·   {Money(p.Schedule.Amount)}",14,Muted),
                next == null ? Txt($"{Tr("Paid in total","ගෙවූ මුළු මුදල")}  {Money(payments.Where(x => x.PlanId == p.Id && !x.Reversed).Sum(x => x.Amount))}") :
                    Txt($"{Tr("Due","නියමිත දිනය")}  {DateLabel(next.Date)}     ·     {Tr("Remaining","ඉතිරිය")}  {Money(next.Remaining)}",16),
                Row(buttons.ToArray()))));
        }
    }

    void NewBill()
    {
        var name = Box();
        var owner = PlanProfiles();
        var category = Box(Tr("Bills","බිල්පත්"));
        var amount = Box();
        var start = Day();
        var end = Day(); end.SelectedDate = null;
        var cycle = FrequencyPicker(BillPeriods,Cycle.Monthly);
        var subscription = Check(Tr("Subscription","දායකත්වය"),false);
        var reminder = Check(Tr("Remind me","සිහිපත් කරන්න"),true);
        var notes = Box();
        if (Dialog(Tr("New bill or subscription","නව බිල්පතක් හෝ දායකත්වයක්"),Stack(
            Field(Tr("Name","නම"),name), Pair(Field(Tr("Profile","පැතිකඩ"),owner),Field(Tr("Category","කාණ්ඩය"),category)),
            Pair(Field(Tr("Amount","මුදල") + $" · {Currency}",amount),Field(Tr("Repeats","නැවත"),cycle)),
            Pair(Field(Tr("First due date","පළමු නියමිත දිනය"),start),Field(Tr("End date, optional","අවසන් දිනය (විකල්ප)"),end)),
            Field(Tr("Notes","සටහන්"),notes), Row(subscription,reminder),
            Txt(Tr("This creates a schedule. Confirm actual payments separately.",
                "මෙය කාලසටහනක් සාදයි. ගෙවීම් වෙනම තහවුරු කරන්න."),13,Muted)),() =>
            Plans.Add(new(subscription.IsChecked == true ? PlanType.Subscription : PlanType.Bill,
                name.Text, PlanOwner(owner), Currency, new(PlanDate(start), Amount(amount), BillPeriods[cycle.SelectedIndex], end.SelectedDate),
                [], category.Text, notes.Text, reminder.IsChecked == true)))) Refresh();
    }

    void PayBill()
    {
        var payments = Plans.Payments();
        var options = CurrentPlans().Where(p => p.Bill)
            .Select(p => Plans.Unpaid(p,payments)).OfType<BillCycle>().OrderBy(x => x.Date).ToList();
        if (options.Count == 0)
        {
            if (Confirm(Tr("No unpaid bills in this view. Schedule a bill now?",
                "මෙහි ගෙවීමට බිල්පත් නැත. නව බිල්පතක් සාදන්නද?"))) NewBill();
            return;
        }
        var choose = Pick(options);
        if (Dialog(Tr("Pay bill","බිල්පතක් ගෙවන්න"),Field(Tr("Bill and due date","බිල්පත හා නියමිත දිනය"),choose),
            () => {},Tr("Continue","ඉදිරියට"))) PayCycle((BillCycle)choose.SelectedItem);
    }

    void BillHistory(Plan plan)
    {
        var planner = Plans;
        var payments = planner.Payments().Where(p => p.PlanId == plan.Id).ToList();
        var last = DateTime.Today.AddMonths(12);
        if (plan.Schedule.Start > last) last = plan.Schedule.Start;
        var cycles = planner.Cycles(plan,last,payments).Reverse().ToList();
        var next = planner.Unpaid(plan,payments);
        var due = Pick(cycles, next);
        var rows = Stack(Txt(plan.Notes,14,Muted));
        if (cycles.Count > 0)
        {
            var status = Txt("");
            void UpdateStatus()
            {
                if (due.SelectedItem is BillCycle b)
                    status.Text = $"{PlanState(b.Status(DateTime.Today))}   ·   {Tr("Remaining","ඉතිරිය")}  {Money(b.Remaining)}";
            }
            due.SelectionChanged += (_,_) => UpdateStatus();
            UpdateStatus();
            Append(rows,[Field(Tr("Installment through","වාරික අවසන් දිනය") + " " + DateLabel(last),due), status],12,0);
        }
        Append(rows,[RuleLine(), Heading(Tr("Linked payments","සම්බන්ධ කළ ගෙවීම්"))],12,0);
        if (payments.Count == 0) Append(rows,[Txt(Tr("No payments yet","තවමත් ගෙවීම් නැත"),14,Muted)],12,0);
        foreach (var payment in payments)
            Append(rows,[Apart(Txt($"#{payment.JournalId}  ·  {DateLabel(payment.Date)}  →  {DateLabel(payment.Due)}"),
                Txt(Money(payment.Amount) + (payment.Reversed ? "  ·  "+PlanState("Reversed") : ""),14,payment.Reversed ? Bad : Good))],10,0);
        if (Dialog(plan.Name,rows,next == null ? null : () =>
            {
                if (due.SelectedItem is not BillCycle { Remaining: > 0 }) throw new ArgumentException(Tr("Choose an unpaid installment.","නොගෙවූ වාරිකයක් තෝරන්න."));
            },Tr("Record payment","ගෙවීම සටහන් කරන්න")))
            PayCycle((BillCycle)due.SelectedItem);
    }

    sealed record ExpenseOption(long Id,string Label,Posting Data)
    {
        public override string ToString() => Label;
    }

    void PayCycle(BillCycle bill)
    {
        var p = bill.Plan;
        var account = Pick(PlanSources(p.ProfileId, true));
        var amount = Box(Private ? "" : PlanValue(bill.Remaining));
        var date = Day();
        var linked = Plans.Payments().Select(x => x.JournalId).ToHashSet();
        var expenses = Db.History().Where(j => !j.Reversed && !linked.Contains(j.Id)
            && j.Data.Kind is Kind.Expense or Kind.CardPurchase && j.Data.Amount <= bill.Remaining
            && j.Entries.Any(e => e.Bucket == "Expense" && e.ProfileId == p.ProfileId && e.Currency == p.Currency))
            .Select(j => new ExpenseOption(j.Id,$"#{j.Id}  ·  {DateLabel(j.Data.Date)}  ·  {j.Data.Description}  ·  {Money(j.Data.Amount)}",j.Data)).ToList();
        var existing = Check(Tr("Link a recorded expense","දැනටමත් සටහන් කළ වියදමක් සම්බන්ධ කරන්න"),false);
        var options = Pick(expenses);
        var pay = Stack(Field(Tr("Pay from","ගෙවන ගිණුම"),account),Pair(Field(Tr("Amount","මුදල"),amount),Field(Tr("Paid on","ගෙවූ දිනය"),date)));
        var link = Field(Tr("Unlinked expense","සම්බන්ධ නොකළ වියදම"),options);
        link.Visibility = Visibility.Collapsed;
        existing.Checked += (_,_) => { link.Visibility = Visibility.Visible; pay.Visibility = Visibility.Collapsed; };
        existing.Unchecked += (_,_) => { pay.Visibility = Visibility.Visible; link.Visibility = Visibility.Collapsed; };
        string key = PlanKey();
        if (Dialog(p.Name, Stack(Txt($"{Tr("Due","නියමිත දිනය")}  {DateLabel(bill.Date)}   ·   {Money(bill.Remaining)}",16),
            existing,pay,link),() =>
            {
                if (existing.IsChecked == true)
                {
                    if (options.SelectedItem is not ExpenseOption row) throw new ArgumentException(Tr("Choose a matching expense.","ගැළපෙන වියදමක් තෝරන්න."));
                    Plans.Link(p.Id,bill.Date,row.Id);
                }
                else
                {
                    long value = Amount(amount);
                    var source = PlanAccount(account);
                    var when=PlanPostingTime(date);
                    var similar=expenses.FirstOrDefault(x=>x.Data.AccountId==source.Id && x.Data.Amount==value &&
                        x.Data.Date.Date==when.Date && (x.Data.Description.Equals(p.Name,StringComparison.OrdinalIgnoreCase) ||
                        x.Data.Party.Equals(p.Name,StringComparison.OrdinalIgnoreCase)));
                    if (similar!=null)
                    {
                        options.SelectedItem=similar;
                        RequireConsent(Tr($"Expense #{similar.Id} has the same date, amount, account and name. Choose No to link it. Create a separate expense?",
                            $"#{similar.Id} වියදමට සමාන තොරතුරු ඇත. වෙනම වියදමක් සටහන් කරන්නද?"));
                    }
                    RequireConsent(Tr($"Post {Money(value)} from {source.Name} to pay {p.Name}?",
                        $"{p.Name} සඳහා {source.Name} ගිණුමෙන් {Money(value)} ගෙවන්නද?"));
                    Plans.Pay(p.Id,bill.Date,source.Id,value,when,key);
                }
            },Tr("Confirm payment","ගෙවීම තහවුරු කරන්න"))) Refresh();
    }
}
