using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    bool checkingUpdates;
    bool UpdateChecksEnabled => !demo && Db.Get("checkUpdates","1")=="1";
    bool CanOfferUpdate => !demo && !locked && !busy && !autoRunning && !restoring && !CloudSavePending && !retryingCloudSave &&
        IsVisible && IsActive && !OwnedWindows.OfType<Window>().Any(w=>w.IsVisible);
    static readonly Version CurrentVersion = typeof(MainWindow).Assembly.GetName().Version!;

    async void CheckUpdates(bool startup)
    {
        if (demo || checkingUpdates) return;
        checkingUpdates=true;
        bool busyUpdating=false;
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var (release, manifest)=await ReleaseUpdate.LatestAsync(timeout.Token);
            if (!CanOfferUpdate || startup && !UpdateChecksEnabled) return;
            if (!release.IsNewer(CurrentVersion))
            {
                if(!startup) Info(Tr("MoneyFlow is up to date.","MoneyFlow යාවත්කාලීනයි."));
                return;
            }
            string? installed=Registry.GetValue(@"HKEY_CURRENT_USER\Software\MoneyFlow\Installer","Directory",null) as string;
            bool portable=string.IsNullOrWhiteSpace(installed) ||
                !Path.TrimEndingDirectorySeparator(installed).Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),StringComparison.OrdinalIgnoreCase);
            var details=Tr($"MoneyFlow {release.Version} is available. Download the verified Windows installer and create an encrypted backup before updating?",
                $"MoneyFlow {release.Version} තිබේ. යාවත්කාලීන කිරීමට පෙර තහවුරු කළ ස්ථාපකය බාගත කර සංකේතනය කළ උපස්ථයක් සාදන්නද?");
            if (portable) details+="\n\n"+Tr("This will open Windows Setup. Your portable program folder stays unchanged. Use the Start menu after installation.",
                "Windows ස්ථාපකය විවෘත වේ. පැරණි වැඩසටහන් ෆෝල්ඩරය වෙනස් නොවේ. පසුව Start මෙනුව භාවිත කරන්න.");
            if(!Confirm(details) || locked || restoring || autoRunning) return;
            busyUpdating=true;
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MoneyFlow Updates",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            UtilityWork(Tr("Downloading and verifying update…","යාවත්කාලීනය තහවුරු කරමින්…"),()=>{
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(10));
                release.DownloadAsync(folder,manifest,deadline.Token).GetAwaiter().GetResult();
                return true;
            });
            if(locked || autoRunning || restoring) return;
            var path=Path.Combine(folder,release.InstallerName);
            using var installer=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            release.VerifyInstaller(installer);
            if(cloud!=null)
            {
                DriveBackup();
                if(locked || requiresSync || cloud.Store.Pending ||
                    !Confirm(Tr("Drive copy verified. Close MoneyFlow and install the update?",
                        "Drive පිටපත තහවුරු කළා. MoneyFlow වසා යාවත්කාලීනය ස්ථාපනය කරන්නද?"))) return;
            }
            else
            {
            var first=SecretBox(archive:true);
            var again=SecretBox(archive:true);
            string phrase;
            try
            {
                var text=Tr("Choose a backup passphrase of at least 12 characters. Keep it separately. Setup will run only after verification.",
                    "උපස්ථයට අවම අක්ෂර 12ක මුරපදයක් යොදා එය වෙනම තබාගන්න. උපස්ථය තහවුරු කළ පසු පමණක් ස්ථාපකය ක්‍රියාත්මක වේ.");
                if(!Dialog(Tr("Back up before updating","යාවත්කාලීනයට පෙර උපස්ථ කරන්න"),
                    Stack(Txt(text),Txt(preferences.Folder,13,Muted),
                        Field(Tr("Backup passphrase","උපස්ථ මුරපදය"),first),
                        Field(Tr("Repeat passphrase","මුරපදය නැවත ඇතුළු කරන්න"),again)),()=>{
                            BackupVault.ValidatePassword(first.Password);
                            if(first.Password!=again.Password) throw new ArgumentException("Passphrases differ.");
                        },Tr("Back up","උපස්ථ කරන්න"))) return;
                phrase=first.Password;
            }
            finally { first.Clear(); again.Clear(); }
            if(locked || autoRunning || restoring) return;
            var backup=UtilityWork(Tr("Checking records and backup…","දත්ත හා උපස්ථය තහවුරු කරමින්…"),()=>{
                Db.Verify();
                return vault.Create(preferences.Folder,phrase);
            });
            if(locked || !Confirm(Tr("Verified backup saved. Close MoneyFlow and install the update now?",
                "උපස්ථය තහවුරු කළා. MoneyFlow වසා යාවත්කාලීනය ස්ථාපනය කරන්නද?")+"\n\n"+backup)) return;
            }
            if(!VerifyLocalDriveBeforeSwitch() || CloudSavePending || locked || busy || autoRunning || restoring) return;
            var setup=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"))
            {
                UseShellExecute=false, WorkingDirectory=Environment.SystemDirectory,
                ArgumentList={"/i",path,"/norestart"}
            };
            if(!portable) setup.ArgumentList.Add("/passive");
            using var process=Process.Start(setup) ?? throw new IOException("Windows Installer is unavailable.");
            System.Windows.Application.Current.Shutdown();
        }
        catch(Exception)
        {
            if(!locked && IsVisible && (!startup || busyUpdating))
                Info(Tr("Update unavailable. Check your connection, disk space and backup folder. No update was installed.",
                    "යාවත්කාලීනය අසාර්ථකයි. සම්බන්ධතාවය, ඉඩ හා උපස්ථ ෆෝල්ඩරය පරීක්ෂා කරන්න."));
        }
        finally { checkingUpdates=false; }
    }
}
