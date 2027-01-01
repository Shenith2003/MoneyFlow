using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using static MoneyFlow.Domain.AccountKind;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    Border Hero(UIElement content)
    {
        var grid=new Grid{ClipToBounds=true};
        var strokes=new Canvas{IsHitTestVisible=false,ClipToBounds=true};
        for(int i=0;i<32;i++)
        {
            var path=new Path{Data=Geometry.Parse($"M 0,{230+i*4} C 178,{225-i*4} 130,{80+i*6} 270,{116-i*3} S 365,{12+i*2} 480,{45-i*4}"),
                Stroke=Paint("#64DEAF"),Opacity=.28,StrokeThickness=1.3};
            strokes.Children.Add(path);
        }
        strokes.Width=480;strokes.Height=370;strokes.ClipToBounds=false;
        var decoration=new Canvas{IsHitTestVisible=false}; decoration.Children.Add(strokes);
        Canvas.SetRight(strokes,-45); Canvas.SetBottom(strokes,-190);
        grid.Children.Add(decoration);grid.Children.Add(content);
        var frame=new Border{CornerRadius=new CornerRadius(14),Background=new LinearGradientBrush(Color.FromRgb(12,58,59),Color.FromRgb(12,111,88),25),Child=grid};
        grid.SizeChanged+=(_,_)=>grid.Clip=new RectangleGeometry(new Rect(grid.RenderSize),frame.CornerRadius.TopLeft,frame.CornerRadius.TopLeft);
        return frame;
    }
    FrameworkElement Metric(string name,long amount,string? code=null) => Stack(Txt(Local(name),13,Muted),Txt(Money(amount,code),18,Ink,FontWeights.SemiBold));
    FrameworkElement Figure(string label,long value,string glyph,Brush color)
    {
        var number=Txt(Money(value),23,Ink,FontWeights.SemiBold);number.TextWrapping=TextWrapping.NoWrap;
        var fit=new Viewbox{Child=number,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left,MaxHeight=33};
        var tile=new Border{Child=Icon(glyph,16,color),Height=32,Width=32,Background=Ground,CornerRadius=new CornerRadius(10)};
        return Card(Stack(Apart(Txt(label,14,Muted,FontWeights.SemiBold),tile),fit));
    }
    static readonly string[] DashboardCards=["Overview","Income & expenses","Account distribution","Recent transactions","Commitments","Financial position","Savings progress"];
    void PickCards()
    {
        var visible=Db.Get("cards",string.Join('|',DashboardCards)).Split('|');
        var toggles=DashboardCards.Select(x=>Check(x,visible.Contains(x))).ToList();
        if(Dialog(Local("Customize dashboard"),Stack([..toggles]),()=>{
            var chosen=toggles.Where(x=>x.IsChecked==true).Select(x=>(string)x.Tag).ToArray();
            if(chosen.Length==0)throw new ArgumentException("Select at least one card.");
            Db.Set("cards",string.Join('|',chosen));
        }))Refresh();
    }
    void Dashboard(Summary summary,IReadOnlyList<Account> accounts)
    {
        var cards=Db.Get("cards",string.Join('|',DashboardCards)).Split('|');
        bool See(int i)=>cards.Contains(DashboardCards[i]);
        Add(Filters(GlyphButton("\uE713","Customize dashboard",PickCards)));
        if(accounts.Count==0 && !Db.Accounts().Any())
        {
            Add(Empty(Tr("Start with your wallet","ඔබේ පසුම්බියෙන් ආරම්භ කරන්න"),Tr("Enter the cash you already hold as an opening balance. It will stay out of this month’s income.","ඔබ සතු මුදල් ආරම්භක ශේෂය ලෙස ඇතුළත් කරන්න."),Tr("Add account","ගිණුමක් එක් කරන්න"),()=>EditAccount()));
            return;
        }
        var s=summary;
        if(See(0))
        {
            var title=Row(Icon("\uE8C7",16,Brushes.White),Txt(Tr("Available money","ලබාගත හැකි මුදල"),14,Brushes.White,FontWeights.SemiBold));
            var value=Txt(Money(s.Available),29,Brushes.White,FontWeights.SemiBold);value.TextWrapping=TextWrapping.NoWrap;
            var contents=Stack(title,new Viewbox{Child=value,HorizontalAlignment=HorizontalAlignment.Left,StretchDirection=StretchDirection.DownOnly,MaxHeight=39},
                Txt(Tr("Net worth   ","ශුද්ධ වත්කම   ")+Money(s.Net),13,Paint("#DAF0E7")));
            contents.Margin=new Thickness(20,18,20,18);
            var hero=Hero(contents);
            hero.MinHeight=132;
            Add(Columns([1.4,1,1,1],hero,
                Figure(Tr("Income","ආදායම"),s.Income,"\uE74B",Good),
                Figure(Tr("Expenses","වියදම්"),s.Expenses,"\uE74A",Bad),
                Figure(Tr("Net flow","ශුද්ධ ප්‍රවාහය"),s.Income-s.Expenses,"\uE8AB",Paint("#6188D6"))));
        }
        void Section(int left,int right,Func<UIElement> a,Func<UIElement> b)
        {
            if(See(left)&&See(right))Add(Columns([1.58,1],a(),b()));
            else if(See(left))Add(a());else if(See(right))Add(b());
        }
        Section(1,2,()=>FlowChart(summary),()=>Distribution(s));
        Section(3,4,()=>{
            var all=accounts.ToDictionary(x=>x.Id);
            var list=Stack(Apart(Heading(Tr("Recent transactions","මෑත ගනුදෙනු")),Btn(Tr("View all","සියල්ල"),()=>Go("Transactions"))));
            var deleted=Db.DeletedEntryIds();
            var recent=s.Journals.Where(j=>!deleted.Contains(j.Id)).Take(5).ToList();
            foreach(var j in recent)Append(list,[JournalRow(j,all)],6,0);
            if(recent.Count==0)Append(list,[Txt(Tr("No entries in this period.","මෙම කාලයේ ගනුදෙනු නොමැත."),14,Muted)],14,0);
            return Card(list);
        },()=>{
            var due=Plans.Due(ProfileId,DateTime.Today).Where(d=>d.Plan.Bill&&d.Currency==Currency).OrderBy(d=>d.Date).ToList();
            var list=Stack(Apart(Heading(Tr("Upcoming bills","ඉදිරි බිල්පත්")),GlyphButton("\uE787","Calendar",()=>Go("Calendar"))));
            foreach(var d in due.Take(5))
                Append(list,[Apart(Stack(Txt(Private?PlanTypeName(d.Plan.Type):d.Name),Txt((d.Date<DateTime.Today?Local("Overdue")+"   ":"")+DateLabel(d.Date),12,d.Date<DateTime.Today?Bad:Muted)),Txt(Money(d.Remaining),13,Ink,FontWeights.SemiBold))],12,0);
            if(due.Count==0)Append(list,[Txt(Tr("No outstanding bills or loan payments.","ගෙවීමට බිල්පත් නොමැත."),14,Muted),Row(Btn("Manage bills",()=>Go("Bills")))],10,0);
            return Card(list);
        });
        if(See(5))
        {
            var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=3};
            foreach(var (name,n) in Position(s))
            {
                var cell=Metric(name,n);cell.Margin=new Thickness(0,8,0,10);grid.Children.Add(cell);
            }
            Add(Card(Stack(Heading(Tr("Financial position","මූල්‍ය තත්ත්වය")),grid)));
        }
        if(See(6))
        {
            var goals=Stack(Apart(Heading(Tr("Savings progress","ඉතුරුම් ප්‍රගතිය")),Btn("Goals",()=>Go("Goals"))));
            foreach(var a in s.Accounts.Where(a=>a.Physical&&a.Target>0))
                Append(goals,[Apart(Txt(a.Name),Txt(Money(a.Balance)+" / "+Money(a.Target))),PlanBar(a.Balance,a.Target)],9,0);
            foreach(var plan in Plans.All(ProfileId).Where(p=>p.Active&&p.Currency==Currency&&p.Type==PlanType.Goal&&(vm.AccountId==null||p.AccountIds.Contains(vm.AccountId.Value))))
            {
                long value=s.Accounts.Where(a=>plan.AccountIds.Contains(a.Id)).Sum(a=>a.Balance);
                Append(goals,[Apart(Txt(plan.Name),Txt(Money(value)+" / "+Money(plan.Schedule.Amount))),PlanBar(value,plan.Schedule.Amount)],9,0);
            }
            if(goals.Children.Count==1)Append(goals,[Txt(Local("Link accounts to a savings goal or set a container target."),14,Muted)],10,0);
            Add(Card(goals));
        }
    }
    static (string,long)[] Position(Summary s)
    {
        long Sum(Func<Account,bool> match)=>s.Accounts.Where(match).Sum(a=>a.Balance);
        return [("Total assets",s.Assets),("Total liabilities",s.Liabilities),("Net worth",s.Net),
            ("Spendable cash",Sum(a=>a.Spendable&&Rules.IsCash(a))),("Wallets",s.Total(Wallet)),("Cash at home",s.Total(HomeCash)),
            ("Bank accounts",s.Total(Current,Savings,ForeignCurrency)),("Digital wallets",s.Total(Digital)),("Physical savings",Sum(a=>a.Physical)),
            ("Total savings",Sum(a=>a.Physical||a.Kind is Savings or FixedDeposit)),("Restricted savings",Sum(a=>(a.Sealed||a.Restricted)&&(a.Physical||a.Kind is Savings or FixedDeposit))),
            ("Reserved funds",Sum(a=>a.Restricted)),("Money to receive",s.Total(Receivable)),("Payables",-s.Total(Payable,OtherLiability)),("Outstanding loans",-s.Total(Loan)),
            ("Card debt",-Sum(a=>a.Kind==CreditCard&&a.Balance<0)),("In transit",s.Total(InTransit)),("Investments",s.Total(Investment,FixedDeposit))];
    }
    FrameworkElement FlowChart(Summary s)
    {
        var mint=dark?Paint("#53C2A5"):Paint("#138672");var orange=dark?Paint("#F7B780"):Paint("#F19769");
        var chart=Stack(Apart(Heading(Tr("Income vs expenses","ආදායම හා වියදම්")),Row(Txt("● "+Tr("Income","ආදායම"),12,mint),Txt("● "+Tr("Expenses","වියදම්"),12,dark?orange:Paint("#B34B2D")))));
        if(Private||s.Flows.Count==0){Append(chart,[Txt(Private?"••••••":Tr("No income or expenses in this period.","ආදායම් හෝ වියදම් නොමැත."),14,Muted)],15,0);return Card(chart);}
        var days=(To.Date-From.Date).Days+1;
        int count=days==1?6:Math.Min(8,days);
        var points=new List<(DateTime Start,DateTime Finish,long Income,long Expense)>();
        for(int i=0;i<count;i++)
        {
            var start=days==1?From.AddHours(i*4):From.AddDays(i*days/count);
            var finish=days==1?From.AddHours((i+1)*4):From.AddDays((i+1)*days/count);
            var segment=Summary.Calculate(vm.Scope,[],s.Journals.Where(x=>x.Data.Date>=start&&x.Data.Date<finish));
            points.Add((start,finish.AddTicks(-1),segment.Income,segment.Expenses));
        }
        decimal max=Math.Max(1,points.Max(p=>Math.Max(p.Income,p.Expense)));
        decimal min=Math.Min(0,points.Min(p=>Math.Min(p.Income,p.Expense)));
        double HeightOf(decimal n)=>(double)(154*n/(max-min));
        var graph=new Grid();
        var bars=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Height=154};
        var labels=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
        foreach(var p in points)
        {
            FrameworkElement Bar(long v,Brush color)=>new Border{Width=11,CornerRadius=new CornerRadius(3),Background=color,Height=HeightOf(Math.Abs((decimal)v)),
                VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(2,HeightOf(max-Math.Max(v,0)),2,0)};
            var pair=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
            pair.Children.Add(Bar(p.Income,mint));pair.Children.Add(Bar(p.Expense,orange));
            var hit=new Border{Background=Brushes.Transparent,Child=pair,Cursor=System.Windows.Input.Cursors.Hand,
                ToolTip=$"{Stamp(p.Start)} – {Stamp(p.Finish)}\n{Local("Income")}   {Money(p.Income)}\n{Local("Expenses")}   {Money(p.Expense)}"};
            hit.MouseLeftButtonUp+=(_,_)=>Safe(()=>{vm.From=p.Start;vm.To=p.Finish;vm.SetPeriod("Custom range");vm.Page="Transactions";Refresh();});
            bars.Children.Add(hit);
            var label=Txt(p.Start.ToString(days==1?"HH:mm":days<=31?"dd":"dd MMM",DisplayCulture),11.5,Muted);label.HorizontalAlignment=HorizontalAlignment.Center;labels.Children.Add(label);
        }
        for(int i=0;i<5;i++)graph.Children.Add(new Border{Background=Line,Height=1,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,i*38.5,0,0)});
        graph.Children.Add(bars);
        Append(chart,[Txt($"{DateLabel(From)} – {DateLabel(To)}   ·   {Currency}",12,Muted),graph,labels],12,0);
        return Card(chart);
    }
    FrameworkElement Distribution(Summary s)
    {
        var panel=Stack(Heading(Tr("Account distribution","ගිණුම් ව්‍යාප්තිය")));
        var visible=s.Accounts.Where(a=>a.Balance>0).OrderByDescending(a=>a.Balance).ToArray();
        if(Private||s.Assets==0){Append(panel,[Txt(Private?"••••••":Local("No positive balances."),14,Muted)],12,0);return Card(panel);}
        var parts=visible.Take(4).Select(a=>(a.Name,a.Balance,a.Id)).ToList();
        if(visible.Length>4)parts.Add((Local("Other"),visible.Skip(4).Sum(a=>a.Balance),0));
        string[] palette=["#16856F","#6C83DF","#F3A568","#6EC2CC","#A597D3"];
        var ring=new Grid{Height=124,Width=124,HorizontalAlignment=HorizontalAlignment.Center};
        var center=Stack(Txt(visible.Length.ToString(),23,Ink,FontWeights.SemiBold),Txt(Tr("accounts","ගිණුම්"),12,Muted));
        foreach(FrameworkElement t in center.Children){t.Margin=new Thickness(0);t.HorizontalAlignment=HorizontalAlignment.Center;}
        center.VerticalAlignment=VerticalAlignment.Center;ring.Children.Add(center);
        double angle=0;
        var legend=Stack();
        for(int i=0;i<parts.Count;i++)
        {
            var item=parts[i];decimal pct=item.Balance*100m/s.Assets;
            double arc=(double)pct*2*Math.PI/100;
            var segment=new Polyline{Stroke=Paint(palette[i]),StrokeThickness=15,ToolTip=item.Name+"   "+Money(item.Balance),Cursor=System.Windows.Input.Cursors.Hand};
            double gap=Math.Min(.022,arc/5);
            for(int step=0;step<=100;step++){double a=angle+gap+step*(arc-2*gap)/100;segment.Points.Add(new(62+52*Math.Sin(a),62-52*Math.Cos(a)));}
            angle+=arc;ring.Children.Add(segment);
            segment.MouseLeftButtonUp+=(_,_)=>Safe(()=>{vm.AccountId=item.Id==0?null:item.Id;vm.Page="Transactions";Refresh();});
            Append(legend,[Apart(Columns([0,1],Txt("●",12,Paint(palette[i])),Txt(item.Name,12.5,Muted)),Txt($"{pct:0.#}%",12.5,Ink,FontWeights.SemiBold))],4,0);
        }
        Append(panel,[ring,legend],10,0);return Card(panel);
    }
}
