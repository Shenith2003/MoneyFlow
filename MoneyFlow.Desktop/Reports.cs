using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoneyFlow.Domain;
using MoneyFlow.Application;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    string report="Income & expenses";
    string? categoryFilter;
    static readonly string[] ReportNames=["Income & expenses","Profit & loss","Daily","Weekly","Monthly","Annual","Expense categories",
        "Cash flow","Account statement","Internal transfers","Balance sheet","Net worth history","Savings growth","Piggy banks",
        "Reconciliation","Bills","Budgets","Loans","Goals","Receivables & payables","Profile comparison","Audit history"];
    FrameworkElement ReportTable(string title,string[] headers,IEnumerable<string[]> values)
    {
        headers=headers.Select(Local).ToArray();
        var rows=values.ToArray();
        var content=Stack();
        int page=0;
        var info=Txt("",13,Muted);
        var nav=Row();
        void Show()
        {
            content.Children.Clear();nav.Children.Clear();
            int pages=Math.Max(1,(rows.Length+39)/40);
            page=Math.Clamp(page,0,pages-1);
            info.Text=Tr($"{rows.Length:N0} rows",$"පේළි {rows.Length:N0}")+(pages>1?$"   ·   {page+1} / {pages}":"");
            if(page>0)Append(nav,[Btn("‹",()=>{page--;Show();})],0,5);
            if(page<pages-1)Append(nav,[Btn("›",()=>{page++;Show();})],0,5);
            void LineOf(string[] cells,bool head)
            {
                var grid=Columns(headers.Select(_=>1d).ToArray(),cells.Select(c=>(UIElement)Txt(c,head?12:13,head?Muted:Ink,head?FontWeights.SemiBold:FontWeights.Normal)).ToArray());
                Append(content,[grid,RuleLine()],9,0);
            }
            LineOf(headers,true);
            foreach(var row in rows.Skip(40*page).Take(40)) LineOf(row,false);
            if(rows.Length==0)Append(content,[Txt(Tr("No records in this view.","සටහන් නොමැත."),14,Muted)],10,0);
        }
        Show();
        var output=Btn(Tr("Export / print","අපනයනය"),()=>ExportReport(title,headers,rows));
        output.IsEnabled=rows.Length>0&&!Private;
        return Stack(Apart(Row(info,nav),output),content);
    }
    void Reports()
    {
        var picker=SizeTo(LocalPick(ReportNames,report),Sinhala?245:214);
        picker.SelectionChanged+=(_,_)=>{report=Selected<string>(picker);categoryFilter=null;Safe(Refresh);};
        Add(Filters(picker));
        var s=vm.Summary();
        var accounts=Db.Accounts(To);
        var all=accounts.ToDictionary(a=>a.Id);
        var entries=s.Journals.SelectMany(j=>j.Entries.Where(e=>e.AccountId is long id&&vm.Scope.Contains(all[id])).Select(e=>(j,e))).ToList();
        var rows=new List<string[]>();
        string[] columns;
        var heading=Local(report);
        Add(Apart(Heading(heading),Txt(DateLabel(From)+" – "+DateLabel(To)+"   ·   "+Currency,13,Muted)));
        if(report is "Net worth history" or "Savings growth" or "Cash flow" or "Monthly")PeriodBars(s,report);
        switch(report)
        {
            case "Bills" or "Budgets" or "Loans" or "Goals":
                var result=PlanReport(report); columns=result.First();rows.AddRange(result.Skip(1));break;
            case "Income & expenses" or "Profit & loss" or "Expense categories":
                var costs=s.Flows.Where(e=>report!="Expense categories"||e.Bucket=="Expense").ToArray();
                var labels=CategoryFilter.Labels(costs.Select(f=>f.Category)).ToList();
                var category=Pick(labels.Prepend(Local("All categories")));
                category.SelectedIndex=categoryFilter==null?0:1+labels.FindIndex(label=>label.Equals(categoryFilter,StringComparison.OrdinalIgnoreCase));
                category.SelectionChanged+=(_,_)=>{categoryFilter=category.SelectedIndex<=0?null:Selected<string>(category);Safe(Refresh);};
                Add(Row(Txt(Local("Category"),13,Muted),category));
                columns=["Type","Category","Net amount"];
                var selected=costs.Where(f=>category.SelectedIndex==0||categoryFilter==null||CategoryFilter.Matches(f.Category,categoryFilter)).ToArray();
                var income=-selected.Where(e=>e.Bucket=="Income").Sum(x=>x.Amount);var expense=selected.Where(e=>e.Bucket=="Expense").Sum(x=>x.Amount);
                foreach(var g in selected.GroupBy(x=>(x.Bucket,x.Category)).OrderBy(x=>x.Key.Bucket))
                    rows.Add([Local(g.Key.Bucket),g.Key.Category,Money(g.Sum(e=>e.Bucket=="Income"?-e.Amount:e.Amount))]);
                if(report=="Expense categories")
                {
                    Add(Metric("Total expenses",expense));
                    Add(CompareBars("Largest categories",selected.GroupBy(x=>x.Category)
                        .Select(g=>(g.Key,Sum:g.Sum(x=>x.Amount))).OrderByDescending(g=>g.Sum).Take(10)
                        .Select(item=>(item.Key,item.Sum,(Action)(()=>{categoryFilter=item.Key;Refresh();}))).ToList()));
                }
                else Add(Card(Columns([1,1,1],Metric("Income",income),Metric("Expenses",expense),Metric("Profit / loss",income-expense))));
                break;
            case "Daily" or "Weekly" or "Monthly" or "Annual":
                columns=["Period from","Income","Expenses","Net"];
                var week=Db.Get("week","Monday")=="Monday"?DayOfWeek.Monday:DayOfWeek.Sunday;
                int start=int.Parse(Db.Get("year","1"));
                var period=report switch{"Daily"=>"Today","Weekly"=>"This week","Annual"=>"This year",_=>"This month"};
                foreach(var group in s.Journals.GroupBy(j=>Finance.Period(period,j.Data.Date,week,start).From).OrderByDescending(g=>g.Key))
                {
                    var part=Summary.Calculate(vm.Scope,[],group);
                    rows.Add([DateLabel(group.Key),Money(part.Income),Money(part.Expenses),Money(part.Income-part.Expenses)]);
                }
                Add(FlowChart(s));break;
            case "Balance sheet":
                columns=["Position","Balance"];
                rows.AddRange(Position(s).Select(x=>new[]{Local(x.Item1),Money(x.Item2)}));Add(Distribution(s));break;
            case "Profile comparison":
                columns=["Profile","Income","Expenses","Net","Net worth"];
                var h=Db.History(From,To);
                foreach(var p in Db.Profiles().Where(x=>ProfileId==null||x.Id==ProfileId))
                {
                    var summary=Summary.Calculate(vm.Scope with{ProfileId=p.Id},accounts,h);
                    rows.Add([p.Name,Money(summary.Income),Money(summary.Expenses),Money(summary.Income-summary.Expenses),Money(summary.Net)]);
                }
                break;
            case "Account statement" or "Internal transfers" or "Cash flow":
                columns=["When","Account","Journal","Change","Balance"];
                var balances=s.Accounts.ToDictionary(a=>a.Id,a=>a.Balance);
                var liquid=s.Accounts.Where(x=>x.Liquid).Select(x=>x.Id).ToHashSet();
                var original=report=="Internal transfers"?Db.History(to:To).Where(j=>j.Data.Kind.IsTransfer()).Select(j=>j.Id).ToHashSet():[];
                foreach(var (j,e) in entries.GroupBy(x=>(x.j.Id,x.e.AccountId)).Select(g=>(g.First().j,g.First().e with{Amount=g.Sum(x=>x.e.Amount)})))
                {
                    var id=e.AccountId!.Value;var balance=balances[id]; balances[id]-=e.Amount;
                    if(report=="Internal transfers"&&!j.Data.Kind.IsTransfer()&&!(j.Data.Kind==Kind.Reversal&&original.Contains(j.Data.OriginalId??0)))continue;
                    if(report=="Cash flow"&&!liquid.Contains(id))continue;
                    rows.Add([Stamp(j.Data.Date),all[id].Name,$"#{j.Id} {PlanActivity(j.Data.Kind)}",Money(e.Amount),Money(balance)]);
                }
                if(report=="Cash flow") Add(Metric("Change in liquid accounts including opening balances",entries.Where(x=>liquid.Contains(x.e.AccountId!.Value)).Sum(x=>x.e.Amount)));
                break;
            case "Net worth history" or "Savings growth":
                bool savings=report=="Savings growth";
                bool Include(Account a)=>!savings||a.Physical||a.Kind is AccountKind.Savings or AccountKind.FixedDeposit;
                columns=["Date","Change","Closing balance"];
                var total=s.Accounts.Where(Include).Sum(a=>a.Balance);
                foreach(var g in entries.Where(x=>Include(all[x.e.AccountId!.Value])).GroupBy(x=>x.j.Data.Date.Date).OrderByDescending(g=>g.Key))
                {
                    var delta=g.Sum(x=>x.e.Amount);
                    rows.Add([DateLabel(g.Key),Money(delta),Money(total)]);total-=delta;
                }
                rows.Add([Local("Brought forward"),"—",Money(total)]);
                break;
            case "Piggy banks":
                columns=["Container","Status","Recorded","Target","Last count"];
                foreach(var a in s.Accounts.Where(a=>a.Physical))
                    rows.Add([a.Name,Local(a.Closed?"Closed":a.Archived?"Archived":a.Sealed?"Sealed":"Open"),Money(a.Balance),Money(a.Target),a.Verified==null?"—":Money(a.Verified.Value)]);
                break;
            case "Reconciliation":
                columns=["Account","Date","Expected","Actual","Difference","Adjustment"];
                foreach(var a in s.Accounts)
                foreach(var c in Db.Counts(a.Id).Where(c=>c.Date>=From&&c.Date<=To))
                    rows.Add([a.Name,Stamp(c.Date),Money(c.Expected),Money(c.Actual),Money(c.Actual-c.Expected),c.AdjustmentId?.ToString()??"—"]);
                break;
            case "Receivables & payables":
                columns=["Account","Type","Signed balance"];
                foreach(var a in s.Accounts.Where(a=>a.Liability||a.Kind==AccountKind.Receivable))
                    rows.Add([a.Name,PlanAccountKind(a.Kind),Money(a.Balance)]);
                break;
            case "Audit history":
                columns=["Local time","Action","Entity","ID"];
                Add(Txt(Local("Database-wide activity log for the selected period. All profiles and currencies are included."),13,Muted));
                using(var conn=Db.Open())
                using(var cmd=conn.CreateCommand())
                {
                    cmd.CommandText="SELECT CreatedUtc,Action,Entity,EntityId FROM AuditLogs WHERE CreatedUtc BETWEEN $from AND $to ORDER BY CreatedUtc DESC";
                    cmd.Parameters.AddWithValue("$from",From.ToUniversalTime().Ticks);cmd.Parameters.AddWithValue("$to",To.ToUniversalTime().Ticks);
                    using var reader=cmd.ExecuteReader();
                    while(reader.Read())rows.Add([Stamp(new DateTime(reader.GetInt64(0),DateTimeKind.Utc).ToLocalTime()),Enum.TryParse<Kind>(reader.GetString(1),out var k)?PlanActivity(k):Local(reader.GetString(1)),Local(reader.GetString(2)),reader.GetInt64(3).ToString()]);
                }
                break;
            default: throw new InvalidOperationException("Choose a report.");
        }
        Add(Card(ReportTable(heading,columns,rows)));
    }
}
