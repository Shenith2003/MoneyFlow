using System.Windows.Controls;
using MoneyFlow.Domain;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    Button RemovalButton(string caption,Action action)
    {
        var button=Btn(caption,action);
        button.Foreground=Bad;
        return button;
    }

    void EditProfile(Profile? profile)
    {
        var name=Box(profile?.Name??"");
        var business=Check(Tr("Business profile","ව්‍යාපාරික පැතිකඩ"),profile?.Business??true);
        if(Dialog(profile==null?Local("New profile"):Tr("Edit profile","පැතිකඩ සංස්කරණය"),
            Stack(Field(Tr("Profile name","පැතිකඩ නාමය"),name),business),()=>{
                var text=Required(name,"a profile name");
                if(profile==null)
                {
                    vm.ProfileId=Db.CreateProfile(text,business.IsChecked==true);
                    vm.AccountId=null;
                }
                else Db.UpdateProfile(profile,text,business.IsChecked==true);
            }))Refresh();
    }

    void ReviewClear(Profile? profile)
    {
        if(locked || busy || autoRunning || restoring)
        {
            Info(Tr("Wait for the current operation to finish.","දැන් සිදුවන කාර්යය අවසන් වන තෙක් රැඳී සිටින්න."));
            return;
        }
        restoring=true;
        try
        {
            bool all=profile==null;
            var review=profile==null?Db.ReviewWorkspaceReset():Db.ReviewProfileDeletion(profile);
            var title=all?Tr("Clear all data","සියලු දත්ත මකන්න"):Tr("Delete profile","පැතිකඩ මකන්න");
            var phrase=all?"CLEAR ALL":"DELETE";
            var input=Box();
            var content=Stack(
                Txt(profile==null
                    ?Tr($"This will permanently clear all {review.Profiles} profiles, including their history and workspace settings.",
                        $"පැතිකඩ {review.Profiles}ම, ඒවායේ ඉතිහාසය සහ වැඩබිම් සැකසුම් ස්ථිරවම මැකේ.")
                    :Tr($"This permanently deletes “{profile.Name}” and its records. Other profiles stay in place.",
                        $"“{profile.Name}” පැතිකඩ සහ එහි වාර්තා ස්ථිරවම මැකේ. අනෙක් පැතිකඩ නොවෙනස්ව පවතී."),16,Bad),
                Txt(Tr("All dates and currencies","සියලු දින සහ මුදල් ඒකක"),13,Muted),
                Pair(Txt(Tr($"Accounts   {review.Accounts:N0}",$"ගිණුම්   {review.Accounts:N0}")),
                     Txt(Tr($"Transactions   {review.Journals:N0}",$"ගනුදෙනු   {review.Journals:N0}"))),
                Pair(Txt(Tr($"Plans   {review.Plans:N0}",$"සැලසුම්   {review.Plans:N0}")),
                     Txt(Tr($"Receipts   {review.Receipts:N0}",$"රිසිට්පත්   {review.Receipts:N0}"))),
                Pair(Txt(Tr($"Contacts   {review.Contacts:N0}",$"සම්බන්ධතා   {review.Contacts:N0}")),
                     Txt(Tr($"Saved entries   {review.Saved:N0}",$"සුරැකි සටහන්   {review.Saved:N0}"))),
                RuleLine(),
                Txt(Tr("This cannot be undone. Cancel and create a backup first if you need a copy. Existing backups, exported files, app lock and backup settings are kept.",
                    "මෙය ආපසු හැරවිය නොහැක. පිටපතක් අවශ්‍ය නම් අවලංගු කර පළමුව උපස්ථයක් සාදන්න. පෙර උපස්ථ, අපනයනය කළ ගොනු, යෙදුම් අගුල සහ උපස්ථ සැකසුම් ඉවත් නොවේ."),14,Muted),
                Field(Tr($"Type {phrase} to confirm",$"තහවුරු කිරීමට {phrase} ටයිප් කරන්න"),input));
            if(!Dialog(title,content,()=>{
                if(input.Text!=phrase || locked || busy || autoRunning)throw new OperationCanceledException();
            },title,580,(input,phrase)))return;
            if(HasLock && !PromptUnlock())return;
            if(locked || busy || autoRunning || Dispatcher.HasShutdownStarted)return;
            UtilityWork(Tr("Clearing data…","දත්ත මකමින්…"),()=>{
                if(all) Db.ClearWorkspace(review);
                else Db.DeleteProfile(review);
                return true;
            });
            vm.AccountId=null;
            if(vm.ProfileId==profile?.Id)vm.ProfileId=null;
            if(all || Db.Profiles().Count==0)
            {
                nav.Content=null;
                headerHost.Child=null;
                vm.Load();
                ApplyTheme();
                Go("Dashboard");
            }
            else Go("Profiles");
        }
        finally { restoring=false; }
    }
}
