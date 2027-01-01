using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoneyFlow.Infrastructure;
using MoneyFlow.Domain;
using MoneyFlow.Application;
using static MoneyFlow.Application.Finance;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    const string DefaultCategories="Food,Groceries,Transport,Rent,Utilities,Health,Education,Shopping,Salary,Sales,Interest,Other";
    void VerifyDuplicate(Posting p,long? ignoreId=null)
    {
        if(Db.History(p.Date.Date,End(p.Date)).Any(j=>j.Id!=ignoreId && !j.Reversed && j.Data.Kind==p.Kind && j.Data.Amount==p.Amount &&
            j.Data.AccountId==p.AccountId&&j.Data.OtherId==p.OtherId))
            RequireConsent("A similar transaction already exists on this date. Continue with another entry?");
    }
    void NewEntry(Kind kind, Account? account=null) => EditTransaction(new(kind,account?.Id??0,0,DateTime.Now));
    void EditTransaction(Posting draft)=>EntryForm(draft);
    static DateTime PreserveInstant(DateTime entered,DateTime prior) =>
        entered.Ticks==prior.Ticks-prior.Ticks%TimeSpan.TicksPerSecond ? prior : entered;
    void EntryForm(Posting draft,long? correction=null,SavedEntry? saved=null,bool editSaved=false)
    {
        if(draft.Kind.IsTransfer()){Transfer(draft:draft,correction:correction);return;}
        var accounts=Accounts(true);
        if(accounts.Count==0){Info("Add an account first."); EditAccount();return;}
        var options=accounts.OrderByDescending(a=>a.ProfileId==ProfileId).ThenByDescending(a=>a.Currency==Currency).ToList();
        var preferred=Db.Get("wallet");
        var current=options.FirstOrDefault(a=>a.Id==draft.AccountId)??options.FirstOrDefault(a=>a.Id.ToString()==preferred&&(ProfileId==null||a.ProfileId==ProfileId)&&a.Currency==Currency);
        if(draft.AccountId!=0 && options.All(x=>x.Id!=draft.AccountId)
            || draft.OtherId is long related && options.All(x=>x.Id!=related)
            || draft.Payments?.Any(pay=>options.All(x=>x.Id!=pay.AccountId))==true)
            throw new ArgumentException("Restore the archived account before using this entry.");
        var account=Pick(options,current);
        var kinds=Enum.GetValues<Kind>().Where(k=>!k.IsTransfer()&&k is not(Kind.Opening or Kind.Reversal)).ToList();
        var kind=Pick(kinds.Select(PlanActivity),PlanActivity(draft.Kind));
        var other=Pick(options,options.Find(a=>a.Id==draft.OtherId));
        var amount=Box(draft.Amount==0?"":Units(draft.Amount));
        var day=Day(draft.Date);var time=Box(draft.Date.ToString("HH:mm:ss"));
        var category=Pick(Array.Empty<string>());var child=Pick(Array.Empty<string>());
        var label=BindCategory(account,category,child,draft.Category);
        var payee=Pick(Db.Contacts(ProfileId).Select(c=>c.Name).Distinct());
        payee.IsEditable=true;payee.SelectedIndex=-1;payee.Text=draft.Party;
        var desc=Box(draft.Description);var notes=Box(draft.Notes);
        payee.LostKeyboardFocus+=(_,_)=>{
            if(string.IsNullOrWhiteSpace(category.Text)&&payee.Text.Trim().Length>0)
                category.Text=Categorizer.Suggest(payee.Text,kinds[kind.SelectedIndex]==Kind.Income);
        };
        var reference=Box(draft.Reference);var path=Box(draft.Attachment);path.Tag=draft.NewReceipt;var method=Box(draft.Method);
        var fee=Box(Units(draft.Fee));
        var tags=Pick(Db.Get("tags").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries));tags.IsEditable=true;tags.SelectedIndex=-1;tags.Text=draft.Tags;
        string[] modes=["Cleared","Reconciled","Draft","Template","Daily","Weekly","Monthly","Yearly"];
        var status=LocalPick(editSaved?modes[2..]:correction!=null?modes[..2]:modes,editSaved?saved!.Frequency:draft.Status);
        var more=Stack(Pair(Field("Method",method),Field("Tags",tags)),Pair(Field("Notes",notes),Field("Reference",reference)));
        if(correction!=null)
            Append(more,[Txt(Tr("Existing receipts follow this edit. Open the journal to replace or delete files.",
                "දැනට ඇති රිසිට්පත් රඳවා ගනී. ඒවා වෙනස් කිරීමට හෝ මැකීමට ගනුදෙනුව විවෘත කරන්න."),13,Muted)],8,0);
        else if(!editSaved)Append(more,[Attachment(path)],8,0);
        var extras=new Expander{Header=Tr("Notes, tags & receipt","සටහන් හා රිසිට්පත"),Content=more};
        var original=Box(draft.OriginalId?.ToString()??"");
        var refund=Field("Original expense number • see Transactions",original);
        var peer=Pair(Field("Related loan, receivable or credit card",other),Field(Tr("Separate fee","ගාස්තු"),fee));
        var splits=Stack();var parts=new List<(TextBox Name,TextBox Value)>();var sources=new List<(ComboBox Source,TextBox Value)>();
        var charges=Stack();var funding=Stack();
        void AddPart(CategoryPart? part=null)
        {
            var input=Box(part?.Category??"");var cost=Box(part==null?"":Units(part.Amount));parts.Add((input,cost));
            Append(charges,[Pair(input,cost)],6,0);
        }
        void AddPayment(Allocation? pay=null)
        {
            var input=Pick(options,pay==null?account.SelectedItem:options.Find(x=>x.Id==pay.AccountId));var cost=Box(pay==null?"":Units(pay.Amount));
            sources.Add((input,cost));Append(funding,[Pair(input,cost)],6,0);
        }
        if(draft.Categories!=null)foreach(var c in draft.Categories)AddPart(c);else{AddPart();AddPart();}
        if(draft.Payments!=null)foreach(var p in draft.Payments)AddPayment(p);else AddPayment();
        Append(splits,[Apart(Heading(Local("Categories & amounts")),Btn("＋  Category",()=>AddPart())),charges,
            Apart(Heading(Local("Funding accounts & amounts")),Btn("＋  Payment",()=>AddPayment())),funding],8,0);
        var info=Txt("",13,Muted);
        bool paired=false;
        void Update()
        {
            var k=kinds[kind.SelectedIndex];
            bool match(Account a)=>k switch{
                Kind.LoanGiven or Kind.PrincipalReceived or Kind.Reimbursement or Kind.Advance=>a.Kind==AccountKind.Receivable,
                Kind.LoanReceived or Kind.PrincipalPaid=>Rules.IsDebt(a),
                Kind.CardSettlement=>a.Kind==AccountKind.CreditCard,_=>false};
            paired=k is Kind.LoanGiven or Kind.PrincipalReceived or Kind.Reimbursement or Kind.Advance or Kind.LoanReceived or Kind.PrincipalPaid or Kind.CardSettlement;
            peer.Visibility=paired?Visibility.Visible:Visibility.Collapsed;
            if(paired){other.ItemsSource=options.Where(match).ToList();other.SelectedItem=options.Find(a=>a.Id==draft.OtherId&&match(a));if(other.SelectedIndex<0&&other.Items.Count>0)other.SelectedIndex=0;}
            refund.Visibility=k==Kind.Refund?Visibility.Visible:Visibility.Collapsed;
            splits.Visibility=k==Kind.Split?Visibility.Visible:Visibility.Collapsed;
            info.Text=paired?"Select the cash account above. Create the corresponding debt or receivable in Accounts first.":k switch{
                Kind.Adjustment or Kind.Valuation=>"Enter a signed change and a reason, not the new balance.",
                Kind.Split=>"Both sets must equal the total. Include the primary account under funding.",_=>""};
            info.Text=Local(info.Text);
            info.Visibility=info.Text==""?Visibility.Collapsed:Visibility.Visible;
        }
        Update();kind.SelectionChanged+=(_,_)=>Update();
        var form=Stack(Pair(Field(Tr("Type","වර්ගය"),kind),Field(Tr("Account","ගිණුම"),account)),info,peer,refund,
            Field(Tr("Amount","මුදල"),amount),Pair(Field(Tr("Category","කාණ්ඩය"),category),Field(Tr("Subcategory","උපකාණ්ඩය"),child)),splits,
            Pair(Field(Tr("Date","දිනය"),day),Field("Time • 24h",time)),Field(Tr("Description","විස්තරය"),desc),
            Pair(Field("Payer or payee",payee),Field("Status / save as",status)),extras);
        var key=Guid.NewGuid().ToString();
        var title=editSaved?Tr("Edit saved entry","සුරැකි සටහන සංස්කරණය කරන්න"):
            correction==null?Tr("Record transaction","ගනුදෙනුව සටහන් කරන්න"):Tr("Edit transaction #","ගනුදෙනුව සංස්කරණය කරන්න #")+correction;
        if(Dialog(title,form,()=>{
            var k=kinds[kind.SelectedIndex];var a=Selected<Account>(account);
            var mode=Selected<string>(status);
            bool unposted=mode is not ("Cleared" or "Reconciled");
            var date=When(day,time,unposted);
            if(correction!=null||saved!=null)date=PreserveInstant(date,draft.Date);
            var p=new Posting(k,a.Id,Amount(amount,false,k is Kind.Adjustment or Kind.Valuation),date,paired?Selected<Account>(other).Id:null,
                Fee:paired?Amount(fee,true):0,
                Category:label(),Description:desc.Text,Reference:reference.Text,Notes:notes.Text,Party:payee.Text,Tags:tags.Text,
                Method:method.Text,Attachment:path.Text,OriginalId:k==Kind.Refund&&long.TryParse(original.Text,out long originalId)?originalId:null,
                Payments:k==Kind.Split?sources.Where(s=>s.Value.Text!="").Select(s=>new Allocation(Selected<Account>(s.Source).Id,Amount(s.Value))).ToArray():null,
                Categories:k==Kind.Split?parts.Where(s=>s.Value.Text!="").Select(s=>new CategoryPart(Required(s.Name,"a category"),Amount(s.Value))).ToArray():null,
                Key:key,Status:mode=="Reconciled"?"Reconciled":"Cleared"){NewReceipt=path.Tag as Receipt};
            if(unposted)
            {
                if(p.NewReceipt!=null)throw new ArgumentException(Tr("Clear the attachment before saving a draft or schedule. Attach it when posting.","කෙටුම්පතක් හෝ කාලසටහනක් සුරැකීමට පෙර ඇමුණුම ඉවත් කරන්න. ගනුදෙනුව සටහන් කරන විට එය එක් කරන්න."));
                Db.SaveEntry(mode,p,!editSaved&&saved?.Frequency=="Template"?null:saved);return;
            }
            VerifyDuplicate(p,correction);
            var profiles=Db.Profiles().ToDictionary(x=>x.Id,x=>x.Name);
            string Label(Account x)=>x.Name+" · "+profiles[x.ProfileId];
            var details=$"{PlanActivity(k)}   ·   {Stamp(p.Date)}\n{Label(a)}   {Money(p.Amount,a.Currency)}\n{p.Category}   {p.Description}";
            if(paired)details+="\n"+Tr("Related account","අදාළ ගිණුම")+"   "+Label(Selected<Account>(other));
            if(p.Fee>0)details+="\n"+Tr("Fee","ගාස්තුව")+"   "+Money(p.Fee,a.Currency);
            if(k==Kind.Split)details+="\n"+string.Join("\n",p.Categories!.Select(x=>x.Category+"   "+Money(x.Amount,a.Currency)).Concat(p.Payments!.Select(x=>Label(accounts.Single(t=>t.Id==x.AccountId))+"   "+Money(x.Amount,a.Currency))));
            RequireConsent(details+"\n\n"+(correction==null?Tr("Post to the ledger?","මෙම ගනුදෙනුව සටහන් කරන්නද?"):Tr("Reverse the old entry and post this replacement?","පෙර ගනුදෙනුව ආපසු හරවා මෙම ගනුදෙනුව සටහන් කරන්නද?")));
            if(correction!=null)Db.Correct(correction.Value,p,"Correction of #"+correction);
            else if(saved!=null&&saved.Frequency!="Template")Db.PostScheduled(saved,p);
            else Db.Post(p);
        },editSaved?"Save":"Review / save",600)) Refresh();
    }
    string searchText="",typeFilter="All types",sortOrder="Newest";
    int listPage;
    void Transactions(bool transfers,PeriodSnapshot data)
    {
        var all=data.Accounts.ToDictionary(a=>a.Id);
        var history=data.History.Where(vm.Scope.Matches).Where(j=>!transfers||j.Data.Kind.IsTransfer()).ToList();
        var deleted=Db.DeletedEntryIds();
        var linked=Db.LinkedJournals();
        var showDeleted=Check(Tr("Show deleted entries and their offsets","මකා දැමූ ගනුදෙනු හා ඒවායේ ප්‍රතිසටහන් පෙන්වන්න"),false);
        var search=Box(searchText);search.ToolTip=Tr("Search payees, notes, categories, accounts, references and tags","ගෙවීම් ලබන්නා, සටහන්, කාණ්ඩ, ගිණුම්, යොමු සහ ටැග් සොයන්න");
        var types=LocalPick(new[]{"All types"}.Concat(history.Select(j=>PlanActivity(j.Data.Kind)).Distinct()).ToArray(),typeFilter);
        var sort=LocalPick(new[]{"Newest","Oldest","Largest"},sortOrder);
        Add(Filters(Btn("Import",ImportStatement),Btn(transfers?Tr("＋  Transfer","＋  මුදල් මාරු"):Tr("＋  Transaction","＋  ගනුදෙනුව"),()=>{if(transfers)Transfer();else NewEntry(Kind.Expense);},true)));
        if(!transfers)
        {
            var saved=Db.Library().Where(x=>all.TryGetValue(x.Data.AccountId,out var a)&&vm.Scope.Contains(a)).ToList();
            if(saved.Count>0)
            {
                var panel=Stack();
                foreach(var s in saved)
                {
                    var d=s.Data;
                    var line=$"{Local(s.Frequency)}  ·  {DateLabel(d.Date)}  ·  {PlanActivity(d.Kind)}   {Money(d.Amount)}  {d.Description}";
                    Append(panel,[Apart(Txt(line),
                        Row(Btn("Review",()=>EntryForm(d with{Date=s.Frequency=="Template"?DateTime.Now:d.Date},saved:s)),
                            Btn("Edit",()=>EntryForm(d,saved:s,editSaved:true)),Btn(Tr("Delete","මකන්න"),()=>{
                            if(Confirm(line+"\n"+Local("Remove this unposted item?"))){Db.DeleteSavedEntry(s);Refresh();}
                        })))],8,0);
                }
                Add(new Expander{Header=Tr("Drafts, templates & scheduled entries","කෙටුම්පත්, ආකෘති සහ නියමිත ගනුදෙනු")+$"   ({saved.Count})",Content=panel});
            }
        }
        RecoveryList(transfers);
        if(history.Any(j=>deleted.Contains(j.Id))) Add(showDeleted);
        var area=Stack();
        void Filter()
        {
            searchText=search.Text;typeFilter=types.SelectedItem?.ToString()??"All types";sortOrder=sort.SelectedItem?.ToString()??"Newest";
            area.Children.Clear();
            var rows=history.Where(j=>showDeleted.IsChecked==true||!deleted.Contains(j.Id))
                .Where(j=>typeFilter=="All types"||PlanActivity(j.Data.Kind)==typeFilter).Where(j=>{
                var p=j.Data;
                var hay=$"{j.Id} {p.Description} {p.Party} {p.Category} {p.Reference} {p.Tags} {p.Notes} {p.Method} {p.Status} {string.Join(' ',j.Entries.Select(e=>e.Category+" "+(e.AccountId is long id?all[id].Name:"")))}";
                return hay.Contains(searchText,StringComparison.CurrentCultureIgnoreCase);
            }).ToList();
            if(sortOrder=="Oldest")rows.Reverse();if(sortOrder=="Largest")rows=rows.OrderByDescending(j=>Math.Abs(vm.Scope.RegisterValue(j).Amount)).ToList();
            listPage=Math.Clamp(listPage,0,Math.Max(0,(rows.Count-1)/40));
            if(rows.Count==0)area.Children.Add(Empty("No matching entries","Try a different period, type or account filter."));
            else
            {
                var block=Stack();
                foreach(var j in rows.Skip(listPage*40).Take(40))Append(block,[JournalRow(j,all,linked)],5,0);
                if(rows.Count>40)Append(block,[Apart(Txt(Tr("Page","පිටුව")+$" {listPage+1} / {(rows.Count+39)/40}"),Row(Btn("Previous",()=>{listPage--;Filter();}),Btn("Next",()=>{listPage++;Filter();})))],12,0);
                area.Children.Add(Card(block));
            }
        }
        search.TextChanged+=(_,_)=>{listPage=0;Safe(Filter);};sort.SelectionChanged+=(_,_)=>Safe(Filter);types.SelectionChanged+=(_,_)=>Safe(Filter);
        showDeleted.Click+=(_,_)=>{listPage=0;Safe(Filter);};
        Filter();
        Add(Columns([1,0,0],Field(Tr("Search transactions","ගනුදෙනු සොයන්න"),search),Field("Type",types),Field("Order",sort)),area);
    }
    FrameworkElement JournalRow(Journal j,Dictionary<long,Account> all,HashSet<long>? linked=null)
    {
        var p=j.Data;var account=all[p.AccountId];
        var primary=string.IsNullOrWhiteSpace(p.Description)?(string.IsNullOrWhiteSpace(p.Party)?PlanActivity(p.Kind):p.Party):p.Description;
        var target=p.OtherId is long id&&all.ContainsKey(id)?" → "+all[id].Name:"";
        var info=$"#{j.Id}  ·  {DateLabel(p.Date)}  ·  {account.Name}{target}  ·  "+(j.Reversed?Local("Reversed"):j.Completed?Local("Completed"):p.Kind==Kind.Pending?Local("Pending"):p.Category==""?PlanActivity(p.Kind):p.Category);
        var (change,neutral)=vm.Scope.RegisterValue(j);
        var color=neutral?Muted:change>0?Good:Bad;
        var glyph=new Border{CornerRadius=new CornerRadius(10),Width=36,Height=36,Background=Ground,Child=Icon(neutral?"\uE8AB":change>0?"\uE74B":"\uE74A",15,color)};
        var details=Stack(Txt(primary,14,Ink,FontWeights.SemiBold),Txt(info,12,Muted));((FrameworkElement)details.Children[0]).Margin=new Thickness(0,0,0,3);
        var b=Btn("",()=>JournalDetail(j,all));b.Padding=new Thickness(3,6,3,6);b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.BorderBrush=Brushes.Transparent;
        b.Content=Columns([0,1,0],glyph,details,Txt((neutral||Private?"":change>0?"+ ":"− ")+Money(Math.Abs(change),Currency),14,neutral?Ink:color,FontWeights.SemiBold));
        var menu=new ContextMenu();var detail=new MenuItem{Header=Tr("View journal & actions","ගනුදෙනුව හා ක්‍රියා බලන්න")};detail.Click+=(_,_)=>Safe(()=>JournalDetail(j,all));menu.Items.Add(detail);b.ContextMenu=menu;
        if(!j.Reversed&&!j.Completed&&Ledger.CanRemove(p)&&linked?.Contains(j.Id)==false)
        {
            var editCaption=Tr("Edit transaction","ගනුදෙනුව සංස්කරණය කරන්න")+" #"+j.Id;
            var edit=new MenuItem{Header=editCaption};
            edit.Click+=(_,_)=>Safe(()=>EntryForm(p,j.Id));
            menu.Items.Add(edit);
            var caption=Tr("Delete transaction","ගනුදෙනුව මකන්න")+" #"+j.Id;
            var remove=new MenuItem{Header=caption};
            remove.Click+=(_,_)=>Safe(()=>RemoveEntry(j));
            menu.Items.Add(remove);
            if(vm.Page is "Transactions" or "Transfers")
            {
                var trash=GlyphButton("\uE74D",caption,()=>RemoveEntry(j));
                trash.Foreground=Bad;
                return Columns([1,0],b,Row(GlyphButton("\uE70F",editCaption,()=>EntryForm(p,j.Id)),trash));
            }
        }
        return b;
    }
    void JournalDetail(Journal j,Dictionary<long,Account> all)
    {
        var p=j.Data;
        // Legacy external references stay descriptive. Embedded files are listed
        // separately from the immutable name saved at the time of posting.
        var external=p.Attachment.IndexOfAny(['/', '\\', ':'])>=0?p.Attachment:"";
        var list=Stack(Heading(PlanActivity(p.Kind)+"   ·   "+Stamp(p.Date)),Txt(string.Join("   ·   ",new[]{Local(p.Status),p.Description,p.Party,p.Notes,p.Reference,p.Method,p.Tags,external}.Where(s=>s!="")),13,Muted));
        var label=ProfileLabels();
        foreach(var line in j.Entries)
            Append(list,[Apart(Txt((line.AccountId is long id?label(all[id]):Local(line.Bucket))+"   "+line.Category),Txt(Money(line.Amount,line.Currency),14,line.Amount>0?Good:Ink))],8,0);
        if(p.Kind==Kind.Exchange)
        {
            var residual=Rules.Exchange(p.Amount,p.Rate,p.Received).Rounding;
            Append(list,[Txt(Tr($"Exchange rate   {p.Rate}   ·   Rounding residual   {residual} minor units",
                $"විනිමය අනුපාතය   {p.Rate}   ·   වටකිරීමේ ඉතිරිය සුළු ඒකක {residual}"))],8,0);
        }
        ShowAttachments(list,j.Id);
        var actions=Row(); Action? next=null;
        void Act(string title,Action action)=>Append(actions,[Btn(title,()=>{next=action;Host.Close();})],0,7);
        if(!j.Reversed&&p.Kind is not (Kind.Completion or Kind.Reversal))
        {
            if(p.Kind==Kind.Pending&&!j.Completed)Act("Complete",()=>{if(Confirm("Release the in-transit funds to their destination?")){Db.Complete(j.Id,DateTime.Now);Refresh();}});
            if(p.Kind is Kind.Expense or Kind.CardPurchase or Kind.Split)Act("Refund",()=>EditTransaction(new(Kind.Refund,p.AccountId,p.Amount,DateTime.Now,OriginalId:j.Id)));
            if(!j.Completed&&Ledger.CanRemove(p)&&!Db.LinkedJournals().Contains(j.Id))
            {
                Act("Edit",()=>EntryForm(p,j.Id));
                Act(Tr("Delete transaction","ගනුදෙනුව මකන්න"),()=>RemoveEntry(j));
            }
            Act("Reverse",()=>{
                var reason=Box();var day=Day();
                if(Dialog(Local("Reverse")+$" #{j.Id}",Stack(Field("Reason",reason),Field("Effective date",day)),()=>{
                    var date=day.SelectedDate??throw new ArgumentException("Select a date.");if(date>DateTime.Today)throw new ArgumentException("Choose today or earlier.");
                    Db.Reverse(j.Id,date==DateTime.Today?DateTime.Now:date.AddDays(1).AddTicks(-1),Required(reason,"a reason"));
                },"Confirm reversal"))Refresh();
            });
        }
        if(p.Kind is not(Kind.Opening or Kind.Completion or Kind.Reversal or Kind.Refund))
            Act("Duplicate",()=>EditTransaction(p with{Date=DateTime.Now,Key=null,Plan="",Reference="",Attachment=""}));
        Append(list,[RuleLine(),actions],15,0);
        Dialog(Local("Journal")+$" #{j.Id}",list,width:650);
        next?.Invoke();
    }
}
