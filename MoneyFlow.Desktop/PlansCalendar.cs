using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    DateTime calendarDate = DateTime.Today;
    DateTime? chosenDay;
    private sealed record CalendarLine(DateTime Date, string Label, string Amount, bool Scheduled, bool Overdue = false);

    List<CalendarLine> CalendarLines(DateTime first, DateTime last)
    {
        var lines = new List<CalendarLine>();
        var accounts = BalanceAccounts();
        var history = Db.History(first,last);
        var payments = Plans.Payments();
        var discounts = payments.Where(x=>x.JournalId>0 && !x.Reversed && x.Discount>0 && x.Date>=first && x.Date<=last)
            .ToDictionary(x=>x.JournalId,x=>x.Discount);
        foreach (var j in history)
        {
            var affected = j.Entries.Where(e=>e.AccountId != null && e.Currency == Currency &&
                (ProfileId == null || e.ProfileId == ProfileId)).ToArray();
            if (affected.Length == 0) continue;
            var amount = affected.Sum(e=>e.Amount);
            if (amount == 0) amount = affected.Where(e=>e.Amount>0).Sum(e=>e.Amount);
            string label = $"{PlanActivity(j.Data.Kind)}   ·   #{j.Id}";
            if (j.Data.Description.Length > 0 && !Private) label += $"   ·   {j.Data.Description}";
            if (!Private && discounts.TryGetValue(j.Id,out var discount))
                label += $"   ·   {Local("Discount")} {Money(discount)}";
            lines.Add(new(j.Data.Date,label,Money(amount),false));
        }
        foreach (var a in accounts)
            foreach (var count in Db.Counts(a.Id).Where(c=>c.Date>=first && c.Date<=last))
                lines.Add(new(count.Date,Local("Reconciled") + (Private ? "" : $"   ·   {a.Name}"),Money(count.Actual),false));
        foreach(var saved in Db.Library().Where(x=>x.Frequency is "Daily" or "Weekly" or "Monthly" or "Yearly"))
        {
            var account=accounts.FirstOrDefault(a=>a.Id==saved.Data.AccountId);
            if(account==null)continue;
            foreach(var date in saved.Between(first,last))
                lines.Add(new(date,PlanActivity(saved.Data.Kind)+(Private ? "" : "   ·   "+account.Name),
                    Money(saved.Data.Amount),true,date.Date<DateTime.Today));
        }
        foreach (var p in CurrentPlans())
        {
            string name = PlanTypeName(p.Type) + (Private ? "" : $"   ·   {p.Name}");
            if (p.Bill)
            {
                foreach (var bill in Plans.Cycles(p,last,payments).Where(b=>b.Date>=first))
                {
                    if (bill.Remaining <= 0 || !p.Active) continue;
                    var label = name;
                    if (!Private && bill.CreditIn > 0) label += $"   ·   {Local("Credit in")} {Money(bill.CreditIn)}";
                    if (!Private && bill.Discount > 0) label += $"   ·   {Local("Discount")} {Money(bill.Discount)}";
                    lines.Add(new(bill.Date,label,Money(bill.Remaining),true,bill.Date<DateTime.Today));
                }
            }
            else if (p.Type == PlanType.Loan && accounts.FirstOrDefault(a=>a.Id==p.AccountIds[0]) is { } loan)
            {
                foreach (var item in Planner.Installments(p,loan,last).Where(i=>i.Date>=first))
                    lines.Add(new(item.Date,name,Money(item.Remaining),true,item.Date<DateTime.Today));
            }
            else if (p.Active && p.Type==PlanType.Goal && p.Schedule.End is DateTime date && date>=first && date<=last)
                lines.Add(new(date,name,Money(p.Schedule.Amount),true));
            else if (p.Active && p.Type==PlanType.Challenge && accounts.Any(a=>a.Id==p.AccountIds[0] && !a.Closed && !a.Archived))
                foreach (var item in p.Schedule.Until(last).Where(o=>o.Due>=first))
                    lines.Add(new(item.Due,name,Money(item.Amount),true));
        }
        return lines.OrderBy(x=>x.Date).ToList();
    }

    void ShowCalendar()
    {
        var month = new DateTime(calendarDate.Year,calendarDate.Month,1);
        var last = month.AddMonths(1).AddTicks(-1);
        var lines = CalendarLines(month,last);
        var days = lines.ToLookup(x=>x.Date.Date);
        void MoveTo(DateTime date) { calendarDate=date;chosenDay=null;Refresh(); }
        var language = CultureInfo.GetCultureInfo(Sinhala ? "si-LK" : "en-GB");
        var buttons = Row(Btn("‹",()=>MoveTo(month.AddMonths(-1))),Btn(Tr("Today","අද"),()=>MoveTo(DateTime.Today)),
            Btn("›",()=>MoveTo(month.AddMonths(1))));
        Add(Apart(Heading(month.ToString("MMMM yyyy",language)),buttons));
        var grid = new UniformGrid{Columns=7};
        int start = Db.Get("week","Monday")=="Monday" ? 1 : 0;
        for (int i=0;i<7;i++)
        {
            var dayName = Txt(language.DateTimeFormat.AbbreviatedDayNames[(start+i)%7],13,Muted,FontWeights.SemiBold);
            dayName.HorizontalAlignment=HorizontalAlignment.Center;
            grid.Children.Add(dayName);
        }
        for(int blank=0;blank<((int)month.DayOfWeek-start+7)%7;blank++) grid.Children.Add(new Border());
        for(int day=1;day<=last.Day;day++)
        {
            var date = month.AddDays(day-1);
            var events = days[date].ToList();
            var b = Btn("",()=>{ chosenDay=chosenDay==date ? null : date;Refresh(); });
            b.Margin=new Thickness(2); b.Padding=new Thickness(3); b.MinHeight=49;
            bool selected=chosenDay==date;
            b.Background = selected ? Accent : date==DateTime.Today ? Tint : Surface;
            b.BorderBrush = date==DateTime.Today ? Accent : Line;
            var label = Txt(date.Day.ToString(),14,selected ? OnAccent : Ink,FontWeights.SemiBold);
            label.HorizontalAlignment=HorizontalAlignment.Center;
            var marks = new StackPanel();
            marks.Children.Add(label);
            if (events.Count!=0)
            {
                var posted = events.Count(x=>!x.Scheduled);
                var expected = events.Count-posted;
                var marker = Txt((posted>0 ? $"● {posted}  " : "")+(expected>0 ? $"○ {expected}" : ""),
                    11,selected ? OnAccent : events.Any(x=>x.Overdue) ? Bad : Good,FontWeights.SemiBold);
                marker.HorizontalAlignment=HorizontalAlignment.Center;
                marks.Children.Add(marker);
            }
            b.Content=marks;
            b.ToolTip=DateLabel(date);
            System.Windows.Automation.AutomationProperties.SetName(b,DateLabel(date));
            grid.Children.Add(b);
        }
        Add(Card(Stack(grid,Txt(Tr("●  Recorded     ○  Scheduled      Select a day to filter the agenda.",
            "●  වාර්තාගත     ○  සැලසුම් කළ      දිනයක් තෝරන්න."),13,Muted))));
        var title=Heading(chosenDay is DateTime chosen ? DateLabel(chosen) : Tr("Month agenda","මාසික කාලසටහන"));
        Add(chosenDay==null ? title : Apart(title,Btn(Tr("All days","සියලු දින"),()=>MoveTo(month))));
        var items = lines.Where(x=>chosenDay==null || x.Date.Date==chosenDay).ToList();
        if (items.Count==0)
            Add(Txt(Tr("No plans or recorded activity in this period.","මෙම කාලයට සැලසුම් හෝ ගනුදෙනු නැත."),14,Muted));
        foreach (var group in items.GroupBy(x=>x.Date.Date))
        {
            var list = Stack(Heading(DateLabel(group.Key)));
            foreach (var line in group.Take(30))
            {
                var type = line.Overdue ? Tr("Overdue","කල් ඉකුත්") : line.Scheduled
                    ? Tr("Scheduled","සැලසුම් කළ") : Tr("Recorded","වාර්තාගත");
                Append(list,[Columns([0,1,0],Pill(type,line.Overdue ? Bad : line.Scheduled ? Muted : Good),
                    Txt(line.Label),Txt(line.Amount))],10,0);
            }
            if (group.Count() > 30)
                Append(list,[Btn(Tr("Full day","සම්පූර්ණ දිනය"),()=>Dialog(DateLabel(group.Key),
                    ReportTable(Local("Day"),["Status","Event","Amount"],group.Select(x=>new[]
                        {Local(x.Scheduled ? "Scheduled" : "Recorded"),x.Label,x.Amount}).ToList()),width:780))],10,0);
            Add(Card(list));
        }
    }

    string[][] PlanReport(string type)
    {
        var result = new List<string[]>();
        var plans = CurrentPlans().Select(p=>p.CancelledAt > To ? p with { CancelledAt=null } : p).ToList();
        var accounts = BalanceAccounts(To);
        var names = Db.Profiles().ToDictionary(p=>p.Id,p=>p.Name);
        var filter = vm.AccountId;
        switch(type)
        {
            case "Bills":
                result.Add(["Bill","Profile","Due","Bill total","Credit in","Discount","Paid","Balance","Status"]);
                var links = Plans.Payments(To);
                foreach (var p in plans.Where(p=>p.Bill))
                {
                    var payments = links.Where(x=>x.PlanId==p.Id).ToList();
                    // Compute from the start of the schedule so earlier credits reach
                    // this period. Only the final display is filtered by date or account.
                    foreach (var item in Plans.Cycles(p,To,payments).Where(x=>x.Date>=From.Date))
                    {
                        if (filter!=null && !payments.Any(x=>x.Due==item.Date && x.AccountId==filter && !x.Reversed)) continue;
                        result.Add([p.InstallmentPlan ? $"{p.Provider} · {p.Name}" : p.Name,names[p.ProfileId],DateLabel(item.Date),Money(item.Amount),
                            Money(item.CreditIn),Money(item.Discount),Money(item.Paid),
                            p.Active || item.Remaining <= 0 ? Money(item.Remaining) : "—",PlanState(item.Status(DateTime.Today, To))]);
                    }
                }
                break;
            case "Loans":
                result.Add(["Account","Profile","Type","Original","Outstanding","Next due"]);
                foreach (var account in accounts.Where(a=>DebtAccount(a)&&(filter==null||filter==a.Id)))
                {
                    var plan = plans.SingleOrDefault(p=>p.Type==PlanType.Loan && p.AccountIds.Contains(account.Id));
                    var due = plan==null ? null : Planner.Installments(plan,account,DateTime.MaxValue).FirstOrDefault();
                    result.Add([account.Name,names[account.ProfileId],PlanAccountKind(account.Kind),plan==null ? "—" : Money(plan.Principal),
                        Money(Math.Abs(account.Balance)),due==null ? "—" : DateLabel(due.Date)]);
                }
                break;
            case "Budgets":
                result.Add(["Budget","Profile","Period from","Carry","Limit","Spent","Remaining"]);
                var entries = Db.History(to:To);
                foreach (var p in plans.Where(p=>p.Type==PlanType.Budget && p.Active && p.Schedule.Start<=To))
                {
                    var b=Planner.Budget(p,To,entries);
                    result.Add([p.Name,names[p.ProfileId],DateLabel(b.Start),Money(b.BroughtForward),Money(b.Limit),Money(b.Spent),Money(b.Remaining)]);
                }
                break;
            case "Goals":
                result.Add(["Goal","Profile","Target date","Target","Saved","Remaining","Forecast"]);
                var journals = Db.History(to:To);
                foreach (var p in plans.Where(p=>p.Type==PlanType.Goal && p.Active && p.Schedule.Start<=To &&
                    (filter==null || p.AccountIds.Contains(filter.Value))))
                {
                    var g = Planner.Goal(p,accounts,journals,To);
                    result.Add([p.Name,names[p.ProfileId],PlanEnd(p),Money(p.Schedule.Amount),Money(g.Balance),
                        Money(g.Remaining),g.Forecast.HasValue ? DateLabel(g.Forecast.Value) : "—"]);
                }
                break;
            default: throw new ArgumentException("Unknown planning report.");
        }
        return result.ToArray();
    }
}
