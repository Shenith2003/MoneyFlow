using System.Globalization;
using System.Windows.Threading;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    // Only a generic category summary leaves the app window. No personal
    // names, balances or descriptions are written to Windows notifications.
    void StartReminders()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromSeconds(20) };
        var clear = new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromSeconds(30) };
        System.Windows.Forms.NotifyIcon? icon = null;
        bool running = false;
        string lastDay = "";
        void Release()
        {
            clear.Stop();
            icon?.Dispose();
            icon=null;
        }
        clear.Tick += (_,_)=>Release();
        Closed += (_,_)=>{ timer.Stop();Release(); };
        timer.Tick += async (_,_) =>
        {
            if (running || locked || busy || !IsVisible) return;
            timer.Interval=TimeSpan.FromMinutes(30);
            var today=DateTime.Today;
            var key=today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            if (lastDay==key) return;
            running=true;
            try
            {
                if (Db.Get("notify","1")!="1" || (cloud==null && Db.Get("lastReminder")==key) || Db.Profiles().Count==0) return;
                var backup=LastBackup;
                var kinds=await Task.Run(()=>ReminderTypes(today,backup));
                if (kinds.Count==0 || !IsVisible || locked || busy || Db.Get("notify","1")!="1") return;
                var summary=Private ? Tr("Open MoneyFlow to review your reminders.","සිහිපත් කිරීම් සඳහා MoneyFlow විවෘත කරන්න.")
                    : string.Join("  ·  ",kinds.Select(x=>Tr(x.English,x.Sinhala)));
                Release();
                icon=new System.Windows.Forms.NotifyIcon
                {
                    Icon=System.Drawing.SystemIcons.Information,Text="MoneyFlow",Visible=true
                };
                icon.ShowBalloonTip(10000,Tr("MoneyFlow reminders","MoneyFlow සිහිපත් කිරීම්"),
                    summary,System.Windows.Forms.ToolTipIcon.Info);
                clear.Start();
                lastDay=key;
                if(cloud==null) Db.Set("lastReminder",key);
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or System.ComponentModel.Win32Exception
                or System.IO.IOException or InvalidOperationException or ArgumentException or OverflowException)
            {
                // Notifications are best effort. Never interrupt posting or
                // disclose a background exception via the notification area.
                Release();
            }
            finally { running=false; }
        };
        timer.Start();
    }

    List<(string English,string Sinhala)> ReminderTypes(DateTime today,DateTime? backup)
    {
        var items=new List<(string,string)>();
        var plans=Plans.All().Where(p=>p.Active && p.Reminder).ToList();
        var next=Plans.Due(null,today).Where(d=>d.Plan.Reminder && d.Date<=today.AddDays(3)).ToList();
        if (next.Any(d=>d.Date<today)) items.Add(("Overdue payments","ප්‍රමාද ගෙවීම්"));
        if (next.Any(d=>d.Plan.Type==PlanType.Bill)) items.Add(("Bills","බිල්පත්"));
        if (next.Any(d=>d.Plan.Type==PlanType.Subscription)) items.Add(("Renewals","අලුත් කිරීම්"));
        if (next.Any(d=>d.Plan.Type==PlanType.Loan)) items.Add(("Loan installments","ණය වාරික"));
        var accounts=Db.Accounts().Where(a=>!a.Archived && !a.Closed).ToList();
        var budgets=plans.Where(p=>p.Type==PlanType.Budget && p.Schedule.Start<=today).ToList();
        if (budgets.Count>0)
        {
            var history=Db.History(budgets.Min(p=>p.Schedule.Start),DateTime.Now);
            if (budgets.Any(p=>Planner.Budget(p,today,history).Remaining<=0))
                items.Add(("Budget limit","අයවැය සීමාව"));
        }
        foreach (var p in plans.Where(p=>p.Type==PlanType.Challenge))
        {
            var account=accounts.FirstOrDefault(a=>a.Id==p.AccountIds[0]);
            if (account==null || (account.Target>0 && account.Balance>=account.Target)) continue;
            var period=Plans.Progress(p,account,today).Periods.LastOrDefault();
            if (period?.Start==today && period.Actual<period.Expected)
            {
                items.Add(("Savings plan","ඉතුරුම් සැලැස්ම"));break;
            }
        }
        if (int.TryParse(Db.Get("reviewDays","30"),out int days) && days>0 &&
            accounts.Any(a=>a.Liquid && !a.Sealed && (today-(a.VerifiedAt??a.Created).Date).Days>=days))
            items.Add(("Account review","ගිණුම් සැසඳීම"));
        if (int.TryParse(Db.Get("backupDays","7"),out int periodDays) && periodDays>0 && accounts.Count>0
            && (today-(backup??accounts.Min(a=>a.Created)).Date).Days>=periodDays)
            items.Add(("Backup","උපස්ථය"));
        return items;
    }
}
