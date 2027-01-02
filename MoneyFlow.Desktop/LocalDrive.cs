using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    LocalDriveBackup? localBackup;
    bool backupSettingsError, closingLocal, suspendDrive;
    volatile bool localEdits;
    Action? localStatusChanged;
    bool LocalBackupUnconfirmed => backupSettingsError || localBackup is {Pending:true} or {Running:true};
    string LocalBackupTitle => Tr("Google Drive auto backup","Google Drive ස්වයංක්‍රීය උපස්ථ");
    string LocalBackupStatus => backupSettingsError ? Tr("Setup error","සැකසුම් දෝෂයකි") :
        localBackup==null ? Tr("Off","අක්‍රියයි") :
        localBackup.Running ? Tr("Backing up…","උපස්ථ කරමින්…") :
        localBackup.Pending ? Tr("Backup pending","උපස්ථය ඉතිරිව ඇත") :
        Tr("Backed up","උපස්ථ කළා");

    void WatchLocalDrive()
    {
        var auth=new GoogleAccount(CloudSettings);
        try
        {
            localBackup=LocalDriveBackup.Resume(Db,subject=>new GoogleDrive(ct=>auth.GetAccessTokenAsync(subject,ct)));
        }
        catch(Exception) { backupSettingsError=true; }
        void Mark() => localEdits=true;
        Db.LocalChanged+=Mark;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};
        timer.Tick+=(_,_)=>{
            if(locked || closingLocal || suspendDrive || restoring || busy)return;
            if(localBackup is { Pending:true, Running:false } backup) _=backup.RunAsync();
            PaintLocalDrive();
        };
        Loaded+=(_,_)=>{
            if(backupSettingsError)Info(Tr("Automatic Drive backup could not start. Check Backup & restore. Local records are still available.",
                "Drive උපස්ථය ආරම්භ කළ නොහැක. උපස්ථ හා ප්‍රතිසාධනය බලන්න. දේශීය දත්ත තවම පවතී."));
            else if(localBackup is {Interrupted:true} backup)
            {
                _=backup.RunAsync();
                Info(Tr("The previous session closed before Drive backup was confirmed. Your local records remain here. MoneyFlow will retry automatically.",
                    "කලින් වර Drive උපස්ථය තහවුරු වීමට පෙර යෙදුම වැසුණා. දේශීය දත්ත මෙහි පවතී. නැවත ස්වයංක්‍රීයව උත්සාහ කරයි."));
            }
            timer.Start();
        };
        Closing+=LocalDriveClosing;
        Closed+=(_,_)=>{
            timer.Stop();
            Db.LocalChanged-=Mark;
            try { localBackup?.Stop(); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { /* Recheck on startup. */ }
        };
    }
    void PaintLocalDrive()
    {
        var title=localBackup!=null || backupSettingsError ? "MoneyFlow  ·  Drive  ·  "+LocalBackupStatus : "MoneyFlow";
        if(Title!=title)Title=title;
        localStatusChanged?.Invoke();
    }
    string BackupProblem() => backupSettingsError ?
        Tr("Windows could not read backup settings. Check your Windows profile and disk access.",
            "Windows උපස්ථ සැකසුම් කියවිය නොහැක. Windows ගිණුම හා ගොනු අවසර බලන්න.") :
        localBackup?.Failure switch
        {
            DriveFailure.Authorization => Tr("Reconnect the original Google account. No backup will be sent to another account.",
                "මුල් Google ගිණුම නැවත සම්බන්ධ කරන්න. වෙනත් ගිණුමකට උපස්ථ යවන්නේ නැහැ."),
            DriveFailure.Quota => Tr("Check your Drive storage or request limit. MoneyFlow will retry.",
                "Drive ඉඩ හා ඉල්ලීම් සීමා බලන්න. නැවත උත්සාහ කරයි."),
            DriveFailure.Offline => Tr("Drive is offline. Your changes are saved locally and will retry automatically.",
                "Drive සම්බන්ධ නැහැ. වෙනස්කම් දේශීයව සුරැකුණා. නැවත උත්සාහ කරයි."),
            null => localBackup?.CleanupPending==true ?
                Tr("Backup verified. Some old copies still need cleanup.","උපස්ථය තහවුරු කළා. පැරණි පිටපත් කිහිපයක් ඉවත් කළ යුතුයි.") : "",
            _ => Tr("Drive backup could not be verified. Check disk space, the 256 MiB limit and your connection.",
                "Drive උපස්ථය තහවුරු කළ නොහැක. ගබඩා ඉඩ, 256 MiB සීමාව හා සම්බන්ධතාව බලන්න.")
        };
    bool FlushLocalBackup()
    {
        if(localBackup==null)return !backupSettingsError;
        var backup=localBackup;
        var ok=UtilityWork(SavingDrive,()=>backup.FlushAsync().GetAwaiter().GetResult());
        PaintLocalDrive();
        return ok && !backup.Pending;
    }
    bool VerifyLocalDriveBeforeSwitch()
    {
        if(!LocalBackupUnconfirmed || FlushLocalBackup())return true;
        Info(Tr("Finish the Drive backup before continuing. ","පළමුව Drive උපස්ථය අවසන් කරන්න. ")+BackupProblem());
        return false;
    }
    void LocalDriveClosing(object? sender,CancelEventArgs e)
    {
        if(e.Cancel || Dispatcher.HasShutdownStarted || locked)return;
        if(closingLocal || busy || restoring){e.Cancel=true;return;}
        if(!LocalBackupUnconfirmed && !(localEdits && localBackup==null && new GoogleAccount(CloudSettings).Connected))return;
        e.Cancel=true;
        closingLocal=true;
        try
        {
            if(localBackup==null)
            {
                e.Cancel=!Confirm(Tr("Your changes are saved on this PC. There is no confirmed Drive backup for them. Close anyway? To set up backup, stay open and choose Backup & restore.",
                    "වෙනස්කම් PC එකේ සුරැකී තිබෙනවා. Drive උපස්ථයක් තහවුරු වී නැහැ. එසේම වසන්නද? උපස්ථ සකසන්න නම් වසන්නේ නැතිව උපස්ථ හා ප්‍රතිසාධනය තෝරන්න."));
                return;
            }
            var choice=MessageBox.Show(this,Tr(
                "The latest changes are saved on this PC. Drive has not confirmed the backup yet.\n\nYes — Finish backup and close\nNo — Close and retry next time\nCancel — Stay open",
                "නවතම වෙනස්කම් මෙහි සුරැකී තිබෙනවා. Drive උපස්ථය තවම තහවුරු වී නැහැ.\n\nYes — උපස්ථය අවසන් කර වසන්න\nNo — වසා ඊළඟ වර නැවත උත්සාහ කරන්න\nCancel — විවෘතව තබන්න"),
                "MoneyFlow",MessageBoxButton.YesNoCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel);
            if(choice==MessageBoxResult.Yes)e.Cancel=!VerifyLocalDriveBeforeSwitch();
            if(choice==MessageBoxResult.No)e.Cancel=false;
        }
        finally { closingLocal=false; }
    }

    (GoogleIdentity Owner,GoogleDrive Drive)? BackupAccount()
    {
        if(demo || smoke || locked || Private || cloud!=null || busy || localBackup?.Running==true)return null;
        if(HasLock && !PromptUnlock())return null;
        var auth=new GoogleAccount(CloudSettings);
        if(!auth.Configured)
        {
            var picker=new OpenFileDialog{Filter="MoneyFlow Desktop OAuth client (*.json)|*.json",AddToRecent=false};
            if(picker.ShowDialog(this)!=true)return null;
            auth.Configure(picker.FileName);
        }
        var owner=Remote(CheckingDrive,ct=>auth.Connected?auth.ResumeAsync(ct):auth.ConnectAsync(ct));
        if(locked)return null;
        return (owner,new GoogleDrive(ct=>auth.GetAccessTokenAsync(owner.Subject,ct)));
    }

    void EnableLocalDrive()
    {
        if(localBackup!=null || backupSettingsError || BackupAccount() is not {} account)return;
        var pass=SecretBox(archive:true);
        var repeat=SecretBox(archive:true);
        try
        {
            if(!Dialog(LocalBackupTitle,Stack(Pill(account.Owner.Email),
                Txt(Tr("Back up all local profiles, transactions, settings and embedded receipts to this Google account after each save. Keep working on this PC. Linked external files are excluded.",
                    "සුරකින සෑම විටම දේශීය පැතිකඩ, ගනුදෙනු, සැකසුම් හා ඇතුළත් රිසිට්පත් මේ Google ගිණුමට උපස්ථ කරයි. ඔබ දිගටම PC එකේ වැඩ කරයි. බාහිර ගොනු ඇතුළත් නොවේ.")),
                Txt(Tr("Use at least 12 characters. Windows protects the saved backup passphrase for this user. Keep a separate copy for recovery on another PC.",
                    "අවම අක්ෂර 12ක් අවශ්‍යයි. Windows මෙම ගිණුම යටතේ උපස්ථ මුරපදය ආරක්ෂා කරයි. වෙනත් පරිගණකයක ප්‍රතිසාධනය සඳහා මුරපදය වෙනම තබාගන්න."),14,Muted),
                Field(Tr("Backup passphrase","උපස්ථ මුරපදය"),pass),Field(Tr("Repeat passphrase","නැවත ඇතුළු කරන්න"),repeat)),()=>{
                    BackupVault.ValidatePassword(pass.Password);
                    if(repeat.Password!=pass.Password)throw new ArgumentException(Tr("Passphrases differ.","මුරපද නොගැළපේ."));
                },Tr("Enable and back up","සක්‍රිය කර උපස්ථ කරන්න"),580) || locked)return;
            localBackup=LocalDriveBackup.Enable(Db,account.Owner,pass.Password,account.Drive);
        }
        finally { pass.Clear();repeat.Clear(); }
        Refresh();
        _=localBackup.RunAsync();
        PaintLocalDrive();
    }
    void RepairLocalDrive()
    {
        if(demo || smoke || locked || Private || busy || localBackup?.Running==true)return;
        suspendDrive=true;
        try
        {
            if(HasLock && !PromptUnlock())return;
            if(backupSettingsError)
            {
                RequireConsent(Tr("Remove the unreadable backup settings and saved passphrase from this PC? Your local records and existing Drive backups will remain. You will need to enable backup again.",
                    "කියවිය නොහැකි උපස්ථ සැකසුම් හා සුරැකි මුරපදය මේ පරිගණකයෙන් ඉවත් කරන්නද? දේශීය දත්ත හා Drive පිටපත් ඉතිරි වේ. නැවත උපස්ථ සක්‍රිය කරන්න."));
                LocalDriveBackup.ForgetUnreadableSettings(Db);
                backupSettingsError=false;
            }
            else if(localBackup is {} backup)
            {
                var auth=new GoogleAccount(CloudSettings);
                Remote(CheckingDrive,ct=>backup.ReconnectAsync(auth,ct));
                if(!locked && backup.Pending) _=backup.RunAsync(true);
            }
            PaintLocalDrive();Refresh();
        }
        finally { suspendDrive=false; }
    }
    void DisableLocalDrive()
    {
        if(localBackup is not {} backup)return;
        if(backup.Running){Info(Tr("Wait for this backup to finish.","මෙම උපස්ථය අවසන් වන තෙක් රැඳී සිටින්න."));return;}
        suspendDrive=true;
        try
        {
            if(HasLock && !PromptUnlock())return;
            RequireConsent((backup.Pending?Tr("Your latest changes have no confirmed Drive backup. The pending retry will be discarded.\n\n",
                "අවසන් වෙනස්කම් සඳහා Drive උපස්ථයක් තහවුරු වී නැහැ. නැවත යැවීම ඉවත් වේ.\n\n"):"")+
                Tr("Turn off automatic Drive backup and remove the saved backup passphrase from this PC? Existing Drive backups and local records will remain.",
                "Drive උපස්ථ අක්‍රිය කර සුරැකි උපස්ථ මුරපදය ඉවත් කරන්නද? දේශීය දත්ත සහ Drive උපස්ථ ඉතිරි වේ."));
            backup.Stop(true);
            localBackup=null;
            localEdits=false;
            PaintLocalDrive();Refresh();
        }
        finally { suspendDrive=false; }
    }

    void BrowseDriveArchives()
    {
        if(localBackup?.Running==true){Info(Tr("Wait for the backup to finish.","උපස්ථය අවසන් වන තෙක් රැඳී සිටින්න."));return;}
        suspendDrive=true;
        try
        {
            if(BackupAccount() is not {} account)return;
            var history=new DriveArchive(account.Drive,account.Owner.Subject);
            var files=Remote(CheckingDrive,history.HistoryAsync);
            if(files.Count==0){Info(Tr("No local backups found in this Drive account.","මෙම ගිණුමේ දේශීය උපස්ථ හමු නොවීය."));return;}
            var list=Pick(files.Select((f,i)=>$"{i+1}   ·   {f.Created.LocalDateTime:G}   ·   {f.Size/1048576d:N2} MiB   ·   {f.Name[^6..]}").ToArray());
            if(!Dialog(Tr("Drive backups","Drive උපස්ථ"),Stack(Pill(account.Owner.Email),list,
                Txt(Tr("Download an encrypted .mfb backup. Use Restore file and the original backup passphrase to restore it. Your current records stay unchanged.",
                    "සංකේතනය කළ .mfb පිටපතක් බාගන්න. මුල් මුරපදය හා ප්‍රතිසාධනය කරන්න භාවිතයෙන් එය යොදන්න. වත්මන් දත්ත වෙනස් නොවේ."))),()=>{},
                Tr("Download","බාගන්න"),560) || locked)return;
            var file=files[list.SelectedIndex];
            var picker=new SaveFileDialog{Filter="MoneyFlow backup (*.mfb)|*.mfb",FileName=$"MoneyFlow-Drive-{file.Created.LocalDateTime:yyyyMMdd-HHmmss}.mfb",AddToRecent=false};
            if(picker.ShowDialog(this)!=true || locked)return;
            var data=Remote(CheckingDrive,ct=>history.DownloadAsync(file,ct));
            using(var stream=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(data);
                stream.Flush(true);
            }
            if(!locked && Confirm(Tr("Downloaded. Verify this file with its passphrase now?","බාගත කළා. මුරපදයෙන් දැන් පරීක්ෂා කරන්නද?")))
                OpenArchive(picker.FileName,false);
        }
        finally { suspendDrive=false; }
    }

    void LocalDrivePanel()
    {
        var backup=localBackup;
        var label=Txt("",14,Good,FontWeights.SemiBold);
        var last=Txt("",13,Muted);
        var error=Txt("",14,Bad);
        void Status()
        {
            label.Text=LocalBackupStatus;
            label.Foreground=backupSettingsError || backup?.Failure!=null?Bad:backup==null?Muted:Good;
            last.Text=Tr("Last verified","අවසන් තහවුරුව")+"   ·   "+(backup?.LastVerified?.LocalDateTime.ToString("G")??"—");
            error.Text=BackupProblem();
            error.Visibility=error.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        }
        Status();
        label.Loaded+=(_,_)=>localStatusChanged+=Status;
        label.Unloaded+=(_,_)=>localStatusChanged-=Status;
        var buttons=Row();
        var pane=Stack(Apart(Heading(LocalBackupTitle),label),
            Txt(Tr("Keep working locally. Each save queues an encrypted Drive backup. Up to eight recent copies are kept per setup, separate from Cloud Mode.",
                "දේශීයව වැඩ කරන අතරතුර සෑම සුරැකීමක්ම Drive වෙත සංකේතනය කර උපස්ථ කරයි. සෑම සැකසුමකටම අවසන් පිටපත් අටක් දක්වා වලාකුළු ගිණුමෙන් වෙන්ව තබයි."),14,Muted));
        if(backup!=null)
        {
            Append(pane,[Row(Pill(Private?"••••":backup.Email),last)],10,0);
            Append(buttons,[Btn(Tr("Back up now","දැන් උපස්ථ කරන්න"),()=>{
                if(!backup.Pending)backup.Request();
                if(!FlushLocalBackup())Info(BackupProblem());
            },true),Btn(Tr("Reconnect Google","Google නැවත සම්බන්ධ කරන්න"),RepairLocalDrive),
                Btn(Tr("Turn off","අක්‍රිය කරන්න"),DisableLocalDrive)],0,8);
        }
        else if(backupSettingsError)Append(buttons,[Btn(Tr("Reset backup settings","උපස්ථ සැකසුම් යළි සකසන්න"),RepairLocalDrive)],0,8);
        else if(!backupSettingsError)Append(buttons,[Btn(Tr("Enable Drive backup","Drive උපස්ථ සක්‍රිය කරන්න"),EnableLocalDrive,true)],0,8);
        Append(buttons,[Btn(Tr("Drive backups","Drive උපස්ථ"),BrowseDriveArchives),PasskeyButton()],0,8);
        Append(pane,[error,buttons],10,0);
        Add(Card(pane));
    }
}
