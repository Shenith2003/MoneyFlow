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
        var theme=LocalPick(new[]{"System","Light","Dark"},Db.Get("theme","System"));
        var accent=Box(Db.Get("accent","#08735F"));
        var code=Pick(Currencies.Append(Db.Get("currency","LKR")).Distinct(),Db.Get("currency","LKR"));code.IsEditable=true;
        var format=Pick(new[]{"Rs.","LKR"},Db.Get("format","Rs."));
        var dates=Pick(new[]{"dd MMM yyyy","yyyy-MM-dd","dd/MM/yyyy","MM/dd/yyyy"},vm.DateFormat);
        var time=Pick(new[]{"24","12"},Db.Get("clock","24"));
        var week=LocalPick(new[]{"Monday","Sunday"},Db.Get("week","Monday"));
        var year=Pick(Enumerable.Range(1,12).Select(i=>i.ToString()),Db.Get("year","1"));
        var profile=Pick(new object[]{Tr("All profiles","සියලු පැතිකඩ")}.Concat(Db.Profiles()),Db.Profiles().FirstOrDefault(p=>p.Id.ToString()==Db.Get("profile")));
        var wallet=Pick(new object[]{Tr("Automatic","ස්වයංක්‍රීය")}.Concat(Accounts(true)),Accounts(true).FirstOrDefault(a=>a.Id.ToString()==Db.Get("wallet")));
        var profiles=Db.Profiles();
        var categoryOwner=Pick(profiles,profiles.FirstOrDefault(p=>p.Id==ProfileId));
        var categories=Box(Db.Get("categories."+ProfileId,Db.Get("categories",DefaultCategories)));var tags=Box(Db.Get("tags"));
        var notes=Box(Db.Get("notes",NotesDefault));var coins=Box(Db.Get("coins",CoinsDefault));var presets=Box(Db.Get("presets",PresetsDefault));
        var notify=Check(Tr("Windows reminders while open","යෙදුම විවෘතව ඇති විට දැනුම්දීම්"),Db.Get("notify","1")=="1");
        var privacy=Check(Tr("Hide balances on startup","ආරම්භයේදී ශේෂ සඟවන්න"),Db.Get("private")=="1");
        var review=Pick(new[]{"1","7","14","30","90"},Db.Get("reviewDays","30"));
        var updates=Check(Tr("Check GitHub on startup","ආරම්භයේදී GitHub පරීක්ෂා කරන්න"),UpdateChecksEnabled);
        updates.IsEnabled=!demo;
        var checkNow=Btn(Tr("Check for updates","යාවත්කාලීන බලන්න"),()=>CheckUpdates(startup:false));
        checkNow.IsEnabled=!demo;
        var backup=Pick(new[]{"1","3","7","14","30"},Db.Get("backupDays","7"));
        void Save()
        {
            ValidateColor(accent.Text);
            foreach(var x in new[]{notes,coins,presets}) _=Values(x.Text.Replace("!","")).ToList();
            var curr=code.Text.Trim().ToUpperInvariant();
            if(curr.Length!=3||!curr.All(char.IsAsciiLetterUpper))throw new ArgumentException("Use a three-letter currency code.");
            Db.SetMany(new Dictionary<string,string>
            {
                ["language"]=lang.Text,["theme"]=(string)theme.SelectedItem,["accent"]=accent.Text,["currency"]=curr,["format"]=format.Text,
                ["date"]=dates.Text,["clock"]=time.Text,["week"]=(string)week.SelectedItem,["year"]=year.Text,
                ["profile"]=(profile.SelectedItem as Profile)?.Id.ToString()??"",["wallet"]=(wallet.SelectedItem as Account)?.Id.ToString()??"",
                [ProfileId==null?"categories":"categories."+ProfileId]=categories.Text,["tags"]=tags.Text,
                ["notes"]=notes.Text,["coins"]=coins.Text,["presets"]=presets.Text,["private"]=privacy.IsChecked==true?"1":"0",
                ["notify"]=notify.IsChecked==true?"1":"0",["reviewDays"]=review.Text,["backupDays"]=backup.Text,
                ["checkUpdates"]=updates.IsChecked==true?"1":"0"
            });
            vm.Load();ApplyTheme();Refresh();
        }
        CloudPanel();
        Add(Apart(Heading(Tr("Preferences","මනාප")),Btn(Tr("Save changes","වෙනස්කම් සුරකින්න"),Save,true)),
            Card(Stack(Heading(Tr("Appearance","පෙනුම")),Columns([1,1,1],Field("Language",lang),Field("Theme",theme),Field("Accent • #RRGGBB",accent)),
                Row(privacy,Btn("Dashboard cards",PickCards),Btn("App lock & backups",()=>Go("Backup"))))),
            Card(Stack(Heading(Tr("Defaults","පෙරනිමි")),Pair(Field("Profile",profile),Field("Wallet",wallet)),
                Columns([1,1,1],Field("Currency",code),Field("Rupee prefix",format),Field("Fiscal start month",year)),
                Columns([1,1,1],Field("Date format",dates),Field("Hour format",time),Field("Week starts",week)),
                Pair(Field("Categories for current profile • comma separated",categories),Field("Tags • comma separated",tags)),
                Apart(Field(Tr("Subcategory profile","උපකාණ්ඩ සඳහා පැතිකඩ"),categoryOwner),Btn(Tr("Manage subcategories","උපකාණ්ඩ සංස්කරණය"),()=>ManageCategories(Selected<Profile>(categoryOwner).Id))))),
            Card(Stack(Heading(Tr("Cash & savings","මුදල් සහ ඉතුරුම්")),Txt(Tr("Use spaces between values. Prefix a value with ! to disable it.","අගයන් අතර ඉඩ තබන්න. අක්‍රිය කිරීමට අගය ඉදිරියෙන් ! යොදන්න."),13,Muted),
                Pair(Field("Banknotes",notes),Field("Coins",coins)),Field("Quick deposit amounts",presets))),
            Card(Stack(Heading(Tr("Notifications","දැනුම්දීම්")),notify,Pair(Field("Reconcile every (days)",review),Field("Backup reminder (days)",backup)))),
            Card(Stack(Heading(Tr("Software updates","මෘදුකාංග යාවත්කාලීන")),Apart(updates,checkNow),
                Txt(Tr("The updater requests only public release files. Updates require your approval and a verified backup.",
                    "යාවත්කාලීනයට නිකුතු ගොනු පමණක් ඉල්ලයි. ස්ථාපනයට ඔබේ අනුමැතිය හා තහවුරු කළ උපස්ථයක් අවශ්‍යයි."),13,Muted))),
            Card(Stack(Heading(Tr("Manage data","දත්ත කළමනාකරණය")),
                Txt(Tr("Edit or delete one profile in Profiles. Clearing all data removes every profile and returns you to setup.",
                    "පැතිකඩක් සංස්කරණයට හෝ මැකීමට පැතිකඩ වෙත යන්න. සියලු දත්ත මැකූ විට සෑම පැතිකඩක්ම ඉවත් වී මුල් තිරය දිස්වේ."),13,Muted),
                Row(Btn(Local("Profiles"),()=>Go("Profiles")), Btn(Tr("Back up now","දැන් උපස්ථ කරන්න"),()=>{if(cloud==null)ConfigureBackups(false);else DriveBackup();}),
                    RemovalButton(Tr("Clear all data","සියලු දත්ත මකන්න"),()=>ReviewClear(null))))),
            Apart(Txt("MoneyFlow   ·   v"+typeof(MainWindow).Assembly.GetName().Version?.ToString(3)+"   ·   "+(cloud==null?Tr("Local workspace","දේශීය දත්ත"):"Google Drive"),13,Muted),Row(Btn("Check integrity",()=>{UtilityWork("Checking ledger…",()=>{Db.Verify();return true;});Info("Database and ledger checks passed.");}),Btn(Tr("Save changes","සුරකින්න"),Save,true))));
    }
}
