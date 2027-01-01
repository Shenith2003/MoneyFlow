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
    static readonly Cycle[] BillPeriods = [Cycle.Once, Cycle.Weekly, Cycle.Monthly, Cycle.Quarterly, Cycle.Yearly, Cycle.Daily, Cycle.CustomDays];
    static readonly string[] Providers = ["", "KOKO Pay", "Mint Pay", "PayZy", "Other"];
    string ProviderLabel(string name) => name switch
    {
        "" => Tr("Regular bill or subscription","සාමාන්‍ය බිල්පතක් හෝ දායකත්වයක්"),
        "Other" => Tr("Other installments","වෙනත් වාරික"),
        _ => name
    };
    ComboBox PlanProfiles(Plan? existing = null)
    {
        var profiles = Db.Profiles().Where(p => ProfileId == null || p.Id == ProfileId).ToList();
        return Pick(profiles, existing == null ? null : profiles.Single(p => p.Id == existing.ProfileId));
    }
    List<Account> PlanSources(long profile, bool card = false) =>
        Accounts().Where(a => a.ProfileId == profile && a.Currency == Currency &&
            (a.Spendable || card && a.Kind == AccountKind.CreditCard)).ToList();
    string PlanProfileName(Plan p) => Db.Profiles().Single(x => x.Id == p.ProfileId).Name;
    string PlanEnd(Plan p) => p.Schedule.End.HasValue ? DateLabel(p.Schedule.End.Value) : "—";
    void ClosePlan(Plan p)
    {
        RequireConsent(Tr($"Stop {p.Name}? Past payments and financial records will be kept.",
            $"{p.Name} නවත්වන්නද? පෙර ගෙවීම් සහ මූල්‍ය වාර්තා සුරැකෙනු ඇත."));
        Plans.Cancel(p);
        Refresh();
    }

    void RestorePlan(Plan p)
    {
        RequireConsent(Tr($"Restore {p.Name} with its original dates and reminder settings?",
            $"{p.Name} පෙර දින සහ සිහිපත් කිරීම් සමඟ නැවත සක්‍රිය කරන්නද?"));
        Plans.Restore(p);
        Refresh();
    }

    void DeletePlan(Plan p)
    {
        var effect = p.Bill
            ? Tr("Invoice totals and payment links will be removed. Recorded expenses stay in Transactions. To keep the schedule history, cancel it instead.",
                 "බිල්පත් මුදල් හා ගෙවීම් සබැඳි ඉවත් වේ. සටහන් කළ වියදම් ගනුදෙනු තුළ පවතී. ඉතිහාසය තබා ගැනීමට සැලසුම අවලංගු කරන්න.")
            : p.Type == PlanType.Loan
            ? Tr("Due dates, scheduled payments and reminders will be removed. The loan account, outstanding balance and recorded payments will remain.",
                 "නියමිත දින, වාරික සැලැස්ම හා සිහිපත් කිරීම් ඉවත් වේ. ණය ගිණුම, හිඟ ශේෂය හා සටහන් කළ ගෙවීම් එලෙසම පවතී.")
            : Tr("This removes the plan from reports. Accounts, balances and recorded transactions stay unchanged.",
                 "සැලසුම වාර්තාවලින් ඉවත් වේ. ගිණුම්, ශේෂ හා සටහන් කළ ගනුදෙනු වෙනස් නොවේ.");
        RequireConsent(Tr($"Permanently delete the schedule for {p.Name}?", $"{p.Name} සැලසුම ස්ථිරවම මකන්නද?")+"\n\n"+effect);
        Plans.Delete(p);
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
            Row(Btn(Tr("Installments","වාරික"), () => EditBill(null, true)),
                Btn(Tr("New bill","නව බිල්පත"), NewBill,true))));
        if (plans.Count == 0)
            Add(Empty(Tr("No scheduled payments","ගෙවීම් සැලසුම් කර නැත"),
                Tr("Set a due date for a bill or subscription. Record each payment when money changes hands.",
                   "බිල්පත් හෝ දායකත්ව සඳහා ගෙවිය යුතු දින සකසන්න. ගෙවීම සිදු වූ විට එය සටහන් කරන්න.")));
        foreach (var p in plans)
        {
            var live = payments.Where(x=>x.PlanId==p.Id && !x.Reversed).ToArray();
            var next = Plans.Unpaid(p, live, out var closingCredit);
            // The next open date can be months away. Keep the most recent
            // actual settlement visible even if its credit covers entire months.
            var lastPaid=live.Length==0 ? null :
                Plans.Cycles(p,live.Max(x=>x.Due),live).LastOrDefault();
            var status = PlanState(next?.Status(today) ?? (!p.Active ? "Cancelled" : closingCredit>0 ? "Credit" : "Paid"));
            var buttons = new List<UIElement>();
            if (next != null) buttons.Add(Btn(Tr("Record payment","ගෙවීම සටහන් කරන්න"), () => PayCycle(next),true));
            if (p.Active) buttons.Add(Btn(Tr("Edit","සංස්කරණය"), () => EditBill(p)));
            else buttons.Add(Btn(Tr("Restore","ප්‍රතිසාධනය"), () => RestorePlan(p)));
            buttons.Add(Btn(Tr("Schedule & history","කාලසටහන සහ ඉතිහාසය"), () => BillHistory(p)));
            if (p.Active)
                buttons.Add(Btn(Tr("Cancel schedule","සැලසුම අවලංගු කරන්න"), () => ClosePlan(p)));
            buttons.Add(Btn(Tr("Delete","මකන්න"), () => DeletePlan(p)));
            var kind = p.InstallmentPlan ? $"{ProviderLabel(p.Provider)}   ·   {p.Installments} {Tr("installments","වාරික")}" : PlanTypeName(p.Type);
            var frequency = p.Schedule.Cycle == Cycle.CustomDays
                ? Tr($"Every {p.Schedule.Interval} days",$"දින {p.Schedule.Interval}කට වරක්") : FrequencyName(p.Schedule.Cycle);
            var totalPaid = live.Sum(x => x.Amount);
            var details = Stack(Apart(Heading(p.Name), Pill(status, next?.Date < today ? Bad : Good)),
                Txt($"{PlanProfileName(p)}   ·   {kind}   ·   {frequency}   ·   {Money(p.Schedule.Amount)}",14,Muted));
            if (p.InstallmentPlan)
                Append(details,[Txt(Tr("Purchase balance","මිලදී ගැනීමේ ඉතිරිය")+"   "+Money(p.Schedule.Amount-live.Sum(x=>x.Discount)-totalPaid),15)],8,0);
            if(lastPaid is { } last && (last.CreditOut>0 || last.Discount>0))
                Append(details,[Txt(DateLabel(last.Date)+"   ·   "+BillBreakdown(last),14,Good)],8,0);
            if(next is { CreditIn: >0 })
                Append(details,[Txt(Tr("Credit applied to next bill","ඊළඟ බිලෙන් අඩු කළ අත්තිකාරම")+"   "+Money(next.CreditIn),14,Good)],8,0);
            if(next is null && closingCredit>0 && closingCredit!=lastPaid?.CreditOut)
                Append(details,[Txt(Tr("Credit balance","අත්තිකාරම් ශේෂය")+"   "+Money(-closingCredit),14,Good)],8,0);
            Append(details,[next == null ? Txt($"{Tr("Paid in total","ගෙවූ මුළු මුදල")}  {Money(totalPaid)}") :
                Txt($"{Tr("Due","නියමිත දිනය")}  {DateLabel(next.Date)}   ·   {Money(next.Amount)}   ·   {Tr("Remaining","ඉතිරිය")}  {Money(next.Remaining)}",16),
                Row(buttons.ToArray())],12,0);
            Add(Card(details));
        }
    }

    void NewBill() => EditBill(null);

    void EditBill(Plan? bill, bool installments = false)
    {
        var name = Box(bill?.Name ?? "");
        var owner = PlanProfiles(bill);
        bool recorded = bill != null && Plans.HasBillAmounts(bill.Id);
        owner.IsEnabled = !recorded;
        var category = Box(bill?.Category ?? Tr("Bills","බිල්පත්"));
        var amount = Box(bill == null ? "" : PlanValue(bill.Schedule.Amount));
        var start = Day(bill?.Schedule.Start);
        var end = Day(); end.SelectedDate = bill?.Schedule.End;
        var cycle = FrequencyPicker(BillPeriods,bill?.Schedule.Cycle ?? Cycle.Monthly);
        var interval = Box((bill?.Schedule.Cycle == Cycle.CustomDays ? bill.Schedule.Interval : 14).ToString());
        var intervalField = Field(Tr("Every (days)","දින ගණන"),interval);
        var subscription = Check(Tr("Subscription","දායකත්වය"),bill?.Type == PlanType.Subscription);
        var reminder = Check(Tr("Remind me","සිහිපත් කරන්න"),bill?.Reminder ?? true);
        var notes = Box(bill?.Notes ?? "");
        var providers = recorded ? Providers.Where(x => (x != "") == bill!.InstallmentPlan).ToArray() : Providers;
        var provider = Pick(providers.Select(ProviderLabel).ToArray(), ProviderLabel(bill?.Provider ?? (installments ? "KOKO Pay" : "")));
        var count = Box((bill?.InstallmentPlan == true ? bill.Installments : 3).ToString());
        var countField = Field(Tr("Number of installments","වාරික ගණන"),count);
        var endField = Field(Tr("End date, optional","අවසන් දිනය (විකල්ප)"),end);
        var price = Field("",amount);
        var preview = Txt("",13,Muted);
        bool Finite() => providers[provider.SelectedIndex] != "";
        void Update()
        {
            bool finite = Finite();
            var label = (finite ? Tr("Total purchase price","මුළු මිල") : Tr("Usual bill amount","සාමාන්‍ය බිල් මුදල")) + $" · {Currency}";
            ((TextBlock)((Panel)price).Children[0]).Text = label;
            System.Windows.Automation.AutomationProperties.SetName(amount, label);
            countField.Visibility = finite ? Visibility.Visible : Visibility.Collapsed;
            endField.Visibility = subscription.Visibility = finite ? Visibility.Collapsed : Visibility.Visible;
            intervalField.Visibility = BillPeriods[cycle.SelectedIndex] == Cycle.CustomDays ? Visibility.Visible : Visibility.Collapsed;
            preview.Text = finite
                ? Tr("Enter the agreed total and interval. Rounding differences go to earlier installments. Payments are recorded manually.",
                    "එකඟ වූ මුළු මිල සහ වාර පරතරය ඇතුළත් කරන්න. බෙදීමේදී ඉතිරි වන ශත මුල් වාරිකවලට එකතු වේ. ගෙවීම් ඔබම සටහන් කරන්න.")
                : Tr("Enter each actual bill total when recording payment. Previously recorded invoices keep their dates and amounts.",
                    "ගෙවීම් සටහන් කරන විට අදාළ බිල්පතේ මුළු මුදල ඇතුළත් කරන්න. පෙර සටහන් කළ බිල්පත්වල දින සහ මුදල් නොවෙනස්ව පවතී.");
        }
        provider.SelectionChanged += (_,_) => Update();
        cycle.SelectionChanged += (_,_) => Update();
        Update();
        string title = bill != null ? Tr("Edit payment schedule","ගෙවීම් සැලසුම සංස්කරණය")
            : installments ? Tr("New installment plan","නව වාරික සැලසුම") : Tr("New bill or subscription","නව බිල්පතක් හෝ දායකත්වයක්");
        if (Dialog(title,Stack(
            Field(Tr("Payment plan","ගෙවීම් සැලසුම"),provider),
            Field(Tr("Name","නම"),name), Pair(Field(Tr("Profile","පැතිකඩ"),owner),Field(Tr("Category","කාණ්ඩය"),category)),
            Pair(price,Field(Tr("Repeats","නැවත"),cycle)),intervalField,
            Pair(Field(Tr("First due date","පළමු නියමිත දිනය"),start),Stack(endField,countField)),
            Field(Tr("Notes","සටහන්"),notes), Row(subscription,reminder),
            preview),() =>
        {
            bool finite = Finite();
            var repeats = BillPeriods[cycle.SelectedIndex];
            int days = 1, parts = 0;
            if (repeats == Cycle.CustomDays && (!int.TryParse(interval.Text,out days) || days is < 1 or > 3650))
                throw new ArgumentException(Tr("Enter an interval of 1 to 3650 days.","දින 1 සිට 3650 දක්වා පරතරයක් ඇතුළත් කරන්න."));
            if (finite && (repeats == Cycle.Once || !int.TryParse(count.Text,out parts) || parts is < 2 or > 120))
                throw new ArgumentException(Tr("Select a repeating interval and 2 to 120 installments.","නැවත සිදුවන පරතරයක් සහ වාරික 2 සිට 120 දක්වා තෝරන්න."));
            var plan = new Plan(!finite && subscription.IsChecked == true ? PlanType.Subscription : PlanType.Bill,
                name.Text, PlanOwner(owner), Currency, new(PlanDate(start), Amount(amount), repeats, finite ? null : end.SelectedDate,days),
                [], category.Text, notes.Text, reminder.IsChecked == true, Id: bill?.Id ?? 0,
                Provider: providers[provider.SelectedIndex], Installments: parts, Revision: bill?.Revision ?? 0);
            if (bill == null) Plans.Add(plan);
            else Plans.EditBill(plan);
        },width:590)) Refresh();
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

    string BillBreakdown(BillCycle b) =>
        $"{Local("Bill total")}  {Money(b.Amount)}   ·   {Local("Credit in")}  {Money(b.CreditIn)}   ·   "+
        $"{Local("Discount")}  {Money(b.Discount)}   ·   {Local("Paid")}  {Money(b.Paid)}   ·   "+
        $"{(b.Remaining<0?Tr("Credit balance","අත්තිකාරම් ශේෂය"):Local("Balance"))}  {Money(b.Remaining)}";

    void BillHistory(Plan plan)
    {
        var planner = Plans;
        var payments = planner.Payments().Where(p => p.PlanId == plan.Id).ToList();
        var last = DateTime.Today.AddMonths(12);
        if (plan.Schedule.Start > last) last = plan.Schedule.Start;
        if (plan.InstallmentPlan)
            last = plan.Schedule.Until(DateTime.MaxValue).Take(plan.Installments).Last().Due;
        if (payments.Count > 0 && payments.Max(p => p.Due) > last) last = payments.Max(p => p.Due);
        var next = planner.Unpaid(plan,payments);
        if(next!=null && next.Date>last && next.Date<=last.AddYears(5))last=next.Date;
        var cycles = planner.Cycles(plan,last,payments).Reverse().ToList();
        var due = Pick(cycles, next!=null && next.Date<=last ? next : cycles.FirstOrDefault(b=>b.Paid>0 || b.CreditIn>0));
        var rows = Stack(Txt(plan.Notes,14,Muted));
        bool changed = false;
        if (cycles.Count > 0)
        {
            var status = Txt("");
            void UpdateStatus()
            {
                if (due.SelectedItem is BillCycle b)
                    status.Text = PlanState(b.Status(DateTime.Today))+"   ·   "+BillBreakdown(b);
            }
            due.SelectionChanged += (_,_) => UpdateStatus();
            UpdateStatus();
            Append(rows,[Field(Tr("Bill dates through","බිල්පත් දින මෙදින දක්වා") + " " + DateLabel(last),due), status],12,0);
            if (plan.Active)
                Append(rows,[Row(Btn(Tr("Change this bill total","මෙම බිල්පතේ මුදල වෙනස් කරන්න"),() =>
                {
                    if (due.SelectedItem is not BillCycle selected) return;
                    var price = Box(PlanValue(selected.Amount));
                    if (Dialog(DateLabel(selected.Date), Stack(Field(Tr("Bill total","බිල්පතේ මුළු මුදල") + $" · {Currency}", price),
                        Txt(Tr("Enter the full charge before discounts and credit. Payments stay unchanged. A lower total can leave a credit.",
                            "වට්ටම් සහ අත්තිකාරම් අඩු කිරීමට පෙර මුළු ගාස්තුව දෙන්න. ගෙවීම් වෙනස් නොවේ. මුදල අඩු කළ විට ඉතිරිය අත්තිකාරමක් වේ."),13,Muted)),
                        () => planner.ChangeBillTotal(selected, Amount(price))))
                    {
                        changed = true;
                        Window.GetWindow(due).DialogResult = false;
                    }
                }))],8,0);
        }
        Append(rows,[RuleLine(), Heading(Tr("Linked payments","සම්බන්ධ කළ ගෙවීම්"))],12,0);
        if (payments.Count == 0) Append(rows,[Txt(Tr("No payments yet","තවමත් ගෙවීම් නැත"),14,Muted)],12,0);
        foreach (var payment in payments)
        {
            var info = Stack(Txt($"#{payment.JournalId}  ·  {DateLabel(payment.Date)}  →  {DateLabel(payment.Due)}"),
                Txt(Money(payment.Amount) + (payment.Discount>0?"  ·  "+Local("Discount")+"  "+Money(payment.Discount):"")+
                    (payment.Reversed ? "  ·  "+PlanState("Reversed") : ""),14,payment.Reversed ? Bad : Good));
            var actions=Row();
            if(plan.Active && !payment.Reversed)
                actions.Children.Add(Btn(Tr("Edit discount","වට්ටම වෙනස් කරන්න"),()=>{
                    var discount=Box(PlanValue(payment.Discount));
                    if(!Dialog(plan.Name+"  ·  #"+payment.JournalId,Stack(
                        Txt(Tr("Only this payment’s discount will change. Enter 0 to remove it. The paid amount stays the same.",
                            "මෙම ගෙවීමේ වට්ටම පමණක් වෙනස් වේ. එය ඉවත් කිරීමට 0 ඇතුළත් කරන්න. ගෙවූ මුදල වෙනස් නොවේ."),14,Muted),
                        Field(Local("Discount")+"  ·  "+Currency,discount)),
                        ()=>planner.ChangeDiscount(plan,payment.JournalId,Amount(discount,true))))return;
                    changed=true;
                    Window.GetWindow(rows).DialogResult=false;
                }));
            Append(actions,[Btn(Tr("Unlink","සබැඳිය ඉවත් කරන්න"),() =>
            {
                RequireConsent(Tr($"Unlink expense #{payment.JournalId} from {plan.Name}? The expense remains in Transactions. The bill balance will be recalculated.",
                    $"#{payment.JournalId} වියදම හා {plan.Name} අතර සබැඳිය ඉවත් කරන්නද? වියදම ගනුදෙනු තුළ පවතී. බිල්පතේ ශේෂය නැවත ගණනය වේ."));
                planner.UnlinkPayment(plan,payment.JournalId);
                changed = true;
                Window.GetWindow(rows).DialogResult = false;
            })],0,6);
            Append(rows,[Apart(info,actions)],10,0);
        }
        if (Dialog(plan.Name,rows,!plan.Active || cycles.Count==0 ? null : () =>
            {
                if (due.SelectedItem is not BillCycle) throw new ArgumentException(Tr("Choose a bill date.","බිල්පත් දිනයක් තෝරන්න."));
            },Tr("Record payment","ගෙවීම සටහන් කරන්න"),720))
            PayCycle((BillCycle)due.SelectedItem);
        else if (changed) Refresh();
    }

    sealed record ExpenseOption(long Id,string Label,Posting Data)
    {
        public override string ToString() => Label;
    }

    void PayCycle(BillCycle bill)
    {
        var p = bill.Plan;
        var account = Pick(PlanSources(p.ProfileId, true));
        var total = Box(Private ? "" : PlanValue(bill.Amount));
        var amount = Box(Private ? "" : PlanValue(Math.Max(0,bill.Remaining)));
        var discount = Box("0.00");
        var netInvoice = Check(Tr("My bill already deducts the previous credit","මගේ බිලෙන් කලින් ගෙවූ අත්තිකාරම දැනටමත් අඩු කර ඇත"),false);
        netInvoice.Visibility=bill.CreditIn>0?Visibility.Visible:Visibility.Collapsed;
        var date = Day();
        var payments = Plans.Payments();
        var project = p.InstallmentPlan ? Plans.PreviewInstallment(bill,payments) : null;
        var linked = payments.Select(x => x.JournalId).ToHashSet();
        var expenses = Db.History().Where(j => !j.Reversed && !linked.Contains(j.Id)
            && j.Data.Kind is Kind.Expense or Kind.CardPurchase
            && j.Entries.Any(e => e.Bucket == "Expense" && e.ProfileId == p.ProfileId && e.Currency == p.Currency))
            .Select(j => new ExpenseOption(j.Id,$"#{j.Id}  ·  {DateLabel(j.Data.Date)}  ·  {j.Data.Description}  ·  {Money(j.Data.Amount)}",j.Data)).ToList();
        var existing = Check(Tr("Link a recorded expense","දැනටමත් සටහන් කළ වියදමක් සම්බන්ධ කරන්න"),false);
        var options = Pick(expenses);
        var pay = Stack(Field(Tr("Pay from","ගෙවන ගිණුම"),account),Pair(Field(Tr("Amount paid now","දැන් ගෙවූ මුදල"),amount),Field(Tr("Paid on","ගෙවූ දිනය"),date)));
        var link = Field(Tr("Unlinked expense","සම්බන්ධ නොකළ වියදම"),options);
        link.Visibility = Visibility.Collapsed;
        var balance = Txt("",16,Good,FontWeights.SemiBold);
        var explanation = Txt("",13,Muted);
        var label = p.InstallmentPlan ? Tr("This installment total","මෙම වාරිකයේ මුළු මුදල") : Tr("Bill total for this date","මෙම දිනට අදාළ බිල්පතේ මුළු මුදල");
        long Gross() => netInvoice.IsChecked==true ? checked(Amount(total,true)+bill.CreditIn) : Amount(total);
        long Discount() => string.IsNullOrWhiteSpace(discount.Text)?0:Amount(discount,true);
        long Paid() => existing.IsChecked==true ? (options.SelectedItem as ExpenseOption)?.Data.Amount ?? 0 : Amount(amount,true);
        var previous = Txt("",14,Muted);
        string Breakdown(long credit) => $"{Local("Credit in")}  {Money(credit)}   ·   {Tr("Previous discounts","පෙර වට්ටම්")}  {Money(bill.Discount)}";
        long Available()
        {
            var price = Gross();
            var updated = project?.Invoke(price) ?? (bill with { CycleAmount = price });
            if(netInvoice.IsChecked==true && updated.CreditIn!=bill.CreditIn)
                throw new ArgumentException(Tr("This change redistributes earlier installments. Clear the credit checkbox and enter the full installment amount.",
                    "මෙම වෙනස පෙර වාරිකවල මුදල් වෙනස් කරයි. අත්තිකාරම අඩු කර ඇති බවට යෙදූ ලකුණ ඉවත් කර මුළු වාරිකය ඇතුළත් කරන්න."));
            previous.Text=Breakdown(updated.CreditIn);
            return updated.Remaining;
        }
        var apply=Btn(Tr("Use difference as discount","වෙනස වට්ටමක් ලෙස යොදන්න"),()=>
            discount.Text=PlanValue(checked(Available()-Paid())));
        var settle=Btn(Tr("Pay remaining amount","ඉතිරිය ගෙවන්න"),()=>
            amount.Text=PlanValue(Math.Max(0,checked(Available()-Discount()))));
        void Preview()
        {
            apply.IsEnabled=settle.IsEnabled=false;
            previous.Text=Breakdown(bill.CreditIn);
            balance.Foreground=Good;
            explanation.Text="";
            try
            {
                var paid=Paid();
                var open=Available();
                var reduction=Discount();
                apply.IsEnabled=paid>0 && paid<open;
                if(reduction>Gross()-bill.Discount)
                    throw new ArgumentException(Tr("Discounts cannot exceed the bill total.","වට්ටම බිලේ මුළු මුදල ඉක්මවිය නොහැක."));
                settle.IsEnabled=existing.IsChecked!=true && open>reduction && open-reduction!=paid;
                long left=checked(open-reduction-paid);
                balance.Text=(left<0?Tr("Credit balance","අත්තිකාරම් ශේෂය"):left==0?Tr("Paid in full","සම්පූර්ණයෙන් ගෙවා ඇත"):
                    Tr("Remaining after payment","ගෙවීමෙන් පසු ඉතිරිය"))+"   "+Money(left);
                if(left>0)balance.Foreground=Ink;
                explanation.Text=left<0
                    ? Tr($"{Money(checked(-left))} stays on this bill and reduces its next charges automatically.",
                        $"{Money(checked(-left))} මෙම බිලේ අත්තිකාරමක් ලෙස රැඳී ඊළඟ ගාස්තුවලින් ස්වයංක්‍රීයව අඩු වේ.")
                    : Tr("Only the amount paid is recorded as an expense. Leave the discount at 0 for a partial payment.",
                        "වියදම ලෙස සටහන් වන්නේ ගෙවූ මුදල පමණි. කොටසක් පමණක් ගෙව්වා නම් වට්ටම 0 ලෙස තබන්න.");
            }
            catch (Exception ex) when (ex is ArgumentException or OverflowException)
            {
                balance.Foreground=Bad;
                balance.Text=ex is OverflowException ? Local("Amount outside the supported range.") : Local(ex.Message);
            }
        }
        // Keep the proposed cash amount in sync only until the user edits it.
        // A manually entered amount may be a partial payment or an advance.
        bool proposed=true, settingAmount=false;
        void Recalculate()
        {
            if(proposed && existing.IsChecked!=true)
            {
                try
                {
                    settingAmount=true;
                    amount.Text=PlanValue(Math.Max(0,checked(Available()-Discount())));
                }
                catch(Exception ex) when(ex is ArgumentException or OverflowException) { }
                finally { settingAmount=false; }
            }
            Preview();
        }
        netInvoice.Click+=(_,_)=>Recalculate();
        discount.TextChanged+=(_,_)=>Recalculate();
        existing.Checked += (_,_) => { link.Visibility = Visibility.Visible; pay.Visibility = Visibility.Collapsed; Preview(); };
        existing.Unchecked += (_,_) => { pay.Visibility = Visibility.Visible; link.Visibility = Visibility.Collapsed; Recalculate(); };
        total.TextChanged += (_,_) => Recalculate();
        amount.TextChanged += (_,_) => { if(!settingAmount){ proposed=false;Preview(); } };
        options.SelectionChanged += (_,_) => Preview();
        Preview();
        string key = PlanKey();
        var form=Stack(Txt($"{Tr("Due","නියමිත දිනය")}  {DateLabel(bill.Date)}   ·   {Tr("Already paid","දැනට ගෙවා ඇත")}  {Money(bill.Paid)}",16),
            previous,
            Pair(Field(label + $" · {Currency}",total),Field(Tr("Discount this payment","මෙවර වට්ටම")+" · "+Currency,discount)),
            Txt(p.InstallmentPlan ? Tr("Changing this amount redistributes the purchase balance across unrecorded installments.",
                "මෙම මුදල වෙනස් කළ විට මිලදී ගැනීමේ ඉතිරිය තවම සටහන් නොකළ වාරික අතර බෙදේ.")
                : Tr("Enter the full charge before discounts and credit. This total applies to this bill only.",
                    "වට්ටම් හා අත්තිකාරම් අඩු කිරීමට පෙර මුළු ගාස්තුව දෙන්න. මෙම මුදල මේ බිලට පමණක් අදාළ වේ."),13,Muted));
        if(bill.CreditIn>0)Append(form,[netInvoice],8,0);
        Append(form,[existing,pay,link,Row(apply,settle),RuleLine(),balance,explanation],10,0);
        if (Dialog(p.Name,form,() =>
            {
                long price=Gross(),reduction=Discount();
                if(reduction>price-bill.Discount)
                    throw new ArgumentException(Tr("Discounts cannot exceed the bill total.","වට්ටම බිලේ මුළු මුදල ඉක්මවිය නොහැක."));
                long left=checked(Available()-reduction-Paid());
                if (existing.IsChecked == true)
                {
                    if (options.SelectedItem is not ExpenseOption row) throw new ArgumentException(Tr("Choose a matching expense.","ගැළපෙන වියදමක් තෝරන්න."));
                    Plans.Link(p.Id,bill.Date,row.Id,price,p.Revision,reduction);
                }
                else
                {
                    long value = Amount(amount,true);
                    if(value==0 && reduction==0 && left<=0 && price!=bill.Amount)
                    {
                        RequireConsent(Tr("Save this bill total using the existing credit or payments? No new expense will be posted.",
                            "පෙර ගෙවීම් හෝ අත්තිකාරම යොදා බිලේ ගාස්තුව සුරකින්නද? නව වියදමක් සටහන් නොවේ."));
                        Plans.ChangeBillTotal(bill,price);
                        return;
                    }
                    if(value==0)throw new ArgumentException(Tr("Enter the amount you actually paid. To change only the price, use Schedule & history.",
                        "ගෙවූ මුදල ඇතුළත් කරන්න. ගාස්තුව පමණක් වෙනස් කිරීමට කාලසටහන සහ ඉතිහාසය භාවිත කරන්න."));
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
                        $"{p.Name} සඳහා {source.Name} ගිණුමෙන් {Money(value)} ගෙවන්නද?")+
                        $"\n{Local("Bill total")}   {Money(price)}\n{Local("Discount")}   {Money(reduction)}\n{balance.Text}");
                    Plans.Pay(p.Id,bill.Date,source.Id,value,when,key,price,p.Revision,reduction);
                }
            },Tr("Confirm payment","ගෙවීම තහවුරු කරන්න"),630)) Refresh();
    }
}
