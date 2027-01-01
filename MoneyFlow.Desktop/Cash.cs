using System.Windows;
using System.Windows.Controls;
using System.Globalization;
using MoneyFlow.Domain;
using MoneyFlow.Application;
using static MoneyFlow.Application.Finance;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    const string NotesDefault="5000 1000 500 100 50 20",CoinsDefault="20 10 5 2 1",PresetsDefault="10 20 50 100 200 500 1000";
    static IEnumerable<long> Values(string value) => value.Split([' ',';','\n','\r','\t'],StringSplitOptions.RemoveEmptyEntries)
        .Where(x=>!x.StartsWith('!')).Select(x=>Parse(x)).Distinct().OrderDescending();
    void Counter(Action<long,List<CountItem>>? accept=null)
    {
        var fields=new List<(long Value,bool Coin,TextBox Quantity,TextBlock Subtotal)>();
        var panel=Stack();
        var total=Heading("");var breakdown=Txt("",13,Muted);
        List<CountItem> Counts() => fields.Select(x=>new CountItem(x.Value,
            int.TryParse(x.Quantity.Text, NumberStyles.None,CultureInfo.InvariantCulture,out int qty)?qty:throw new ArgumentException("Enter a whole, nonnegative quantity."),x.Coin)).Where(i=>i.Quantity>0).ToList();
        void Update()
        {
            try
            {
                var items=Counts();
                var sum=Rules.Count(items);
                foreach(var f in fields) f.Subtotal.Text=Money(f.Value*int.Parse(f.Quantity.Text),"LKR");
                var notes=items.Where(x=>!x.Coin).ToList();var coins=items.Where(x=>x.Coin).ToList();
                breakdown.Text=$"{notes.Sum(x=>(long)x.Quantity)} {Tr("notes","නෝට්ටු")}  ·  {Money(Rules.Count(notes),"LKR")}      {coins.Sum(x=>(long)x.Quantity)} {Tr("coins","කාසි")}  ·  {Money(Rules.Count(coins),"LKR")}";
                total.Text=Tr("Total counted   ","ගණන් කළ එකතුව   ")+Money(sum,"LKR");
            }
            catch(Exception ex) when (ex is ArgumentException or OverflowException or InvalidOperationException)
            { total.Text=Tr("Check quantities","සංඛ්‍යා පරීක්ෂා කරන්න");breakdown.Text="";foreach(var row in fields)row.Subtotal.Text="—"; }
        }
        foreach(var coin in new[]{false,true})
        {
            Append(panel,[Txt(coin?Tr("Coins","කාසි"):Tr("Banknotes","නෝට්ටු"),14,Good,FontWeights.SemiBold)],10,0);
            foreach(var value in Values(Db.Get(coin?"coins":"notes",coin?CoinsDefault:NotesDefault)))
            {
                var input=Box("0");input.MinWidth=60;input.Width=78;input.HorizontalContentAlignment=HorizontalAlignment.Center;
                var subtotal=Txt("",13,Ink,FontWeights.SemiBold);
                void Change(int by){input.Text=Math.Max(0,(int.TryParse(input.Text,out var n)?n:0)+by).ToString();}
                fields.Add((value,coin,input,subtotal)); input.TextChanged+=(_,_)=>Update();
                Append(panel,[Columns([1,0,1.3],Txt(Tr("Rs. ","රු. ")+Units(value)),Row(Btn("−",()=>Change(-1)),input,Btn("+",()=>Change(1))),subtotal)],5,0);
            }
        }
        Update();
        var view=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=Math.Max(230,Math.Min(585,SystemParameters.WorkArea.Height-340)),Content=panel};
        Dialog(Tr("LKR cash counter","මුදල් ගණකය"),Stack(total,breakdown,RuleLine(),view),accept==null?null:()=>{var c=Counts();accept(Rules.Count(c),c);},"Use count",590);
    }
    Func<Account,string> ProfileLabels()
    {
        var names=Db.Profiles().ToDictionary(x=>x.Id,x=>x.Name);
        return a=>a.Name+" · "+names[a.ProfileId];
    }
    void Reconciliations()
    {
        Add(Apart(Heading(Tr("Verify balances","ශේෂ තහවුරු කරන්න")),Row(Btn("Import statement",ImportStatement),Btn("Cash counter",()=>Counter(),true))));
        var label=ProfileLabels();
        var all=Accounts().Where(a=>a.Currency==Currency).ToList();
        if(all.Count==0) Add(Empty("No accounts to check","Create a wallet or bank account to compare your ledger with the actual balance.","Add account",()=>EditAccount()));
        foreach(var a in all)
        {
            var history=Db.Counts(a.Id);
            var latest=history.FirstOrDefault();
            var last=latest==null?Tr("No counts yet","තවම ගණන් කර නැත"):$"{Local("Last count")}   {Stamp(latest.Date)}   ·   {Money(latest.Actual)}   ·   {Local("Difference")}   {Money(latest.Actual-latest.Expected)}";
            Add(Card(Stack(Apart(Heading(label(a)),Txt(Money(a.Balance),18,Ink,FontWeights.SemiBold)),Txt(last,13,Muted),
                Row(Btn(a.Sealed?"Open & count":"Compare balance",()=>CountAccount(a,a.Sealed),true),Btn("Count history",()=>CountHistory(a,label(a))),
                Btn("Account history",()=>AccountHistory(a)),Btn("Missing entry",()=>NewEntry(Kind.Expense,a))))));
        }
    }
    void CountHistory(Account a,string label)
    {
        var rows=Stack();
        void Reload()
        {
            rows.Children.Clear();
            var history=Db.Counts(a.Id);
            if(history.Count==0)rows.Children.Add(Txt(Tr("No counts yet","තවම ගණන් කර නැත")));
            else rows.Children.Add(Btn(Tr("View table and export","වගුව බලන්න සහ අපනයනය කරන්න"),()=>Dialog(label,
                ReportTable(label,["When","Expected","Actual","Difference","Adjustment","Notes"],
                    history.Select(c=>new[]{Stamp(c.Date),Money(c.Expected),Money(c.Actual),Money(c.Actual-c.Expected),
                        c.AdjustmentId?.ToString()??"—",Private?"":c.Notes})),width:870)));
            foreach(var c in history)
            {
                var caption=$"#{c.Id}   ·   {Stamp(c.Date)}";
                void Edit()
                {
                    var actual=Box(Units(c.Actual)); var notes=Box(c.Notes);
                    IReadOnlyList<CountItem> items=c.Items;
                    actual.TextChanged+=(_,_)=>items=[];
                    var fields=Stack(Txt(Tr("Editing the observation leaves the ledger unchanged. Entering a different amount clears the old breakdown.",
                        "මෙම සටහන වෙනස් කළත් ගිණුම් ශේෂය වෙනස් නොවේ. අගය වෙනස් කළ විට කලින් ඇතුළත් කළ නෝට්ටු හා කාසි විස්තර මැකේ."),13,Muted),
                        Field(Local("Actual"),actual),Field(Local("Notes"),notes));
                    if(Rules.IsCash(a)&&a.Currency=="LKR")
                        Append(fields,[Btn("Count notes & coins",()=>Counter((n,counts)=>{actual.Text=Units(n);items=counts;}))],8,0);
                    if(Dialog(caption,fields,()=>Db.EditCount(c,Amount(actual,true,a.Liability),notes.Text,items)))Reload();
                }
                var actions=c.AdjustmentId!=null ? Row(Pill(Local("Adjustment")+" #"+c.AdjustmentId)) :
                    c.OpenedContainer ? Row(Pill(Tr("Container opened","කැටය විවෘත කරන ලදි"))) :
                    Row(Btn("Edit",Edit),RemovalButton(Tr("Delete","මකන්න"),()=>{
                        if(!Confirm(caption+"\n"+Tr("Delete this count? The ledger balance stays the same.","මෙම සටහන මකන්නද? ගිණුම් ශේෂය වෙනස් නොවේ.")))return;
                        Db.DeleteCount(c);Reload();
                    }));
                Append(rows,[Apart(Heading(caption),actions),
                    Txt($"{Local("Expected")}  {Money(c.Expected)}     {Local("Actual")}  {Money(c.Actual)}     {Local("Difference")}  {Money(c.Actual-c.Expected)}"),
                    Txt(c.Notes,13,Muted),RuleLine()],8,0);
            }
        }
        Reload();
        Dialog(label,rows,width:740);
        Refresh();
    }
    void CountAccount(Account a,bool open=false)
    {
        var label=ProfileLabels();
        var actual=Box();var reason=Box();var approve=Check(Tr("Approve a ledger adjustment for the difference","වෙනස සඳහා ගැලපීම අනුමත කරන්න"),false);
        var close=Check("Close the emptied container and keep its history",false);
        var diff=Heading(Local("Enter the actual balance"));
        var lines=Stack(Apart(Txt($"{PlanAccountKind(a.Kind)}   ·   {Tr("Since","ආරම්භය")} {DateLabel(a.Created)}",13,Muted),Btn("History",()=>AccountHistory(a))),
            Metric(Tr("Recorded balance","සටහන් කළ ශේෂය"),a.Balance,a.Currency));
        List<CountItem>? items=null;
        actual.TextChanged+=(_,_)=>{
            items=null;
            try{var change=Amount(actual,true,a.Liability)-a.Balance; diff.Text=Tr("Difference   ","වෙනස   ")+Money(change,a.Currency);diff.Foreground=change==0?Good:Bad;}
            catch(Exception ex) when(ex is ArgumentException or OverflowException){diff.Text=Tr("Check the amount","මුදල පරීක්ෂා කරන්න");}
        };
        UIElement entry=Field(a.Liability?"Actual signed balance • negative for debt":Tr("Actual balance","සැබෑ ශේෂය"),actual);
        if(Rules.IsCash(a)&&a.Currency=="LKR")entry=Apart(entry,Btn("Count notes & coins",()=>Counter((n,c)=>{actual.Text=Units(n);items=c;})));
        Append(lines,[entry,diff,Field(Tr("Reason for difference or notes","වෙනසට හේතුව"),reason),approve],12,0);
        var destinations=new List<(Account A,TextBox Box)>();
        if(open)
        {
            Append(lines,[RuleLine(),Heading(Local("Distribute counted cash")),Txt(Local("Leave amounts blank to keep the rest in this container."),13,Muted)],12,0);
            foreach(var dest in Accounts(true).Where(d=>d.Id!=a.Id&&d.Currency==a.Currency&&d.Liquid))
            {
                var amt=Box();destinations.Add((dest,amt));
                Append(lines,[Pair(Txt(label(dest)+"   ·   "+Money(dest.Balance,dest.Currency)),amt)],7,0);
            }
            Append(lines,[close],12,0);
        }
        else Append(lines,[Txt(Local("An unapproved difference is saved as a count only. To record a missing transaction, cancel and use Missing entry."),13,Muted)],8,0);
        var key=Guid.NewGuid().ToString();
        if(Dialog((open?Tr("Open & reconcile","විවෘත කර ශේෂ සසඳන්න"):Local("Reconcile"))+"   ·   "+label(a),lines,()=>{
            var n=Amount(actual,true,a.Liability);var delta=n-a.Balance;
            bool adjust=delta!=0&&approve.IsChecked==true;
            if(open&&delta!=0&&!adjust)throw new ArgumentException("Record a missing transaction first, or approve the difference and give a reason.");
            if(adjust)Required(reason,"an adjustment reason");
            var splits=destinations.Where(d=>!string.IsNullOrWhiteSpace(d.Box.Text)).Select(d=>new Allocation(d.A.Id,Amount(d.Box))).ToList();
            long remaining=(adjust?n:a.Balance)-splits.Sum(d=>d.Amount);
            if(open&&(remaining<0||close.IsChecked==true&&remaining!=0))throw new ArgumentException("Check the allocation. Closing requires a zero remainder.");
            var preview=$"{label(a)}\n{Local("Recorded")}   {Money(a.Balance,a.Currency)}\n{Tr("Counted","ගණන් කළ")}   {Money(n,a.Currency)}\n{Local("Difference")}   {Money(delta,a.Currency)}\n"+(adjust?Tr("Adjust with reason • ","ශේෂය ගළපන හේතුව • ")+reason.Text:Tr("No balance adjustment","ශේෂය වෙනස් නොවේ"));
            foreach(var d in splits)
            {
                var dest=destinations.Single(x=>x.A.Id==d.AccountId).A;
                preview+=$"\n{label(dest)}   +{Money(d.Amount,a.Currency)}   →   {Money(dest.Balance+d.Amount,a.Currency)}";
            }
            RequireConsent(preview+$"\n\n{Tr("Final balance","අවසන් ශේෂය")}   {Money(remaining,a.Currency)}\n"+(open?(close.IsChecked==true?Tr("Close container","කැටය වසන්න"):Tr("Open container","කැටය විවෘත කරන්න"))+"\n":"")+Tr("Confirm these changes?","මෙම වෙනස්කම් තහවුරු කරනවාද?"));
            Db.Reconcile(new(a.Id,a.Balance,n,DateTime.Now,reason.Text,adjust,open,close.IsChecked==true,splits,items,key));
        },"Review",600))Refresh();
    }
    static DateTime When(DatePicker date, TextBox time,bool allowFuture=false)
    {
        if(date.SelectedDate is not DateTime d || !TimeOnly.TryParseExact(time.Text.Trim(),["HH:mm","H:mm","HH:mm:ss"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var t))
            throw new ArgumentException("Enter a valid date and a 24-hour time such as 08:45.");
        var result=d.Date+t.ToTimeSpan();
        if(result>DateTime.Now&&!allowFuture)throw new ArgumentException("Choose a draft or recurring schedule for future activity.");
        return result;
    }
    void Transfer(Account? source=null,Account? destination=null,Posting? draft=null,long? correction=null)
    {
        var label=ProfileLabels();
        var list=Accounts(true).Where(a=>!a.Liability&&a.Kind!=AccountKind.Receivable).OrderByDescending(a=>a.ProfileId==ProfileId).ThenByDescending(a=>a.Currency==Currency).ToList();
        if(correction!=null && (draft==null||!list.Any(a=>a.Id==draft.AccountId&&!a.Sealed)||!list.Any(a=>a.Id==draft.OtherId)))
            throw new ArgumentException(Tr("Restore both accounts and open any sealed source first.","පළමුව ගිණුම් දෙකම සක්‍රිය කර මුද්‍රා කළ මූලාශ්‍රයක් ඇත්නම් එය විවෘත කරන්න."));
        if(list.Count<2){Info("A transfer needs two active asset accounts. Add the other account first.");EditAccount();return;}
        var src=source??list.FirstOrDefault(a=>a.Id==draft?.AccountId)??list.FirstOrDefault(a=>!a.Sealed&&a.Id!=destination?.Id);
        var dest=destination??list.FirstOrDefault(a=>a.Id==draft?.OtherId)??list.FirstOrDefault(a=>a.Id!=src?.Id);
        var from=Pick(list.Where(a=>!a.Sealed).ToArray(),src);var to=Pick(list,dest);
        var amount=Box(draft==null||draft.Amount==0?"":Units(draft.Amount));var fee=Box(Units(draft?.Fee??0));
        var when=draft?.Date??DateTime.Now;var day=Day(when);var time=Box(when.ToString("HH:mm:ss"));
        var rate=Box(draft?.Rate>0?draft.Rate.ToString(CultureInfo.InvariantCulture):"");
        var received=Box(draft?.Received is long actual?Units(actual):"");
        var pending=Check("Pending • hold in transit until completion",draft?.Kind==Kind.Pending);
        var description=Box(draft?.Description??"");
        var notes=Box(draft?.Notes??""); var reference=Box(draft?.Reference??"");var path=Box(draft?.Attachment??"");path.Tag=draft?.NewReceipt;
        var exchange=Pair(Field("Destination units per source unit",rate),Field("Actual received • optional",received));
        var presets=Row();
        foreach(var v in Values(Db.Get("presets",PresetsDefault)).Reverse())
        {
            var b=Btn(Units(v),()=>amount.Text=Units(v));b.Padding=new Thickness(10,6,10,6); Append(presets,[b],0,6);
        }
        string Breakdown(IEnumerable<CountItem> counts)=>"\n"+string.Join(", ",counts.Select(i=>$"{i.Quantity} × {Units(i.Value)} {(i.Coin?"coins":"notes")}"));
        List<CountItem>? items=correction!=null?draft?.Denominations?.ToList():null;
        if(items!=null)
        {
            var old=Breakdown(items);
            if(notes.Text.EndsWith(old,StringComparison.Ordinal))notes.Text=notes.Text[..^old.Length];
        }
        amount.TextChanged+=(_,_)=>items=null;
        Append(presets,[Btn("Count",()=>Counter((n,c)=>{amount.Text=Units(n);items=c;}))],0,6);
        var balances=Txt("",13,Good,FontWeights.SemiBold);
        void Present()
        {
            if(from.SelectedItem is not Account s||to.SelectedItem is not Account t)return;
            bool fx=s.Currency!=t.Currency;
            exchange.Visibility=fx?Visibility.Visible:Visibility.Collapsed;
            pending.Visibility=fx?Visibility.Collapsed:Visibility.Visible;
            presets.Visibility=s.Currency=="LKR"&&(s.Physical||t.Physical)?Visibility.Visible:Visibility.Collapsed;
            balances.Text=$"{label(s)}   {Money(s.Balance,s.Currency)}     →     {label(t)}   {Money(t.Balance,t.Currency)}";
        }
        from.SelectionChanged+=(_,_)=>{items=null;Present();}; to.SelectionChanged+=(_,_)=>{items=null;Present();}; Present();
        var panel=Stack(Pair(Field(Tr("From account","මුදල් යවන ගිණුම"),from),Field(Tr("To account","ලබන ගිණුම"),to)),balances,
            Pair(Field(Tr("Amount","මුදල"),amount),Field(Tr("Separate fee","ගාස්තු"),fee)),presets,exchange,Pair(Field("Date",day),Field("Time",time)),pending,
            Field(Tr("Description","විස්තරය"),description),Pair(Field("Reference",reference),Field("Notes / reason",notes)));
        if(correction==null)Append(panel,[Attachment(path)],8,0);
        else Append(panel,[Txt(Tr("Existing receipts follow this edit. Open the journal to replace or delete files.",
            "දැනට ඇති රිසිට්පත් රඳවා ගනී. ඒවා වෙනස් කිරීමට හෝ මැකීමට ගනුදෙනුව විවෘත කරන්න."),13,Muted)],8,0);
        // A correction cancels the old transfer before posting the replacement.
        // Include the removed fee and actual FX proceeds in the new balances.
        long Baseline(Account account)
        {
            if(correction==null||draft==null)return account.Balance;
            if(account.Id==draft.AccountId)return checked(account.Balance+draft.Amount+draft.Fee);
            if(account.Id!=draft.OtherId||draft.Kind==Kind.Pending)return account.Balance;
            var credit=draft.Kind==Kind.Exchange?Rules.Exchange(draft.Amount,draft.Rate,draft.Received).Received:draft.Amount;
            return checked(account.Balance-credit);
        }
        var key=Guid.NewGuid().ToString();
        if(Dialog(correction==null?Tr("Move money","මුදල් මාරු කරන්න"):Tr("Edit transfer #","මුදල් මාරුව සංස්කරණය කරන්න #")+correction,panel,()=>{
            var s=Selected<Account>(from);var t=Selected<Account>(to);
            if(s.Id==t.Id)throw new ArgumentException("Choose two different accounts.");
            bool fx=s.Currency!=t.Currency,wait=!fx&&pending.IsChecked==true;
            var quantity=Amount(amount);var charge=Amount(fee,true);
            var debit=checked(quantity+charge);
            if(debit>Baseline(s))throw new ArgumentException("The amount plus fees exceeds the source balance.");
            decimal quote=0;
            if(fx&&!decimal.TryParse(rate.Text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out quote))throw new ArgumentException("Enter the exchange rate.");
            long? got=fx&&!string.IsNullOrWhiteSpace(received.Text)?Amount(received):null;
            var proceeds=fx?Rules.Exchange(quantity,quote,got).Received:quantity;
            Kind type=fx?Kind.Exchange:wait?Kind.Pending:t.Physical?Kind.SavingsDeposit:s.Physical?Kind.SavingsWithdrawal:
                Rules.IsBank(s)&&Rules.IsCash(t)?Kind.AtmWithdrawal:Rules.IsCash(s)&&Rules.IsBank(t)?Kind.BankDeposit:Kind.Transfer;
            if(correction!=null&&draft!=null&&s.Id==draft.AccountId&&t.Id==draft.OtherId&&(draft.Kind==Kind.Pending)==wait)
                type=draft.Kind;
            var date=When(day,time);
            if(correction!=null)date=PreserveInstant(date,when);
            var p=new Posting(type,s.Id,quantity,date,t.Id,charge,Category:draft?.Category??"",Description:description.Text,
                Reference:reference.Text,Notes:notes.Text+(items==null?"":Breakdown(items)),Party:draft?.Party??"",Tags:draft?.Tags??"",
                Method:draft?.Method??"",Attachment:path.Text,Rate:quote,Received:got,Key:key,
                Status:wait?"Pending":draft?.Status=="Reconciled"?"Reconciled":"Cleared",Denominations:items){NewReceipt=path.Tag as Receipt};
            var affected=new List<Account>{s,t};
            if(correction!=null)affected.AddRange(list.Where(a=>a.Id==draft!.AccountId||a.Id==draft.OtherId));
            var preview=$"{PlanActivity(type)}  ·  {Stamp(p.Date)}\n";
            foreach(var a in affected.DistinctBy(a=>a.Id))
            {
                var balance=checked(Baseline(a)+(a.Id==s.Id?-debit:a.Id==t.Id&&!wait?proceeds:0));
                preview+=$"\n{label(a)}   {Money(a.Balance,a.Currency)}  →  {Money(balance,a.Currency)}";
            }
            preview+=$"\n\n{Tr("Transfer","මාරුව")}   {Money(quantity,s.Currency)}\n{Tr("Fee","ගාස්තුව")}   {Money(charge,s.Currency)}";
            if(wait)preview+=Tr("\nIn transit until completed","\nසම්පූර්ණ වන තෙක් මාර්ගස්ථව පවතී");
            if(fx)preview+=$"\n{Tr("Rate","විනිමය අනුපාතය")}   {quote}\n{Tr("Exchange difference","විනිමය වෙනස")}   {Money(Rules.Exchange(quantity,quote,got).GainLoss,t.Currency)}";
            if(t.Physical&&Rules.IsBank(s))preview+=Tr("\nConfirm physical cash has been moved.","\nසැබැවින්ම මුදල් මාරු කළ බව තහවුරු කරන්න.");
            VerifyDuplicate(p,correction);
            RequireConsent(preview+"\n\n"+(correction==null?Tr("Confirm transfer?","මුදල් මාරුව තහවුරු කරනවාද?"):
                Tr("Reverse the old entry and post this replacement?","පෙර ගනුදෙනුව ආපසු හරවා මෙම ගනුදෙනුව සටහන් කරන්නද?")));
            if(correction==null)Db.Post(p);
            else Db.Correct(correction.Value,p,"Correction of #"+correction);
        },"Preview transfer",620))Refresh();
    }
}
