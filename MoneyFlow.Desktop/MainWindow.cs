using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using Microsoft.Win32;

namespace MoneyFlow.Desktop;

public partial class MainWindow : Window
{
    readonly Ledger Db;
    readonly WorkspaceViewModel vm;
    readonly bool demo, smoke;
    readonly StackPanel Body = new();
    readonly ScrollViewer content = new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly ScrollViewer nav = new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly DockPanel main = new();
    readonly Border navHost=new(), headerHost=new();
    long? ProfileId => vm.ProfileId;
    string Currency => vm.Currency;
    DateTime From => vm.From;
    DateTime To => vm.To;
    List<Account> Accounts(bool all=false) => Db.Accounts().Where(a => !a.Archived && !a.Closed && a.Kind!=AccountKind.InTransit && (all || ProfileId==null || a.ProfileId==ProfileId)).ToList();
    static readonly string[] Currencies = ["LKR","USD","EUR","GBP","AUD","CAD","INR","AED","SGD","CNY","MYR","NZD","CHF","THB","SAR","QAR","HKD","PKR","BDT"];
    static readonly (string Key,string Name,string Si,string Icon)[] Pages =
    [
        ("Dashboard","Dashboard","දළ විශ්ලේෂණය","\uE80F"),("Accounts","Accounts & wallets","ගිණුම් හා පසුම්බි","\uE8C7"),
        ("Transactions","Transactions","ගනුදෙනු","\uE8FD"),("Transfers","Money transfers","මුදල් මාරු","\uE8AB"),
        ("Savings","Piggy banks","කැට හා ඉතුරුම්","\uE7BF"),("Reconciliation","Reconciliation","ශේෂ සැසඳීම","\uE9D5"),
        ("Loans","Loans & debts","ණය","\uE825"),("Bills","Bills & subscriptions","බිල්පත්","\uE8A5"),
        ("Budgets","Budgets","අයවැය","\uE9D2"),("Goals","Savings goals","ඉතුරුම් ඉලක්ක","\uE7C1"),
        ("Profiles","Profiles","පැතිකඩ","\uE821"),("Assets","Assets & liabilities","වත්කම් හා වගකීම්","\uE80F"),
        ("Calendar","Calendar","දින දර්ශනය","\uE787"),("Reports","Reports & analytics","වාර්තා","\uE9D9"),
        ("Assistant","AI assistant","සහායක","\uE945"),("Backup","Backup & restore","උපස්ථ හා ප්‍රතිසාධනය","\uE896"),
        ("Settings","Settings","සැකසුම්","\uE713")
    ];
    public MainWindow(Ledger db, bool demo=false, bool smoke=false)
    {
        Db=db; this.demo=demo; this.smoke=smoke;
        vm=new(Db); DataContext=vm;
        Title = demo ? "MoneyFlow   •   Sample workspace" : "MoneyFlow";
        Width=Math.Min(1440,SystemParameters.WorkArea.Width); Height=Math.Min(950,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(940,SystemParameters.WorkArea.Width);
        MinHeight=Math.Min(600,SystemParameters.WorkArea.Height);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        FontFamily=new FontFamily("Segoe UI Variable Text, Segoe UI, Nirmala UI"); FontSize=14;
        UseLayoutRounding=true; TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        navHost.Width=230; navHost.Child=nav; navHost.BorderThickness=new Thickness(0,0,1,0);
        DockPanel.SetDock(navHost,Dock.Left); main.Children.Add(navHost);
        DockPanel.SetDock(headerHost,Dock.Top); main.Children.Add(headerHost);
        Body.Margin=new Thickness(28,6,28,30);
        content.Content=Body; main.Children.Add(content); Content=main;
        SizeChanged+=(_,_)=>ApplyWorkspaceSpacing(ActualWidth);
        PreviewKeyDown+=(_,e)=>{
            if(Keyboard.Modifiers==ModifierKeys.None && (e.Key==Key.F11 || fullScreen && e.Key==Key.Escape))
            {
                e.Handled=true;
                if(!e.IsRepeat) ToggleFullScreen();
                return;
            }
            if(Keyboard.Modifiers!=ModifierKeys.Control || Db.Profiles().Count==0) return;
            if(Private && e.Key is not (Key.H or Key.L))return;
            Action? act=e.Key switch {Key.N=>QuickAdd, Key.T=>()=>Transfer(), Key.F=>()=>Go("Transactions"), Key.H=>HideAmounts,
                Key.L when HasLock=>LockSession, _=>null};
            if(act!=null){ e.Handled=true; Safe(act); }
        };
    }
    bool fullScreen;
    WindowState previousWindowState;
    WindowStyle previousStyle;
    ResizeMode previousResize;
    void ToggleFullScreen()
    {
        if (!fullScreen)
        {
            previousWindowState=WindowState;
            previousStyle=WindowStyle;
            previousResize=ResizeMode;
            WindowState=WindowState.Normal;
            WindowStyle=WindowStyle.None;
            ResizeMode=ResizeMode.NoResize;
            WindowState=WindowState.Maximized;
        }
        else
        {
            WindowState=WindowState.Normal;
            WindowStyle=previousStyle;
            ResizeMode=previousResize;
            WindowState=previousWindowState;
        }
        fullScreen=!fullScreen;
    }
    void ApplyWorkspaceSpacing(double width)
    {
        navHost.Width=width<1000 ? 178 : width<1150 ? 202 : 230;
        var edge=width<1000 ? 12 : width<1150 ? 18 : 28;
        Body.Margin=new Thickness(edge,6,edge,30);
    }
    internal bool Start(StartupTicket? ticket)
    {
        if (demo) PopulateExample();
        vm.Load(); ApplyTheme();
        if(!InitializeProtection(cloud?.ProtectionPath ?? Db.Path,ticket)) return false;
        if(!demo && !smoke && cloud==null) WatchLocalDrive();
        Loaded += (_,_)=>{
            if(smoke){ RunSmoke(); return; }
            Safe(()=>{
                if(Db.Profiles().Count==0) Welcome(); else Refresh();
                WatchSystem();
                if(!demo) StartReminders();
                if(UpdateChecksEnabled) CheckUpdates(startup:true);
            });
        };
        return true;
    }
    void ApplyTheme()
    {
        var theme=Db.Get("theme","System");
        dark=theme=="Dark" || theme=="System" && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;
        System.Windows.Application.Current.ThemeMode=dark?System.Windows.ThemeMode.Dark:System.Windows.ThemeMode.Light;
        Accent=Paint(Db.Get("accent","#08735F")); Resources["Focus"]=Good;
        main.Background=Background=Ground; Foreground=Ink; navHost.Background=Surface; navHost.BorderBrush=Line;
    }
    void Go(string page)
    {
        vm.Page=page;
        vm.AccountId=null;
        content.ScrollToHome();
        Refresh();
    }
    void HideAmounts(){ vm.Private=!Private; Refresh(); }
    void Refresh()
    {
        generation++;
        pageReady=Task.CompletedTask;
        if(themeChanged){themeChanged=false;ApplyTheme();}
        if(displayedDate!=DateTime.Today){displayedDate=DateTime.Today;vm.SetPeriod(vm.Period);}
        if(Db.Profiles().Count==0 && vm.Page!="Backup"){ Welcome(); return; }
        if(Private){Body.Children.Clear();CoverWorkspace();return;}
        navHost.Visibility=Visibility.Visible; headerHost.Visibility=Visibility.Visible;
        BuildChrome();
        Body.Children.Clear();
        switch(vm.Page)
        {
            case "Dashboard" or "Transactions" or "Transfers" or "Reports": pageReady=ReadPage(generation); break;
            case "Accounts": ShowAccounts(false); break;
            case "Savings": ShowAccounts(true); break;
            case "Reconciliation": Reconciliations(); break;
            case "Profiles": Profiles(); break;
            case "Settings": Settings(); break;
            case "Loans": ShowLoans(); break;
            case "Bills": ShowBills(); break;
            case "Goals": ShowGoals(); break;
            case "Assets": ShowAssets(); break;
            case "Budgets": ShowBudgets(); break;
            case "Calendar": ShowCalendar(); break;
            case "Backup": ShowBackup(); break;
            case "Assistant": ShowAssistant(); break;
        }
        if(!smoke && SystemParameters.ClientAreaAnimation) Body.BeginAnimation(OpacityProperty,new DoubleAnimation(.45,1,TimeSpan.FromMilliseconds(160)));
    }
    UIElement Logo()
    {
        var mark=new System.Windows.Shapes.Path{Data=Geometry.Parse("M2,22 L2,10 L8,5 L14,11 L24,1 L24,9 L14,19 L8,13 L8,22Z M14,23 L24,13 L24,20 L21,23Z"),Fill=OnAccent,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        var logo=Row(new Border{Width=38,Height=38,Background=Accent,CornerRadius=new CornerRadius(11),Child=mark},Txt("MoneyFlow",22,Ink,FontWeights.Bold));
        logo.Margin=new Thickness(9,7,0,23); return logo;
    }
    void BuildChrome()
    {
        var items=new StackPanel{Margin=new Thickness(12,15,10,16)};
        items.Children.Add(Logo());
        foreach(var p in Pages)
        {
            if (p.Key is "Loans" or "Reports" or "Backup")
            {
                var group=Txt(p.Key switch{"Loans"=>Tr("PLANNING","සැලසුම්"),"Reports"=>Tr("INSIGHTS","විශ්ලේෂණය"),_=>Tr("SYSTEM","පද්ධතිය")},10.5,Muted,FontWeights.SemiBold);
                group.Margin=new Thickness(14,17,0,6);
                items.Children.Add(group);
            }
            bool selected=p.Key==vm.Page;
            var b=Btn("",()=>Go(p.Key));
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Background=selected ? Tint : Brushes.Transparent; b.BorderBrush=Brushes.Transparent;
            b.Padding=new Thickness(11,8,2,8); b.Margin=new Thickness(0,1,0,1);
            var ico=Icon(p.Icon,16,selected?Good:Muted); ico.Width=18;
            var name=Tr(p.Name,p.Si);
            b.Content=Columns([0,1],ico,Txt(name,13.4,selected?Good:Ink,selected?FontWeights.SemiBold:FontWeights.Normal));
            System.Windows.Automation.AutomationProperties.SetName(b,name);
            b.MouseEnter+=(_,_)=>{if(!selected)b.Background=Ground;};
            b.MouseLeave+=(_,_)=>{if(!selected)b.Background=Brushes.Transparent;};
            items.Children.Add(b);
        }
        var offset=nav.VerticalOffset;
        nav.Content=items; nav.ScrollToVerticalOffset(offset);
        var page=Pages.Single(p=>p.Key==vm.Page);
        var profiles=Db.Profiles();
        var options=new List<object>{Tr("All profiles","සියලු පැතිකඩ")}; options.AddRange(profiles);
        var picker=SizeTo(Pick(options,profiles.FirstOrDefault(p=>p.Id==ProfileId)),145);
        System.Windows.Automation.AutomationProperties.SetName(picker,Local("Profile"));
        picker.SelectionChanged+=(_,_)=>{vm.ProfileId=(picker.SelectedItem as Profile)?.Id;vm.AccountId=null;Safe(Refresh);};
        var currencies=Db.Accounts().Select(a=>a.Currency).Append(Db.Get("currency","LKR")).Append(Currency).Distinct().Order().ToArray();
        var code=Pick(currencies,Currency); code.MinWidth=78;
        System.Windows.Automation.AutomationProperties.SetName(code,Local("Currency"));
        code.SelectionChanged+=(_,_)=>{vm.Currency=(string)code.SelectedItem;vm.AccountId=null;Safe(Refresh);};
        var right=Row(picker,code,GlyphButton(Private?"\uE890":"\uE7B3",Tr("Hide or show amounts","මුදල් සඟවන්න හෝ පෙන්වන්න")+"  Ctrl+H",HideAmounts));
        if(HasLock) Append(right,[GlyphButton("\uE72E","Lock   Ctrl+L",LockSession)],0,8);
        Append(right,[Btn(Tr("＋  Quick add","＋  එක් කරන්න"),QuickAdd,true)],0,8);
        var heading=Txt(Tr(page.Name,page.Si),27,Ink,FontWeights.SemiBold);
        var header=Apart(heading,right);
        header.Margin=new Thickness(27,23,28,18);
        headerHost.Child=header;
    }
    void QuickAdd()
    {
        if(Private)return;
        var w = new ContextMenu();
        void Link(string label, Action action)
        {
            var item=new MenuItem{Header=label,Padding=new Thickness(10,7,24,7)};
            item.Click+=(_,_)=>Safe(action); w.Items.Add(item);
        }
        Link(Tr("Add income","ආදායමක්"),()=>NewEntry(Kind.Income)); Link(Tr("Add expense","වියදමක්"),()=>NewEntry(Kind.Expense));
        Link(Tr("Transfer money","මුදල් මාරු කරන්න"),()=>Transfer());
        Link(Tr("Add to piggy bank","කැටයට එක් කරන්න"),()=>{var a=Accounts().FirstOrDefault(a=>a.Physical); if(a==null)EditAccount(null,true);else Transfer(null,a);});
        Link(Tr("Record loan","ණය සටහන් කරන්න"),NewLoan);
        Link(Tr("Pay bill","බිල්පත් ගෙවන්න"),PayBill);
        w.PlacementTarget=headerHost; w.Placement=System.Windows.Controls.Primitives.PlacementMode.RelativePoint;
        w.HorizontalOffset=Math.Max(0,headerHost.ActualWidth-215); w.VerticalOffset=63;
        w.IsOpen=true;
    }
    FrameworkElement Filters(params UIElement[] extra)
    {
        string[] periods=["Today","This week","This month","This year","Custom range"];
        string[] local=Sinhala?["අද","මෙම සතිය","මෙම මාසය","මෙම වසර","කාල පරාසය"]:periods;
        var span=Pick(local,local[Array.IndexOf(periods,vm.Period)]);
        System.Windows.Automation.AutomationProperties.SetName(span,Tr("Period","කාල සීමාව"));
        span.SelectionChanged+=(_,_)=>Safe(()=>{
            var key=periods[span.SelectedIndex];
            if(key=="Custom range")
            {
                var start=Day(From);var end=Day(To);
                Dialog(Tr("Custom range","කාල පරාසය"),Pair(Field("From",start),Field("Through",end)),()=>{
                    if(!start.SelectedDate.HasValue || !end.SelectedDate.HasValue || start.SelectedDate>end.SelectedDate)throw new ArgumentException("Select a valid date range.");
                    vm.From=start.SelectedDate.Value;vm.To=Finance.End(end.SelectedDate.Value);vm.SetPeriod(key);
                },"Apply");
            }else vm.SetPeriod(key);
            Refresh();
        });
        var accounts=Db.Accounts().Where(a=>(ProfileId==null||a.ProfileId==ProfileId)&&a.Currency==Currency).ToArray();
        var choice=SizeTo(Pick(new object[]{Tr("All accounts","සියලු ගිණුම්")}.Concat(accounts),accounts.FirstOrDefault(a=>a.Id==vm.AccountId)),174);
        System.Windows.Automation.AutomationProperties.SetName(choice,Local("Account"));
        choice.SelectionChanged+=(_,_)=>{ vm.AccountId=(choice.SelectedItem as Account)?.Id; Safe(Refresh); };
        var row=Row(span,choice);
        if(vm.Period=="Custom range") Append(row,[Txt(DateLabel(From)+" – "+DateLabel(To),12,Muted)],0,10);
        return extra.Length>0 ? Apart(row,Row(extra)) : row;
    }
}
