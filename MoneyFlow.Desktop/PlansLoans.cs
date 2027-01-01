using System.Windows;
using System.Windows.Controls;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    static bool DebtAccount(Account a) => a.Kind is AccountKind.Loan or AccountKind.Payable or AccountKind.Receivable;
    static bool Revaluable(Account a) => a.Kind is AccountKind.Property or AccountKind.Gold or AccountKind.Equipment
        or AccountKind.Vehicle or AccountKind.Investment or AccountKind.OtherAsset;
    List<Account> BalanceAccounts(DateTime? through = null) => Db.Accounts(through)
        .Where(a => (ProfileId == null || a.ProfileId == ProfileId) && a.Currency == Currency).ToList();

    void ShowLoans()
    {
        var loans = CurrentPlans().Where(p => p.Type == PlanType.Loan).ToDictionary(p => p.AccountIds.Single());
        var groups = Db.DebtGroups(ProfileId, Currency);
        var profiles = Db.Profiles().ToDictionary(p => p.Id, p => p.Name);
        Add(Apart(Pair(Stack(Txt(Tr("To receive","ලැබිය යුතු"),13,Muted), Heading(Money(groups.Sum(g => g.ToReceive)))),
                     Stack(Txt(Tr("To pay","ගෙවිය යුතු"),13,Muted), Heading(Money(groups.Sum(g => g.ToPay))))),
            Btn(Tr("Record loan","ණයක් සටහන් කරන්න"),NewLoan,true)));
        if (groups.Count == 0)
            Add(Empty(Tr("No loans recorded","ණය සටහන් කර නැත"),
                Tr("Track money lent, borrowed or paid on behalf of someone else. Record principal and interest separately.",
                    "ලබා ගත් ණය සහ ලබා දුන් ණය සටහන් කරන්න. පොලිය හා මුල් මුදල වෙන්ව සටහන් කරන්න.")));
        foreach (var group in groups)
        {
            var person = group.Person;
            var header = Stack(Heading(person?.Name ?? Tr("Unassigned accounts","පුද්ගලයෙකු තෝරා නැති ගිණුම්")),
                Txt($"{profiles[group.ProfileId]}   ·   {Tr("Agreements","ණය ගිවිසුම්")}  {group.Accounts.Count}",13,Muted));
            var rows = Stack(person == null ? header : Apart(header,
                Btn(Tr("＋  Another loan","＋  තවත් ණයක්"), () => NewLoanFor(person))),
                DebtTotals(group));
            foreach (var a in group.Accounts)
                Append(rows, [RuleLine(), DebtRow(a, loans.GetValueOrDefault(a.Id), person)], 12, 0);
            Add(Card(rows));
        }
    }

    Grid DebtTotals(DebtGroup group) => Pair(
        Txt($"{Tr("To receive","ලැබිය යුතු")}   {Money(group.ToReceive)}",14,Good,FontWeights.SemiBold),
        Txt($"{Tr("To pay","ගෙවිය යුතු")}   {Money(group.ToPay)}",14,Bad,FontWeights.SemiBold));

    StackPanel DebtRow(Account a, Plan? plan, Contact? person)
    {
        var next = plan == null ? null : Planner.Installments(plan,a,DateTime.MaxValue).FirstOrDefault();
        long balance = Math.Abs(a.Balance);
        string direction = a.Liability ? Tr("Payable","ගෙවිය යුතු") : Tr("Receivable","ලැබිය යුතු");
        var details = Stack(Apart(Txt($"#{a.Id}   ·   {a.Name}   ·   {DateLabel(a.Created)}",15,Ink,FontWeights.SemiBold),
            Pill(balance == 0 ? Tr("Settled","පියවා ඇත") : next?.Date < DateTime.Today ?
                Tr("Overdue","කල් ඉකුත් වී ඇත") : direction, balance != 0 && (a.Liability || next?.Date < DateTime.Today) ? Bad : Good)));
        string amounts = $"{direction}   {Money(balance)}";
        if (plan != null)
        {
            amounts += $"    ·    {Tr("Original","මුල් මුදල")}  {Money(plan.Principal)}" +
                $"    ·    {Tr("Repaid","පියවූ මුදල")}  {Money(Math.Max(0,plan.Principal-balance))}";
        }
        Append(details,[Txt(amounts)],8,0);
        if (next != null)
            Append(details,[Txt($"{Tr("Next installment","ඊළඟ වාරිකය")}  {DateLabel(next.Date)}    ·    {Money(next.Remaining)}    ·    {FrequencyName(next.Plan.Schedule.Cycle)}",
                13,next.Date < DateTime.Today ? Bad : Muted)],8,0);
        var actions = Row(Btn(Tr("Details & payments","විස්තර සහ ගෙවීම්"), () => DebtHistory(a,plan)),
            Btn(person == null ? Tr("Assign person","පුද්ගලයා තෝරන්න") : Tr("Change person","පුද්ගලයා වෙනස් කරන්න"),
                () => AssignDebtPerson(a,person)));
        if (!a.Archived && !a.Closed)
        {
            Append(actions,[Btn(Tr("Edit account","ගිණුම සංස්කරණය"),()=>EditAccount(a))],0,8);
            if (plan != null)
                Append(actions,[Btn(Tr("Edit terms","කොන්දේසි සංස්කරණය"),()=>EditLoanTerms(plan,a))],0,8);
        }
        if (plan != null)
            Append(actions,[Btn(Tr("Delete schedule","සැලසුම මකන්න"),()=>DeletePlan(plan))],0,8);
        Append(actions,[Btn(Tr("Delete account","ගිණුම මකන්න"),()=>DeleteAccount(a))],0,8);
        if (!a.Archived && balance > 0)
            Append(actions,[Btn(a.Liability ? Tr("Make payment","ගෙවීමක් කරන්න") : Tr("Receive payment","ගෙවීමක් ලැබීම"),
                () =>
                {
                    if (plan != null) RecordInstallment(plan,a,next?.Remaining ?? balance);
                    else
                    {
                        var cash = PlanSources(a.ProfileId).FirstOrDefault() ??
                            throw new ArgumentException(Tr("Create a cash or bank account for this profile.","මෙම පැතිකඩ සඳහා මුදල් හෝ බැංකු ගිණුමක් සාදන්න."));
                        EditTransaction(new(a.Liability ? Kind.PrincipalPaid : Kind.PrincipalReceived,
                            cash.Id,balance,DateTime.Now,a.Id,Description:a.Name,Party:person?.Name ?? ""));
                    }
                }, true)],0,8);
        Append(details,[actions],10,0);
        return details;
    }

    ComboBox DebtPicker(long profileId, Contact? selected)
    {
        var picker = Pick(Db.Contacts(profileId).Select(c => c.Name).ToArray());
        picker.IsEditable = true;
        picker.SelectedIndex = -1;
        picker.Text = selected?.Name ?? "";
        return picker;
    }

    string PersonCaption => Tr("Person or business · select or type a name","පුද්ගලයා හෝ ආයතනය · තෝරන්න හෝ නම ඇතුළත් කරන්න");

    void AssignDebtPerson(Account account, Contact? person)
    {
        var picker = DebtPicker(account.ProfileId, person);
        if (Dialog(account.Name,Stack(Field(PersonCaption,picker),
            Txt(Tr("Only the grouping changes. The account name, past entries and repayments stay as recorded.",
                "මෙම වෙනස කාණ්ඩ කිරීමට පමණි. ගිණුමේ නම, පැරණි සටහන් හා ගෙවීම් එලෙසම පවතී."),13,Muted)),
            () => Db.AssignDebt(account.Id, picker.Text))) Refresh();
    }

    void NewLoan() => NewLoanFor(null);

    int LoanInterval(ComboBox cycle, TextBox days)
    {
        if (BillPeriods[cycle.SelectedIndex] != Cycle.CustomDays) return 1;
        if (!int.TryParse(days.Text,out int value) || value is < 1 or > 3650)
            throw new ArgumentException(Tr("Enter an interval of 1 to 3650 days.","දින 1 සිට 3650 දක්වා පරතරයක් ඇතුළත් කරන්න."));
        return value;
    }

    FrameworkElement LoanFrequencyFields(ComboBox cycle, TextBox installment, TextBox days)
    {
        var amount = Field(Tr("Principal per installment","වාරිකයක මූලික මුදල"),installment);
        var interval = Field(Tr("Every (days)","දින ගණන"),days);
        void Update()
        {
            amount.Visibility = cycle.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
            interval.Visibility = BillPeriods[cycle.SelectedIndex] == Cycle.CustomDays ? Visibility.Visible : Visibility.Collapsed;
        }
        Update();
        cycle.SelectionChanged += (_,_) => Update();
        return Stack(amount,interval);
    }

    void EditLoanTerms(Plan p, Account account)
    {
        var due = Day(p.Schedule.Start);
        var cycle = FrequencyPicker(BillPeriods,p.Schedule.Cycle);
        var installment = Box(PlanValue(p.Schedule.Amount));
        var days = Box((p.Schedule.Cycle == Cycle.CustomDays ? p.Schedule.Interval : 14).ToString());
        var notes = Box(p.Notes);
        var reminder = Check(Tr("Remind me before installments","වාරික සඳහා සිහිපත් කරන්න"),p.Reminder);
        if (Dialog(Tr("Edit repayment terms","ආපසු ගෙවීමේ කොන්දේසි සංස්කරණය"),Stack(
            Heading(account.Name), Txt($"{Tr("Original principal","මුල් ණය මුදල")}   {Money(p.Principal)}"),
            Pair(Field(Tr("First due date","පළමු නියමිත දිනය"),due),Field(Tr("Repayment","ආපසු ගෙවීම"),cycle)),
            LoanFrequencyFields(cycle,installment,days),Field(Tr("Interest terms and notes","පොලී හා සටහන්"),notes),reminder,
            Txt(Tr("The new schedule starts at the first due date. Principal already repaid is applied to the earliest installments. Recorded payments stay unchanged.",
                "නව සැලසුම පළමු නියමිත දින සිට ආරම්භ වේ. පියවා ඇති මුල් මුදල පළමු වාරිකවලට යෙදේ. සටහන් කළ ගෙවීම් වෙනස් නොවේ."),13,Muted)),()=>
        {
            var amount = cycle.SelectedIndex == 0 ? p.Principal : Amount(installment);
            if (amount > p.Principal) throw new ArgumentException(Tr("A payment cannot exceed the principal.","වාරිකය මුල් මුදල ඉක්මවිය නොහැක."));
            if (PlanDate(due) < account.Created.Date) throw new ArgumentException(Tr("Choose a due date on or after the loan start.","ණය ආරම්භ කළ දිනය හෝ ඉන් පසු දිනයක් තෝරන්න."));
            Plans.Edit(p with { Name = account.Name, Notes = notes.Text, Reminder = reminder.IsChecked == true,
                Schedule = new(PlanDate(due),amount,BillPeriods[cycle.SelectedIndex],Interval:LoanInterval(cycle,days)) });
        })) Refresh();
    }

    void NewLoanFor(Contact? person)
    {
        var reference = Box();
        string[] modes = ["Borrow money","Lend money","Pay on behalf of someone","Receive on behalf of someone",
            "Existing loan owed","Existing receivable","Existing supplier payable"];
        var mode = Pick(modes.Select(PlanState).ToArray());
        var profile = PlanProfiles();
        if (person != null)
        {
            profile.SelectedItem = profile.Items.Cast<Profile>().Single(p => p.Id == person.ProfileId);
            profile.IsEnabled = false;
        }
        var name = DebtPicker(PlanOwner(profile),person);
        name.IsEnabled = person == null;
        var cash = Pick(PlanSources(PlanOwner(profile)));
        profile.SelectionChanged += (_,_) => Safe(() =>
        {
            var owner = PlanOwner(profile);
            cash.ItemsSource = PlanSources(owner);
            cash.SelectedIndex = 0;
            name.ItemsSource = Db.Contacts(owner).Select(c => c.Name).ToArray();
            name.SelectedIndex = -1;
            name.Text = "";
        });
        var cashField = Field(Tr("Cash or bank account","මුදල් හෝ බැංකු ගිණුම"),cash);
        var advisory = Txt("",13,Muted);
        void UpdateMode()
        {
            cashField.Visibility = mode.SelectedIndex < 4 ? Visibility.Visible : Visibility.Collapsed;
            advisory.Text = mode.SelectedIndex < 4
                ? Tr("This records the cash movement and creates a matching debt account.","මුදල් හුවමාරුව හා අදාළ ණය ගිණුම සටහන් වේ.")
                : Tr("This records an existing opening balance without moving cash.","මෙය ආරම්භක ශේෂයක් ලෙස සටහන් වේ.");
        }
        UpdateMode(); mode.SelectionChanged += (_,_) => UpdateMode();
        var principal = Box();
        var start = Day(); var due = Day(DateTime.Today.AddMonths(1));
        var cycle = FrequencyPicker(BillPeriods);
        var installment = Box();
        var days = Box("14");
        var values = LoanFrequencyFields(cycle,installment,days);
        var notes = Box();
        var remind = Check(Tr("Remind me before installments","වාරික සඳහා සිහිපත් කරන්න"),true);
        var key = PlanKey();
        if (Dialog(Tr("Record loan or debt","ණය සටහන් කරන්න"),Stack(
            Pair(Field(Tr("Profile","පැතිකඩ"),profile),Field(Tr("Type","වර්ගය"),mode)),
            Field(PersonCaption, name),
            Field(Tr("Loan reference or purpose (optional)","ණය යොමුව හෝ අරමුණ (විකල්ප)"),reference),
            cashField,Pair(Field(Tr("Principal","මුල් මුදල") + $" · {Currency}",principal),Field(Tr("Start date","ආරම්භක දිනය"),start)),
            Pair(Field(Tr("First due date","පළමු නියමිත දිනය"),due),Field(Tr("Repayment","ආපසු ගෙවීම"),cycle)),
            values,Field(Tr("Contact, interest terms and notes","සම්බන්ධතා, පොලී හා සටහන්"),notes),remind,advisory),() =>
            {
                long amount = Amount(principal);
                long part = cycle.SelectedIndex == 0 ? amount : Amount(installment);
                var interval = LoanInterval(cycle,days);
                var type = mode.SelectedIndex switch { 1 or 2 or 5 => AccountKind.Receivable, 3 or 6 => AccountKind.Payable, _ => AccountKind.Loan };
                var source = mode.SelectedIndex < 4 ? PlanAccount(cash) : null;
                if (part > amount) throw new ArgumentException(Tr("A payment cannot exceed the principal.","වාරිකය මුල් මුදල ඉක්මවිය නොහැක."));
                if (string.IsNullOrWhiteSpace(name.Text))
                    throw new ArgumentException(Tr("Select a person or enter a new name.","පුද්ගලයෙකු තෝරන්න හෝ අලුත් නමක් ඇතුළත් කරන්න."));
                var label = string.IsNullOrWhiteSpace(reference.Text) ? name.Text.Trim() : $"{name.Text.Trim()} · {reference.Text.Trim()}";
                RequireConsent($"{mode.SelectedItem}   ·   {label}\n{Money(amount)}   ·   {source?.Name ?? Tr("Opening balance","ආරම්භක ශේෂය")}");
                Plans.StartLoan(new(PlanType.Loan,name.Text,PlanOwner(profile),Currency,
                    new(PlanDate(due),part,BillPeriods[cycle.SelectedIndex],Interval:interval),[], modes[mode.SelectedIndex], notes.Text,
                    remind.IsChecked == true, Principal:amount),PlanPostingTime(start),type,source?.Id,key,person?.Id,reference.Text);
            },Tr("Record loan","ණය සටහන් කරන්න"),620)) Refresh();
    }

    void RecordInstallment(Plan p, Account loan, long suggested)
    {
        var cash = Pick(PlanSources(loan.ProfileId));
        var principal = Box(Private ? "" : PlanValue(suggested));
        var interest = Box("0");
        var date = Day(); var key = PlanKey();
        if (Dialog($"#{loan.Id}   ·   {loan.Name}", Stack(Txt($"{Tr("Outstanding principal","හිඟ මුල් මුදල")}   {Money(Math.Abs(loan.Balance))}",16),
            Field(loan.Liability ? Tr("Pay from","ගෙවන ගිණුම") : Tr("Receive into","ලැබෙන ගිණුම"),cash),
            Pair(Field(Tr("Principal","මුල් මුදල"),principal),Field(Tr("Interest","පොලිය"),interest)),
            Field(Tr("Payment date","ගෙවූ දිනය"),date),
            Txt(Tr("Enter actual interest charged or received. Only principal reduces the outstanding balance.",
                "සැබෑ පොලී මුදල ඇතුළත් කරන්න. ණය ශේෂය අඩු වන්නේ මුල් මුදලෙන් පමණි."),13,Muted)),() =>
            {
                var account = PlanAccount(cash);
                var payment = Amount(principal,true); var rate = Amount(interest,true);
                RequireConsent($"#{loan.Id}   ·   {loan.Name}\n{(loan.Liability ? Tr("Pay","ගෙවන්න") : Tr("Receive","ලබා ගන්න"))}   {Money(checked(payment+rate))}   ·   {account.Name}?");
                Plans.Repay(p.Id,account.Id,payment,rate,PlanPostingTime(date),key);
            },Tr("Record payment","ගෙවීම සටහන් කරන්න"))) Refresh();
    }

    void DebtHistory(Account account, Plan? plan)
    {
        var rows = Stack(Txt($"{DateLabel(account.Created)}   ·   {PlanState(plan?.Category ?? PlanAccountKind(account.Kind))}"),
            Txt(plan?.Notes ?? account.Notes,14,Muted));
        if (plan != null && account.Balance != 0)
        {
            Append(rows,[Heading(Tr("Next installments","ඊළඟ වාරික"))],12,0);
            foreach (var next in Planner.Installments(plan,account,DateTime.MaxValue).Take(12))
                Append(rows,[Apart(Txt(DateLabel(next.Date),14,next.Date < DateTime.Today ? Bad : Ink),Txt(Money(next.Remaining)))],8,0);
        }
        Append(rows,[RuleLine(),Heading(Tr("Account history","ගිණුම් ඉතිහාසය"))],12,0);
        string? reference = plan == null ? Plans.RetiredLoanReference(account.Id) : $"Loan/{plan.Id}";
        foreach (var j in Db.History().Where(j => j.Entries.Any(e => e.AccountId == account.Id)
            || (reference != null && j.Data.Plan == reference)))
            Append(rows,[Apart(Txt($"{DateLabel(j.Data.Date)}  ·  {PlanActivity(j.Data.Kind)}" + (j.Reversed ? "  ·  "+PlanState("Reversed") : "")),
                Txt(Money(Math.Abs(j.Data.Amount))))],8,0);
        Dialog(account.Name,rows);
    }

    void ShowAssets()
    {
        var accounts = BalanceAccounts().Where(a => !a.Archived || a.Balance != 0).ToList();
        long assets = accounts.Where(a=>a.Balance>0).Sum(a=>a.Balance);
        long liabilities = checked(-accounts.Where(a=>a.Balance<0).Sum(a=>a.Balance));
        Add(Apart(Stack(Txt(Tr("Net worth","ශුද්ධ වත්කම"),13,Muted),
            Txt(Money(checked(assets-liabilities)),26,Ink,FontWeights.SemiBold)),Btn(Tr("New account","නව ගිණුම"),()=>EditAccount(),true)));
        Add(Pair(Card(Stack(Txt(Tr("Assets","වත්කම්"),13,Muted),Heading(Money(assets)))),
            Card(Stack(Txt(Tr("Liabilities","වගකීම්"),13,Muted),Heading(Money(liabilities))))));
        if (accounts.Count == 0) Add(Empty(Tr("No accounts yet","තවමත් ගිණුම් නොමැත"),
            Tr("Add a bank, investment, property, debt or other account.","බැංකු, ආයෝජන, දේපළ හෝ ණය ගිණුමක් සාදන්න.")));
        var values = Db.History().Where(j=>j.Data.Kind == Kind.Valuation && !j.Reversed).ToLookup(j=>j.Data.AccountId);
        foreach (var account in accounts.OrderBy(a=>a.Liability).ThenByDescending(a=>Math.Abs(a.Balance)))
        {
            string label = PlanAccountKind(account.Kind);
            var row = Stack(Apart(Heading(account.Name),Txt(Money(account.Balance),17,account.Liability ? Bad : Ink,FontWeights.SemiBold)));
            if (Revaluable(account))
            {
                var last = values[account.Id].FirstOrDefault();
                label += last == null ? "    ·    " + Tr("Opening estimate","ආරම්භක ඇස්තමේන්තුව")
                    : $"    ·    {PlanState(last.Data.Category)}  {DateLabel(last.Data.Date)}";
                var buttons = Row(Btn(Tr("History","ඉතිහාසය"),()=>ValueHistory(account)));
                if (!account.Archived) Append(buttons,[Btn(Tr("Update value","අගය වෙනස් කරන්න"),()=>UpdateValuation(account))],0,8);
                Append(row,[Apart(Txt(label,14,Muted),buttons)],8,0);
            }
            else
                Append(row,[Txt(label + (account.Restricted || account.Sealed ? "    ·    " + Tr("Restricted","සීමා සහිත") : ""),14,Muted)],8,0);
            if (account.Kind != AccountKind.InTransit)
            {
                var manage = Row();
                if (!account.Archived && !account.Closed)
                    Append(manage,[Btn(Tr("Edit account","ගිණුම සංස්කරණය"),()=>EditAccount(account))],0,8);
                Append(manage,[Btn(Tr("Delete account","ගිණුම මකන්න"),()=>DeleteAccount(account))],0,8);
                Append(row,[manage],8,0);
            }
            Add(Card(row));
        }
    }

    void UpdateValuation(Account account)
    {
        var amount = Box(); var reason = Box();
        var verified = Check(Tr("Verified against a statement or appraisal","වාර්තාවකින් හෝ තක්සේරුවකින් තහවුරු කළා"),false);
        var key = PlanKey();
        if (Dialog(account.Name,Stack(Txt($"{Tr("Recorded","සටහන් කළ අගය")}   {Money(account.Balance)}",17),
            Field(Tr("New total value","නව මුළු අගය") + $" · {Currency}",amount),Field(Tr("Source or reason","මූලාශ්‍රය හෝ හේතුව"),reason),verified),
            () =>
            {
                var value = Amount(amount,true);
                RequireConsent($"{Tr("Record valuation change","අගය වෙනස් කිරීම සටහන් කරන්න")}   {Money(checked(value-account.Balance))}?");
                Plans.Revalue(account,value,verified.IsChecked == true,reason.Text,key);
            },Tr("Update value","අගය වෙනස් කරන්න"))) Refresh();
    }

    void ValueHistory(Account account)
    {
        long running = 0;
        var panel = Stack(Heading(Tr("Value history","අගය ඉතිහාසය")));
        foreach (var j in Db.History().Where(j=>j.Entries.Any(e=>e.AccountId==account.Id))
            .OrderBy(j=>j.Data.Date).ThenBy(j=>j.Id))
        {
            running = checked(running + j.Entries.Where(e=>e.AccountId==account.Id).Sum(e=>e.Amount));
            Append(panel,[Apart(Txt($"{DateLabel(j.Data.Date)}   ·   {PlanActivity(j.Data.Kind)}   {PlanState(j.Data.Category)}"),Txt(Money(running))),
                Txt(j.Data.Description,13,Muted)],8,0);
        }
        Dialog(account.Name,panel);
    }
}
