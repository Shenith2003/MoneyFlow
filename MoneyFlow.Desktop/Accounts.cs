using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoneyFlow.Domain;
using MoneyFlow.Application;
using static MoneyFlow.Application.Finance;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    static string Required(TextBox input,string field) => string.IsNullOrWhiteSpace(input.Text)?throw new ArgumentException("Enter "+field+"."):input.Text.Trim();
    static T Selected<T>(ComboBox combo) => combo.SelectedItem is T item ? item : throw new ArgumentException("Select a valid option.");
    void Welcome()
    {
        navHost.Visibility=headerHost.Visibility=Visibility.Collapsed;
        Body.Children.Clear();
        var language=Pick(new[]{"English","සිංහල"},Sinhala?"සිංහල":"English");
        language.SelectionChanged+=(_,_)=>{ vm.Sinhala=language.SelectedIndex==1; Welcome(); };
        var currency=Pick(Currencies,Currency);
        var name=Box(Tr("Personal","පුද්ගලික"));
        var type=Pick(new[]{Tr("Personal","පුද්ගලික"),Tr("Business","ව්‍යාපාර")});
        var next=Btn(Tr("Create profile   →","පැතිකඩ සාදන්න   →"),()=>{
            var profile=Db.CreateProfile(Required(name,"a profile name"),type.SelectedIndex==1);
            Db.Set("profile",profile.ToString()); Db.Set("currency",currency.Text); Db.Set("language",language.Text);
            vm.Load(); Go("Dashboard"); EditAccount();
        },true);
        var restore=Btn(Tr("Restore from backup","උපස්ථයෙන් ප්‍රතිසාධනය"),()=>Go("Backup"));
        var form=Stack(Logo(),Txt(Tr("Welcome to MoneyFlow","MoneyFlow වෙත සාදරයෙන් පිළිගනිමු"),26,Ink,FontWeights.SemiBold),
            Txt(Tr("Create your first profile. You can add a wallet or a bank account in the next step.","ඔබේ පළමු පැතිකඩ සාදන්න. ඊළඟ පියවරේදී පසුම්බියක් හෝ බැංකු ගිණුමක් එක් කළ හැක."),14,Muted),
            Field(Tr("Profile name","පැතිකඩ නාමය"),name),
            Pair(Field(Tr("Profile type","වර්ගය"),type),Field(Tr("Currency","මුදල් ඒකකය"),currency)),
            Field(Tr("Language","භාෂාව"),language),next,restore);
        var left=Stack(Pill(Tr("  OFFLINE   /   LOCAL STORAGE  ","  දේශීය ගබඩාව  "),Brushes.White,Paint("#306D62")),
            Txt(Tr("Your money,\nin one place.","ඔබේ මුදල්\nඑකම තැනක."),38,Brushes.White,FontWeights.SemiBold),
            Txt(Tr("Track a wallet, run a business or save for a goal. Your records stay on this computer.","ඔබේ ගනුදෙනු මෙම පරිගණකයේ ගබඩා වේ."),16,Paint("#CFEBDF")));
        left.Children[0].SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Left);
        left.Margin=new Thickness(34,50,30,0);
        var hero=Hero(left);hero.CornerRadius=new CornerRadius(18,0,0,18);
        form.Margin=new Thickness(32,26,32,32);
        var panel=new Grid();panel.ColumnDefinitions.Add(new(){Width=new GridLength(0.85,GridUnitType.Star)});panel.ColumnDefinitions.Add(new());
        Grid.SetColumn(form,1);panel.Children.Add(hero);panel.Children.Add(form);
        var frame=new Border{MaxWidth=940,Background=Surface,CornerRadius=new CornerRadius(18),BorderBrush=Line,BorderThickness=new Thickness(1),Child=panel,Margin=new Thickness(20,Math.Max(20,(ActualHeight-630)/2),20,20)};
        Add(frame);
    }
    void Profiles()
    {
        Add(Filters(Btn(Tr("＋  New profile","＋  නව පැතිකඩ"),()=>{
            var name=Box();var business=Check("Business profile",true);
            if(Dialog(Local("New profile"),Stack(Field("Name",name),business),()=>{
                vm.ProfileId=Db.CreateProfile(Required(name,"a name"),business.IsChecked==true);vm.AccountId=null;
            }))Refresh();
        },true)));
        var journals=Db.History(From,To);var accounts=Db.Accounts(To);
        foreach(var p in Db.Profiles())
        {
            var data=Summary.Calculate(new Scope(p.Id,Currency),accounts,journals);
            var cap=journals.SelectMany(j=>j.Entries)
                .Where(e=>e.Bucket=="Equity"&&e.Category!="Opening"&&e.Currency==Currency&&e.ProfileId==p.Id).Sum(e=>-e.Amount);
            Add(Card(Stack(Apart(Row(Heading(p.Name),Pill(Local(p.Business?"Business":"Personal"))),Btn("Open profile",()=>{vm.ProfileId=p.Id;Go("Dashboard");})),
                Columns([1,1,1,1],Metric("Income",data.Income),Metric("Expenses",data.Expenses),Metric("Profit / loss",data.Income-data.Expenses),Metric("Net worth",data.Net)),
                Txt($"{Tr("Owner capital less drawings","හිමිකරුගේ ප්‍රාග්ධනයෙන් ගැනීම් අඩු කළ පසු")}   {Money(cap)}   ·   {data.Accounts.Count} {Tr("accounts","ගිණුම්")}",13,Muted))));
        }
        People();
    }
    void EditAccount(Account? account=null,bool physical=false)
    {
        physical=account?.Physical??physical;
        var profiles=Db.Profiles(); bool edit=account!=null;
        var a=account??new Account("",physical?AccountKind.PiggyBank:AccountKind.Wallet,ProfileId??profiles.First().Id,Currency,Created:DateTime.Today);
        var name=Box(a.Name);
        var kinds=Enum.GetValues<AccountKind>().Where(k=>k!=AccountKind.InTransit&&(a with{Kind=k}).Physical==physical).ToArray();
        var kind=Pick(kinds.Select(PlanAccountKind).ToArray(),PlanAccountKind(a.Kind));
        var profile=Pick(profiles,profiles.First(p=>p.Id==a.ProfileId));
        var currency=Pick(Currencies.Append(a.Currency).Distinct(),a.Currency);currency.IsEditable=true;
        var date=Day(a.Created); date.DisplayDateEnd=DateTime.Today;
        kind.IsEnabled=profile.IsEnabled=currency.IsEnabled=date.IsEnabled=!edit;
        var initial=Box("0");var bank=Box(a.Bank);var number=Box(a.Number);var notes=Box(a.Notes);
        var icon=Box(a.Icon); icon.MaxLength=4; var color=Box(a.Color);
        var restricted=Check(Tr("Reserve funds • exclude from spendable cash","වියදම් කළ හැකි මුදලින් ඉවත් කරන්න"),a.Restricted);
        var seal=Check("Sealed • count and open before withdrawal",a.Sealed); seal.IsEnabled=!a.Sealed;
        var purpose=Box(a.Purpose);var place=Box(a.Location);var target=Box(Units(a.Target));var by=Day(a.TargetDate);by.SelectedDate=a.TargetDate;
        var challenge=Check("Set a contribution schedule after saving",false);
        var fields=Stack(Field(Tr("Name","නම"),name),Pair(Field(Tr("Account type","වර්ගය"),kind),Field(Tr("Profile","පැතිකඩ"),profile)),
            Pair(Field(Tr("Currency","මුදල් ඒකකය"),currency),Field(Tr("Opening date","ආරම්භක දිනය"),date)));
        if(!edit) Append(fields,[Field(Tr("Opening amount • enter debts as a positive amount","ආරම්භක ශේෂය • ණය මුදල ධන අගයක් ලෙස යොදන්න"),initial)],12,0);
        if(physical) Append(fields,[Pair(Field("Savings purpose",purpose),Field("Physical location",place)),
            Pair(Field("Target amount • 0 for none",target),Field("Target date • optional",by)),seal],12,0);
        else Append(fields,[Pair(Field("Bank • optional",bank),Field("Account number or last digits",number))],12,0);
        Append(fields,[restricted,Pair(Field("Icon • emoji or initials",icon),Field("Color • #RRGGBB",color)),Field(Tr("Notes","සටහන්"),notes)],12,0);
        if(physical&&!edit)Append(fields,[challenge],10,0);
        long id=a.Id;
        if(!Dialog(edit?Local("Edit")+" • "+a.Name:physical?Tr("Create a savings container","නව කැටයක් සාදන්න"):Tr("Add an account","ගිණුමක් එක් කරන්න"),fields,()=>{
            ValidateColor(color.Text);
            Account next=a with {Name=Required(name,"a name"),Kind=kinds[kind.SelectedIndex],ProfileId=Selected<Profile>(profile).Id,
                Currency=currency.Text.Trim().ToUpperInvariant(),Created=edit?a.Created:date.SelectedDate??throw new ArgumentException("Select an opening date."),
                Notes=notes.Text,Bank=bank.Text,Number=number.Text,Color=color.Text,Icon=icon.Text,Restricted=restricted.IsChecked==true,
                Sealed=seal.IsChecked==true,Purpose=purpose.Text,Location=place.Text,Target=Amount(target,true),TargetDate=by.SelectedDate};
            if(edit) Db.UpdateAccount(next);
            else
            {
                var opening=Amount(initial,true);
                if(physical)RequireConsent($"{next.Name}  ·  {PlanAccountKind(next.Kind)}\n{next.Currency} {Units(opening)} {Tr("opening balance","ආරම්භක ශේෂය")}\n{Local(next.Sealed?"Sealed":"Open")}  ·  {Local(next.Restricted?"Restricted":"Available")}\n\n{Tr("Create this container?","මෙම කැටය සාදනවාද?")}");
                id=Db.CreateAccount(next,next.Liability?-opening:opening);
                vm.Currency=next.Currency;vm.AccountId=null;
                if(ProfileId!=null) vm.ProfileId=next.ProfileId;
            }
        },edit?"Save":Tr("Create","සාදන්න"),590))return;
        Refresh(); if(challenge.IsChecked==true) EditSchedule(Db.Accounts().Single(x=>x.Id==id));
    }
    static void ValidateColor(string s)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(s,"^#[0-9a-fA-F]{6}$")) throw new ArgumentException("Enter a six-digit hex color such as #08735F.");
    }
    bool archives;
    void ShowAccounts(bool physical)
    {
        var all=Db.Accounts().Where(a=>vm.Scope.Contains(a)&&(!physical||a.Physical)).ToArray();
        var active=all.Where(a=>!a.Archived&&!a.Closed).ToArray();
        var archived=Check(Tr("Show archived","සංරක්ෂිත පෙන්වන්න"),archives);archived.Click+=(_,_)=>{archives=archived.IsChecked==true;Safe(Refresh);};
        Add(Apart(Heading(physical?Tr("Physical savings","භෞතික ඉතුරුම්"):Tr("Your accounts","ඔබේ ගිණුම්")),
            Row(archived,Btn(physical?Tr("＋  New container","＋  නව කැටයක්"):Tr("＋  Add account","＋  නව ගිණුමක්"),()=>EditAccount(null,physical),true))));
        if(physical&&all.Length>0)
        {
            var ids=all.Select(a=>a.Id).ToHashSet();
            var history=Db.History();
            var transfers=history.Where(j=>j.Data.Kind.IsTransfer()).Select(j=>j.Id).ToHashSet();
            var money=history.Where(j=>j.Data.Kind.IsTransfer()||j.Data.Kind==Kind.Reversal&&transfers.Contains(j.Data.OriginalId??0))
                .SelectMany(j=>j.Entries.Take(j.Data.Kind==Kind.Exchange||j.Data.Kind==Kind.Reversal?j.Entries.Count:2)
                    .Where((e,index)=>e.AccountId is long id && ids.Contains(id) &&
                        !(index+1<j.Entries.Count&&j.Entries[index+1].Bucket=="Expense"&&j.Entries[index+1].Category is "Transfer fee" or "ATM fee"))
                    .Select(e=>(j.Data.Date,e.Amount))).ToList();
            var last=money.Where(x=>x.Amount>0).Select(x=>(DateTime?)x.Date).Max();
            Add(Card(Stack(Columns([1,1,1],Metric("Total savings",all.Sum(a=>a.Balance)),Metric("Available",active.Where(a=>a.Spendable).Sum(a=>a.Balance)),
                Metric("Sealed or restricted",all.Where(a=>a.Sealed||a.Restricted).Sum(a=>a.Balance))),RuleLine(),
                Columns([1,1,1],Metric("Contributions",money.Where(x=>x.Amount>0).Sum(x=>x.Amount)),Metric("Withdrawals",-money.Where(x=>x.Amount<0).Sum(x=>x.Amount)),
                Txt($"{active.Length} {Tr("active  ·  Last deposit","සක්‍රියයි  ·  අවසන් තැන්පතුව")}\n{(last==null?Local("None"):DateLabel(last.Value))}",13,Muted)))));
        }
        var shown=all.Where(a=>archives||!a.Archived&&!a.Closed).ToList();
        if(shown.Count==0)Add(Empty(physical?"Set up a piggy bank or cash envelope":"No active accounts in this view",
            physical?"Each container has its own statement. Deposits move money between your accounts.":"Add an account or change the profile and currency above."));
        var names=Db.Profiles().ToDictionary(p=>p.Id,p=>p.Name);
        foreach(var a in shown)
        {
            var title=Stack(Heading(a.Name),Txt($"{names[a.ProfileId]}   ·   {PlanAccountKind(a.Kind)}   ·   {a.Currency}",12.5,Muted));
            var icon=new Border{Background=Ground,Width=45,Height=45,CornerRadius=new CornerRadius(13),Child=a.Icon==""?Icon(a.Physical?"\uE7BF":"\uE8C7",20,dark?Good:Paint(a.Color)):Txt(a.Icon,18)};
            var list=Stack(Apart(Columns([0,1],icon,title),Txt(Money(a.Balance),21,a.Balance<0?Bad:Ink,FontWeights.SemiBold)));
            var chips=Row();
            if(a.Archived||a.Closed)chips.Children.Add(Pill(Local(a.Closed?"Closed":"Archived")));
            if(a.Restricted)chips.Children.Add(Pill(Local("Restricted")));
            if(a.Physical)chips.Children.Add(Pill(Local(a.Sealed?"Sealed":"Open")));
            if(a.Physical||a.VerifiedAt!=null)
            {
                var verified=!a.Sealed && a.Verified==a.Balance && a.VerifiedAt!=null;
                chips.Children.Add(Pill(Local(verified?"Matches last count":"Estimated"),Muted,Ground));
                if(a.VerifiedAt is DateTime dt) chips.Children.Add(Txt($"  {Local("Last count")}   {Money(a.Verified!.Value)}  ·  {DateLabel(dt)}",12,Muted));
            }
            if(chips.Children.Count>0)Append(list,[chips],12,0);
            if(a.Target>0&&!Private)
            {
                var pct=Math.Clamp(a.Balance*100m/a.Target,0,100);
                var deadline=a.TargetDate is DateTime d ? "  ·  "+(d.Date-DateTime.Today).Days+Tr(" days left"," දින ඉතිරියි"):"";
                Append(list,[Apart(Txt($"{a.Purpose}   {pct:0.#}% {Tr("of","•")} {Money(a.Target)}",13,Muted),Txt(a.Balance>=a.Target?Tr("Goal reached","ඉලක්කය සපුරා ඇත"):Money(a.Target-a.Balance)+Tr(" remaining"," ඉතිරියි")+deadline,13,Good)),
                    new ProgressBar{Value=(double)pct,Height=7,Foreground=Accent}],10,0);
            }
            var actions=Row();
            void Act(string label,Action fn,bool primary=false)=>Append(actions,[Btn(label,fn,primary)],0,7);
            if(!a.Archived&&!a.Closed&&a.Kind!=AccountKind.InTransit)
            {
                if(a.Physical)
                {
                    Act(Tr("Add money","මුදල් එක් කරන්න"),()=>Transfer(null,a),true);
                    if(!a.Sealed)Act(Tr("Withdraw","ආපසු ගන්න"),()=>Transfer(a));
                    Act(a.Sealed?"Open & count":"Open / distribute",()=>CountAccount(a,true));
                    if(!a.Sealed)Act("Count",()=>CountAccount(a));
                    Act("Plan",()=>EditSchedule(a));
                    Append(list,[ScheduleSummary(a)],8,0);
                }
                else if(a.Liquid) Act("Transfer",()=>Transfer(a),true);
                Act(Tr("Edit","සංස්කරණය"),()=>EditAccount(a));
            }
            Act(Tr("History","ඉතිහාසය"),()=>AccountHistory(a));
            if(a.Kind!=AccountKind.InTransit&&!a.Closed)Act(a.Archived?"Restore":"Archive",()=>{
                if(!Confirm(Local(a.Archived?"Restore":"Archive")+" "+a.Name+Tr("? Its balance and history will remain in reports.","? ශේෂය හා ඉතිහාසය වාර්තාවල තවදුරටත් පවතී.")))return;
                Db.UpdateAccount(a with{Archived=!a.Archived});Refresh();
            });
            Append(list,[actions],15,0);Add(Card(list));
        }
    }
    void AccountHistory(Account a)
    {
        var lines=Stack(Heading(Money(a.Balance,a.Currency)),Txt($"{Tr("Opened","ආරම්භය")} {DateLabel(a.Created)}   ·   {(Private?"":a.Notes)}",13,Muted));
        var balance=a.Balance;
        var rows=new List<string[]>();
        foreach(var j in Db.History().Where(j=>j.Entries.Any(e=>e.AccountId==a.Id)).OrderByDescending(j=>j.Data.Date).ThenByDescending(j=>j.Id))
        {
            var changed=j.Entries.Where(e=>e.AccountId==a.Id).Sum(e=>e.Amount);
            rows.Add([Stamp(j.Data.Date),PlanActivity(j.Data.Kind),Private?"":j.Data.Description,Money(changed,a.Currency),Money(balance,a.Currency)]);
            balance-=changed;
        }
        Append(lines,[ReportTable(a.Name,["Date","Type","Details","Change","Balance"],rows)],12,0);
        Dialog(a.Name,lines,width:900);
    }
}
