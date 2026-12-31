using System.Windows;
using System.Windows.Controls;
using MoneyFlow.Domain;
using MoneyFlow.Application;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    void Settings()
    {
        var lang=Pick(new[]{"English","සිංහල"},Db.Get("language","English"));
        var theme=Pick(new[]{"System","Light","Dark"},Db.Get("theme","System"));
        var accent=Box(Db.Get("accent","#08735F"));
        var code=Pick(Currencies.Append(Db.Get("currency","LKR")).Distinct(),Db.Get("currency","LKR"));code.IsEditable=true;
        var format=Pick(new[]{"Rs.","LKR"},Db.Get("format","Rs."));
        var dates=Pick(new[]{"dd MMM yyyy","yyyy-MM-dd","dd/MM/yyyy","MM/dd/yyyy"},vm.DateFormat);
        var time=Pick(new[]{"24","12"},Db.Get("clock","24"));
        var week=Pick(new[]{"Monday","Sunday"},Db.Get("week","Monday"));
        var year=Pick(Enumerable.Range(1,12).Select(i=>i.ToString()),Db.Get("year","1"));
        var profile=Pick(new object[]{"All profiles"}.Concat(Db.Profiles()),Db.Profiles().FirstOrDefault(p=>p.Id.ToString()==Db.Get("profile")));
        var wallet=Pick(new object[]{"Automatic"}.Concat(Accounts(true)),Accounts(true).FirstOrDefault(a=>a.Id.ToString()==Db.Get("wallet")));
        var categories=Box(Db.Get("categories."+ProfileId,Db.Get("categories",DefaultCategories)));var tags=Box(Db.Get("tags"));
        var notes=Box(Db.Get("notes",NotesDefault));var coins=Box(Db.Get("coins",CoinsDefault));var presets=Box(Db.Get("presets",PresetsDefault));
        var notify=Check(Tr("Windows reminders while open","යෙදුම විවෘතව ඇති විට දැනුම්දීම්"),Db.Get("notify","1")=="1");
        var privacy=Check(Tr("Hide balances on startup","ආරම්භයේදී ශේෂ සඟවන්න"),Db.Get("private")=="1");
        var review=Pick(new[]{"1","7","14","30","90"},Db.Get("reviewDays","30"));
        var backup=Pick(new[]{"1","3","7","14","30"},Db.Get("backupDays","7"));
        void Save()
        {
            ValidateColor(accent.Text);
            foreach(var x in new[]{notes,coins,presets}) _=Values(x.Text.Replace("!","")).ToList();
            var curr=code.Text.Trim().ToUpperInvariant();
            if(curr.Length!=3||!curr.All(char.IsAsciiLetterUpper))throw new ArgumentException("Use a three-letter currency code.");
            foreach(var (key,value) in new Dictionary<string,string>
            {
                ["language"]=lang.Text,["theme"]=theme.Text,["accent"]=accent.Text,["currency"]=curr,["format"]=format.Text,
                ["date"]=dates.Text,["clock"]=time.Text,["week"]=week.Text,["year"]=year.Text,
                ["profile"]=(profile.SelectedItem as Profile)?.Id.ToString()??"",["wallet"]=(wallet.SelectedItem as Account)?.Id.ToString()??"",
                [ProfileId==null?"categories":"categories."+ProfileId]=categories.Text,["tags"]=tags.Text,
                ["notes"]=notes.Text,["coins"]=coins.Text,["presets"]=presets.Text,["private"]=privacy.IsChecked==true?"1":"0",
                ["notify"]=notify.IsChecked==true?"1":"0",["reviewDays"]=review.Text,["backupDays"]=backup.Text
            }) Db.Set(key,value);
            vm.Load();ApplyTheme();Refresh();
        }
        Add(Apart(Heading(Tr("Preferences","මනාප")),Btn(Tr("Save changes","වෙනස්කම් සුරකින්න"),Save,true)),
            Card(Stack(Heading(Tr("Appearance","පෙනුම")),Columns([1,1,1],Field("Language",lang),Field("Theme",theme),Field("Accent • #RRGGBB",accent)),
                Row(privacy,Btn("Dashboard cards",PickCards),Btn("App lock & backups",()=>Go("Backup"))))),
            Card(Stack(Heading(Tr("Defaults","පෙරනිමි")),Pair(Field("Profile",profile),Field("Wallet",wallet)),
                Columns([1,1,1],Field("Currency",code),Field("Rupee prefix",format),Field("Fiscal start month",year)),
                Columns([1,1,1],Field("Date format",dates),Field("Hour format",time),Field("Week starts",week)),
                Pair(Field("Categories for current profile • comma separated",categories),Field("Tags • comma separated",tags)))),
            Card(Stack(Heading(Tr("Cash & savings","මුදල් සහ ඉතුරුම්")),Txt("Use spaces between values. Prefix a value with ! to disable it.",13,Muted),
                Pair(Field("Banknotes",notes),Field("Coins",coins)),Field("Quick deposit amounts",presets))),
            Card(Stack(Heading("Notifications"),notify,Pair(Field("Reconcile every (days)",review),Field("Backup reminder (days)",backup)))),
            Apart(Txt("MoneyFlow   ·   v1.0.0   ·   Local workspace",13,Muted),Row(Btn("Check integrity",()=>{UtilityWork("Checking ledger…",()=>{Db.Verify();return true;});Info("Database and ledger checks passed.");}),Btn(Tr("Save changes","සුරකින්න"),Save,true))));
    }
}
