using System.Windows;
using System.Windows.Controls;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    FrameworkElement PlanBar(long value, long total)
    {
        var bar = new ProgressBar
        {
            Minimum=0,Maximum=100,Height=7,Background=Line,BorderThickness=new Thickness(0),
            Foreground=value > total ? Bad : Good,
            Value=Private || total <= 0 ? 0 : (double)Math.Clamp(100m*value/total,0,100),
            Visibility=Private ? Visibility.Collapsed : Visibility.Visible
        };
        return bar;
    }

    void ShowBudgets()
    {
        var active = CurrentPlans().Where(p=>p.Active && p.Type == PlanType.Budget).ToList();
        Add(Apart(Heading(Tr("Spending limits","වියදම් සීමා")),Btn(Tr("New budget","නව අයවැයක්"),NewBudget,true)));
        if (active.Count == 0)
        {
            Add(Empty(Tr("No spending limits","වියදම් සීමා නොමැත"),
                Tr("Set a monthly or annual limit for all spending or one expense category.",
                    "සියලු වියදම් හෝ එක් කාණ්ඩයක් සඳහා මාසික හෝ වාර්ෂික සීමාවක් සකසන්න.")));
            return;
        }
        var history = Db.History(active.Min(p=>p.Schedule.Start), DateTime.Now);
        foreach (var p in active)
        {
            var b = Planner.Budget(p,DateTime.Today,history);
            Add(Card(Stack(Apart(Heading(p.Name),Pill(b.Remaining < 0 ? Tr("Overspent","සීමාව ඉක්මවා ඇත")
                : b.Start > DateTime.Today ? Tr("Upcoming","ඉදිරියට") : FrequencyName(p.Schedule.Cycle),
                b.Remaining < 0 ? Bad : Good)),
                Txt($"{PlanProfileName(p)}    ·    {(p.Category.Length == 0 ? Tr("All expenses","සියලු වියදම්") : p.Category)}    ·    " +
                    $"{DateLabel(b.Start)} – {DateLabel(b.End)}",14,Muted),
                Columns([1,1,1],Metric(Tr("Limit","සීමාව"),b.Limit),Metric(Tr("Spent","වියදම් කළ"),b.Spent),
                    Metric(Tr("Remaining","ඉතිරිය"),b.Remaining)),PlanBar(b.Spent,b.Limit),
                Apart(Txt(p.Carry ? $"{Tr("Carried forward","ඉදිරියට ගෙනා")}  {Money(b.BroughtForward)}" : "",13,Muted),
                    Btn(Tr("End budget","අයවැය නවත්වන්න"),()=>ClosePlan(p))))));
        }
    }

    void NewBudget()
    {
        var owner = PlanProfiles(); var name = Box(); var category = Box();
        var amount = Box(); var start = Day();
        var cycle = LocalPick(new[] { Cycle.Monthly,Cycle.Yearly });
        var carry = Check(Tr("Carry unused funds into the next period","භාවිත නොකළ මුදල් ඉදිරියට ගෙන යන්න"),false);
        var remind = Check(Tr("Alert me at the spending limit","සීමාවේදී දැනුම් දෙන්න"),true);
        if (Dialog(Tr("New budget","නව අයවැයක්"),Stack(
            Field(Tr("Name","නම"),name), Pair(Field(Tr("Profile","පැතිකඩ"),owner),Field(Tr("Limit","සීමාව")+$" · {Currency}",amount)),
            Field(Tr("Expense category · leave blank for all","වියදම් කාණ්ඩය · සියල්ල සඳහා හිස්ව තබන්න"),category),
            Pair(Field(Tr("Frequency","වාර ගණන"),cycle),Field(Tr("Start month","ආරම්භක මාසය"),start)),
            carry,remind),()=>Plans.Add(new(PlanType.Budget,name.Text,PlanOwner(owner),Currency,
                new(PlanDate(start),Amount(amount),(Cycle)cycle.SelectedItem),[],category.Text,
                Reminder:remind.IsChecked==true,Carry:carry.IsChecked==true)))) Refresh();
    }

    void ShowGoals()
    {
        var goals = CurrentPlans().Where(p=>p.Active && p.Type == PlanType.Goal).ToList();
        Add(Apart(Heading(Tr("Linked savings","සම්බන්ධිත ඉතුරුම්")),Btn(Tr("New goal","නව ඉලක්කයක්"),NewGoal,true)));
        if (goals.Count == 0)
        {
            Add(Empty(Tr("No savings goals yet","ඉතුරුම් ඉලක්ක නොමැත"),
                Tr("Choose a target and link one or more accounts. Progress follows their balances.",
                    "ඉලක්කයක් සමඟ ගිණුම් සම්බන්ධ කරන්න. ගිණුම් ශේෂයෙන් ප්‍රගතිය පෙන්වයි.")));
            return;
        }
        var accounts = BalanceAccounts();
        var history = Db.History(goals.Min(p=>p.Schedule.Start),DateTime.Now);
        foreach (var p in goals)
        {
            var g = Planner.Goal(p,accounts,history,DateTime.Today);
            var linked = accounts.Where(a=>p.AccountIds.Contains(a.Id)).ToList();
            var due = p.Schedule.End == null ? "" : $"    ·    {Tr("Target date","ඉලක්ක දිනය")}  {PlanEnd(p)}";
            var forecast = g.Forecast == null || g.Remaining == 0 ? "" : $"    ·    {Tr("Forecast","ඇස්තමේන්තුව")}  {DateLabel(g.Forecast.Value)}";
            var actions = Row(Btn(Tr("History","ඉතිහාසය"),()=>GoalHistory(g)),Btn(Tr("End goal","ඉලක්කය නවත්වන්න"),()=>ClosePlan(p)));
            var available = linked.Where(a=>!a.Archived && !a.Closed).ToList();
            if (available.Count!=0)
                Append(actions,[Btn(Tr("Contribute","එක් කරන්න"),()=>
                {
                    var target = Pick(available);
                    if (available.Count == 1 || Dialog(p.Name,Field(Tr("To account","ලැබෙන ගිණුම"),target),()=>{},Tr("Continue","ඉදිරියට")))
                        Transfer(null,PlanAccount(target));
                },true)],0,8);
            Add(Card(Stack(Apart(Heading(p.Name),Pill(g.Remaining==0 ? Tr("Completed","සම්පූර්ණයි") : PlanProfileName(p))),
                Txt(string.Join("   ·   ",linked.Select(a=>a.Name)),14,Muted),
                Columns([1,1,1],Metric(Tr("Saved","ඉතුරු කළ"),g.Balance),Metric(Tr("Target","ඉලක්කය"),p.Schedule.Amount),
                    Metric(Tr("Remaining","ඉතිරිය"),g.Remaining)),PlanBar(Math.Min(g.Balance,p.Schedule.Amount),p.Schedule.Amount),
                Txt($"{Tr("Contributions","දායකත්ව")}  {g.History.Count(x=>x.Amount>0)}{due}{forecast}",13,Muted),actions)));
        }
    }

    void NewGoal()
    {
        var owner = PlanProfiles(); var name = Box(); var amount = Box();
        var start = Day(); var end = Day(); end.SelectedDate=null;
        var panel = Stack();
        var selected = new Dictionary<long,CheckBox>();
        void LoadChoices()
        {
            panel.Children.Clear(); selected.Clear();
            foreach (var a in Accounts().Where(a=>a.ProfileId==PlanOwner(owner) && a.Currency==Currency &&
                (a.Liquid || a.Kind is AccountKind.Investment or AccountKind.FixedDeposit)))
            {
                var check = Check($"{a.Name}    ·    {Money(a.Balance)}",false);
                selected.Add(a.Id,check);
                Append(panel,[check],10,0);
            }
            if (selected.Count == 0) panel.Children.Add(Txt(Tr("Create an account in this profile and currency first.",
                "පළමුව මෙම පැතිකඩ හා මුදල් ඒකකය යටතේ ගිණුමක් සාදන්න."),14,Muted));
        }
        LoadChoices(); owner.SelectionChanged += (_,_)=> Safe(LoadChoices);
        if (Dialog(Tr("New goal","නව ඉලක්කයක්"),Stack(Field(Tr("Name","නම"),name),
            Pair(Field(Tr("Profile","පැතිකඩ"),owner),Field(Tr("Target","ඉලක්කය")+$" · {Currency}",amount)),
            Pair(Field(Tr("Track contributions from","දායකත්ව ආරම්භය"),start),
                Field(Tr("Target date, optional","ඉලක්ක දිනය (විකල්ප)"),end)),
            Heading(Tr("Linked accounts","සම්බන්ධ ගිණුම්")),panel,
            Txt(Tr("The full balances count toward this goal. Linking an account leaves net worth unchanged.",
                "සම්පූර්ණ ශේෂය ඉලක්කයට ගණනය වේ. ශුද්ධ වත්කම වෙනස් නොවේ."),13,Muted)),()=>
            Plans.Add(new(PlanType.Goal,name.Text,PlanOwner(owner),Currency,
                new(PlanDate(start),Amount(amount),End:end.SelectedDate),selected.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToArray())))) Refresh();
    }

    void GoalHistory(GoalStatus g)
    {
        int days = Math.Max(1,(DateTime.Today-g.Plan.Schedule.Start).Days+1);
        var incoming = g.History.Where(x=>x.Amount>0).ToList();
        var rows = g.History.Select(h=>new[] {DateLabel(h.Date),PlanActivity(h.Kind),$"#{h.JournalId}",Money(h.Amount)}).ToList();
        Dialog(g.Plan.Name,Stack(Txt($"{Tr("Contributions","දායකත්ව")}  {incoming.Count}    ·    {days} {Tr("days","දින")}"),
            ReportTable(g.Plan.Name,["Date","Type","Entry","Change"],rows)),width:760);
    }

    Plan? CurrentChallenge(Account account) => Plans.All(account.ProfileId).FirstOrDefault(p=>
        p.Type==PlanType.Challenge && p.Active && p.AccountIds.Contains(account.Id));

    FrameworkElement ScheduleSummary(Account a)
    {
        var challenge = CurrentChallenge(a);
        if (challenge == null) return new Border{Visibility=Visibility.Collapsed};
        var stats = Plans.Progress(challenge,a,DateTime.Today);
        return Txt($"{FrequencyName(challenge.Schedule.Cycle)}    ·    {Tr("Expected","අපේක්ෂිත")}  {Money(stats.Expected,a.Currency)}    ·    " +
            $"{Tr("Saved","ඉතුරු කළ")}  {Money(stats.Actual,a.Currency)}    ·    {Tr("Missed","මඟ හැරුණු")}  {stats.Missed}",13,Muted);
    }

    void EditSchedule(Account a)
    {
        if (CurrentChallenge(a) is { } current) { ChallengeDetails(a,current); return; }
        var amount = Box(); var increase = Box("0"); var interval = Box("14");
        var cycle = Pick(new[] { Tr("Daily","දිනපතා"),Tr("Weekly","සතිපතා"),Tr("Monthly","මාසික"),
            Tr("52 weeks · increasing","සති 52 · වැඩිවන"),Tr("Custom interval","අභිමත කාල පරතරය") });
        Cycle[] periods = [Cycle.Daily,Cycle.Weekly,Cycle.Monthly,Cycle.Weeks52,Cycle.CustomDays];
        var extra = Field(Tr("Increase per period · 0 for fixed","වාරයකට වැඩිවීම · ස්ථාවර නම් 0"),increase);
        var every = Field(Tr("Repeat every (days)","දින ගණන"),interval);
        var rule = Txt(Tr("Week 1 uses the first amount. Each week adds that amount again for 52 weeks.",
            "පළමු සතියේ මුදල සති 52ක් සෑම සතියකටම නැවත එකතු වේ."),13,Muted);
        void Options()
        {
            every.Visibility=cycle.SelectedIndex==4 ? Visibility.Visible : Visibility.Collapsed;
            extra.Visibility=cycle.SelectedIndex==3 ? Visibility.Collapsed : Visibility.Visible;
            rule.Visibility=cycle.SelectedIndex==3 ? Visibility.Visible : Visibility.Collapsed;
        }
        Options(); cycle.SelectionChanged += (_,_)=>Options();
        var start = Day(); var end = Day(); end.SelectedDate=null;
        var remind = Check(Tr("Remind me when a deposit is due","තැන්පතු සඳහා සිහිපත් කරන්න"),true);
        if (Dialog(Tr("Savings challenge","ඉතුරුම් අභියෝගය"),Stack(Heading(a.Name),
            Pair(Field(Tr("Frequency","වාර ගණන"),cycle),Field(Tr("First amount","පළමු මුදල")+$" · {a.Currency}",amount)),
            every,extra,rule,Pair(Field(Tr("Start","ආරම්භය"),start),Field(Tr("End date, optional","අවසන් දිනය (විකල්ප)"),end)),
            remind,Txt(Tr("Only recorded deposits count toward the challenge.","අභියෝගයට ගණනය කරනුයේ වාර්තාගත තැන්පතු පමණි."),13,Muted)),()=>
            {
                int days=1;
                if (cycle.SelectedIndex==4 && !int.TryParse(interval.Text,out days))
                    throw new ArgumentException("Enter a whole number of days.");
                if (PlanDate(start)<a.Created.Date) throw new ArgumentException("Choose a start date on or after account opening.");
                Plans.Add(new(PlanType.Challenge,a.Name,a.ProfileId,a.Currency,
                    new(PlanDate(start),Amount(amount),periods[cycle.SelectedIndex],end.SelectedDate,days,
                        cycle.SelectedIndex==3 ? 0 : Amount(increase,true)),[a.Id],Reminder:remind.IsChecked==true));
            },Tr("Start challenge","අරඹන්න"))) Refresh();
    }

    void ChallengeDetails(Account a,Plan p)
    {
        var stats = Plans.Progress(p,a,DateTime.Today);
        var forecast = stats.Forecast is DateTime d ? DateLabel(d) : "—";
        var rows = stats.Periods.Reverse().Select(c=>new[] {DateLabel(c.Start),Money(c.Expected,a.Currency),
            Money(c.Actual,a.Currency),PlanState(c.Status)}).ToList();
        var amountLeft = a.Target>0 ? Money(Math.Max(0,a.Target-a.Balance),a.Currency) : "—";
        var info = Stack(Txt($"{FrequencyName(p.Schedule.Cycle)}    ·    {DateLabel(p.Schedule.Start)} — {PlanEnd(p)}",14,Muted),
            Txt($"{Tr("Expected","අපේක්ෂිත")}  {Money(stats.Expected,a.Currency)}     ·     {Tr("Actual","සැබෑ")}  {Money(stats.Actual,a.Currency)}",17),
            Txt($"{Tr("Streak","අඛණ්ඩව")}  {stats.Streak}     ·     {Tr("Missed","මඟ හැරුණු")}  {stats.Missed}     ·     " +
                $"{Tr("Daily average","දෛනික සාමාන්‍යය")}  {Money((long)decimal.Round(stats.DailyAverage),a.Currency)}"),
            Txt($"{Tr("Remaining","ඉතිරිය")}  {amountLeft}     ·     {Tr("Forecast","ඇස්තමේන්තුව")}  {forecast}"),
            ReportTable(p.Name,["Period from","Expected","Actual","Status"],rows));
        if (Dialog(a.Name,info,()=>RequireConsent(Tr("Stop this schedule? Your savings history will stay intact.",
            "සැලසුම නවත්වන්නද? ඉතිහාසය සුරැකේ.")),Tr("Stop challenge","අභියෝගය නවත්වන්න"),800))
        {
            Plans.Cancel(p.Id); Refresh();
        }
    }
}
