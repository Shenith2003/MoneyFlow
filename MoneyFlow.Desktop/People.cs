using System.Windows.Controls;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using static MoneyFlow.Application.Finance;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    void ShareAccount()
    {
        var profiles=Db.Profiles();
        var assets=Accounts().Where(a=>a.Liquid&&a.Currency==Currency).ToList();
        if(profiles.Count<2 || assets.Count==0){Info("Create a second profile and at least one active cash or bank account first.");return;}
        var choice=Pick(assets);
        var lines=Stack();
        var fields=new Dictionary<long,TextBox>();
        void Reload()
        {
            var a=Selected<Account>(choice);
            fields.Clear();lines.Children.Clear();
            var shares=Db.Shares(a.Id);
            foreach(var p in profiles.Where(p=>p.Id!=a.ProfileId))
            {
                var pct=Box(Units(shares.GetValueOrDefault(p.Id)));
                Append(lines,[Field(p.Name+"   %",pct)],10,0);fields[p.Id]=pct;
            }
            Append(lines,[Txt(profiles.Single(p=>p.Id==a.ProfileId).Name+Tr(" keeps the remainder and any fraction of a cent."," වෙත ඉතිරි මුදල සහ ශතයකට අඩු කොටස් හිමි වේ."),13,Muted)],10,0);
        }
        choice.SelectionChanged+=(_,_)=>Reload();Reload();
        if(Dialog(Tr("Allocate a shared balance","හවුල් ශේෂය බෙදන්න"),Stack(
            Txt(Local("Affects the allocation report from now on. This leaves the account’s ledger, spending and income with its owner."),14,Muted),
            Field("Account",choice),lines),()=>{
            var shares=fields.ToDictionary(k=>k.Key,k=>(int)Amount(k.Value,true));
            Db.SetShares(Selected<Account>(choice).Id,shares);
        })) Refresh();
    }
    void People()
    {
        var profiles=Db.Profiles();var directory=profiles.ToDictionary(x=>x.Id,x=>x.Name);
        void Edit(Contact? c)
        {
            var profile=Pick(profiles,profiles.FirstOrDefault(p=>p.Id==(c?.ProfileId??ProfileId)));profile.IsEnabled=c==null;
            var role=LocalPick(new[]{"Customer","Supplier","Personal","Other"},c?.Role);
            var name=Box(c?.Name??"");var details=Box(c?.Details??"");
            if(Dialog(Tr("Contact","සම්බන්ධතාවය"),Stack(Pair(Field("Profile",profile),Field("Role",role)),Field("Name",name),Field("Phone, email or notes",details)),
                ()=>Db.SaveContact(new(Selected<Profile>(profile).Id,Required(name,"a name"),Selected<string>(role),details.Text,c?.Id??0))))Refresh();
        }
        var contactList=Stack(Apart(Heading(Tr("Contacts","සම්බන්ධතා")),Btn("＋  Contact",()=>Edit(null))));
        var debts = Db.DebtGroups(ProfileId,Currency).Where(g => g.Person != null).ToDictionary(g => g.Person!.Id);
        foreach(var c in Db.Contacts(ProfileId))
        {
            var details = Stack(Apart(Txt($"{directory[c.ProfileId]}   ·   {Local(c.Role)}   ·   {(Private?"••••••":c.Name)}   {(Private?"":c.Details)}"),
                Row(Btn("Edit",()=>Edit(c)),Btn(Tr("＋  Loan","＋  ණයක්"),()=>NewLoanFor(c)))));
            if (debts.TryGetValue(c.Id,out var group))
                Append(details,[DebtTotals(group)],8,0);
            Append(contactList,[RuleLine(),details],12,0);
        }
        var rows=Db.Allocations(To).Where(x=>x.Account.Currency==Currency&&(ProfileId==null||x.ProfileId==ProfileId)
            && (vm.AccountId==null||x.Account.Id==vm.AccountId)&&x.BasisPoints!=10000)
            .Select(x=>new[]{x.Account.Name,directory[x.Account.ProfileId],directory[x.ProfileId],Private?"••••••":Units(x.BasisPoints)+"%",Money(x.Amount)});
        Add(Card(Stack(Apart(Heading(Tr("Shared balances","හවුල් ශේෂ")),Btn("Allocate balance",ShareAccount)),
            ReportTable(Tr("Allocation as of ","ශේෂ බෙදීම • ")+DateLabel(To),["Account","Owner","Profile","Share","Amount"],rows))),Card(contactList));
    }
}
