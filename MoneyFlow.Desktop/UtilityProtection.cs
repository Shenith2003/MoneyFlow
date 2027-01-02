using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using MoneyFlow.Application;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    SecurityPreferences preferences = null!;
    byte[] preferencesState = [];
    string preferencesFile = "";
    BackupVault vault = null!;
    bool HasLock => preferences?.Verifier != null;
    DateTime? LastBackup => cloud?.Store.LastVerified?.LocalDateTime ?? new[] { preferences?.LastAuto, preferences?.LastManual, localBackup?.LastVerified?.LocalDateTime }.Max();
    bool locked, autoRunning, busy, restoring;
    string autoError = "";
    DateTime nextCheck;
    readonly SessionTimeout session = new(Environment.TickCount64);
    readonly DispatcherTimer protectionTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromSeconds(1) };

    static string PreferencesPath(string databasePath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!, "security.dat");

    static (SecurityPreferences Preferences, byte[] File) LoadSecurity(string path)
    {
        try
        {
            byte[] encrypted;
            try
            {
                using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(file.Length is <=0 or >524_288) throw new InvalidDataException("Unexpected protection settings size.");
                encrypted=new byte[(int)file.Length];
                file.ReadExactly(encrypted);
            }
            catch(FileNotFoundException)
            {
                return (new SecurityPreferences(Path.Combine(Path.GetDirectoryName(path)!, "Backups")),[]);
            }
            var clear=ProtectedData.Unprotect(encrypted,null,DataProtectionScope.CurrentUser);
            try
            {
                return (SecurityPreferences.Decode(clear),encrypted);
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch(Exception ex) when(ex is CryptographicException or UnauthorizedAccessException or IOException or JsonException or InvalidDataException)
        {
            throw new InvalidDataException("Unable to read local lock settings. Keep the MoneyFlow data folder intact. Sign in with the original Windows account or use a verified backup in a fresh Windows profile. See the backup guide.",ex);
        }
    }

    // Verification precedes database initialization, including legacy migrations.
    // A ticket is single-use and bound to the exact DPAPI-protected settings file.
    public sealed class StartupTicket
    {
        readonly string path;
        readonly byte[] state;
        readonly SessionTimeout verifiedAt=new(Environment.TickCount64);
        int taken;
        private StartupTicket(string path,byte[] state) { this.path=path;this.state=state; }
        internal static StartupTicket? Request(string file)
        {
            var (data,encrypted)=LoadSecurity(file);
            if(encrypted.Length==0) throw new InvalidDataException("The local security settings disappeared during startup. Keep the data folder intact and see the backup guide.");
            if(data.Verifier!=null && new UnlockPrompt(data.Verifier,data.AllowHello,data.SinhalaPrompt).ShowDialog()!=true)
                return null;
            return new(file,encrypted);
        }
        // A user can leave the upgrade dialog open before choosing where to
        // back up a legacy database. Never let a stale unlock authorize this.
        internal bool EnsureCurrent()
        {
            if(Volatile.Read(ref taken)!=0) return false;
            var (current,encrypted)=LoadSecurity(path);
            if(!CryptographicOperations.FixedTimeEquals(state,encrypted))
                throw new InvalidDataException("Local lock settings changed during startup. Close MoneyFlow and try again.");
            if(current.Verifier==null || !Expired(current.IdleMinutes)) return true;
            if(new UnlockPrompt(current.Verifier,current.AllowHello,current.SinhalaPrompt).ShowDialog()!=true) return false;
            verifiedAt.Reset(Environment.TickCount64);
            return true;
        }
        internal bool Expired(int minutes) => verifiedAt.Expired(Environment.TickCount64,minutes);
        internal bool Take(string file,byte[] encrypted) =>
            Interlocked.Exchange(ref taken,1)==0 && string.Equals(path,file,StringComparison.OrdinalIgnoreCase)
                && CryptographicOperations.FixedTimeEquals(state,encrypted);
    }

    public static StartupTicket? VerifyStartupLock(string databasePath)
    {
        var file=PreferencesPath(databasePath);
        var (settings,contents)=LoadSecurity(file);
        if(contents.Length==0)
        {
            // Every encrypted workspace initialized by the desktop has this file,
            // even when the user has chosen to leave the app lock disabled.
            if(File.Exists(databasePath+".dpapi") || File.Exists(databasePath) && !DatabaseProtection.RequiresMigration(databasePath))
                throw new InvalidDataException("Missing local security.dat file. Preserve the original data folder and restore the matching file or use a verified backup in a fresh Windows profile.");
            WriteSecurity(file,settings,contents);
        }
        return StartupTicket.Request(file);
    }

    bool InitializeProtection(string databasePath, StartupTicket? ticket=null)
    {
        vault = new BackupVault(databasePath);
        preferencesFile=PreferencesPath(databasePath);
        var (data,contents)=LoadSecurity(preferencesFile);
        if(!demo && contents.Length==0) throw new InvalidDataException("Missing local security.dat file. Keep the data folder intact and see the backup guide.");
        if(ticket!=null && !ticket.Take(preferencesFile,contents))
            throw new InvalidDataException("Local lock settings changed during startup. Close MoneyFlow and try again.");
        preferences=data;
        preferencesState=contents;
        if(HasLock && (ticket==null || ticket.Expired(data.IdleMinutes)) && !PromptUnlock()) return false;
        if(smoke && demo) CheckProtectionInSample(databasePath);
        session.Reset(Environment.TickCount64);
        InputManager.Current.PreProcessInput += RecordInput;
        protectionTimer.Tick += ProtectionTick;
        protectionTimer.Start();
        Closed += (_, _) =>
        {
            protectionTimer.Stop();
            InputManager.Current.PreProcessInput -= RecordInput;
        };
        return true;
    }

    static byte[] WriteSecurity(string file,SecurityPreferences changed,byte[] previous)
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(changed.Validate());
        try
        {
            var encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            if (encrypted.Length > 524_288) throw new InvalidDataException("Security preferences are too large.");
            var tmp = file + "." + Guid.NewGuid().ToString("N") + ".new";
            try
            {
                using (var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    stream.Write(encrypted);
                    stream.Flush(true);
                }
                // Never silently replace settings that disappeared, became
                // unreadable or were restored externally during this session.
                if(previous.Length>0 && !CryptographicOperations.FixedTimeEquals(previous,LoadSecurity(file).File))
                    throw new InvalidDataException("Local lock settings changed. Keep the data folder intact and restart MoneyFlow.");
                File.Move(tmp,file,previous.Length>0);
                return encrypted;
            }
            finally { File.Delete(tmp); }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    void SavePreferences(SecurityPreferences changed)
    {
        changed=changed with{SinhalaPrompt=Sinhala};
        preferencesState=WriteSecurity(preferencesFile,changed,preferencesState);
        preferences=changed;
    }

    static void CheckProtectionInSample(string databasePath)
    {
        // Only temporary files, no existing stored credential and no OS prompt.
        var folder=Path.Combine(Path.GetDirectoryName(databasePath)!,"lock-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var testDb=Path.Combine(folder,"test.db");
        var file=PreferencesPath(testDb);
        try
        {
            var ticket=VerifyStartupLock(testDb) ?? throw new InvalidDataException("Unexpected credential request.");
            var (initial,contents)=LoadSecurity(file);
            if(initial.Verifier!=null || initial.AllowHello || !ticket.EnsureCurrent() ||
                !ticket.Take(file,contents) || ticket.Take(file,contents) || ticket.EnsureCurrent())
                throw new InvalidDataException("Invalid startup ticket behavior.");
            var other=VerifyStartupLock(testDb)!;
            var verifier=RandomNumberGenerator.GetBytes(48);
            WriteSecurity(file,initial with{Verifier=verifier,AllowHello=true},contents);
            var (changed,protectedState)=LoadSecurity(file);
            try{WriteSecurity(file,initial,contents);throw new InvalidOperationException("Stale settings overwrote a lock.");}
            catch(InvalidDataException){ }
            try{other.EnsureCurrent();throw new InvalidOperationException("An altered startup ticket was accepted.");}
            catch(InvalidDataException){ }
            if(!changed.AllowHello || !CryptographicOperations.FixedTimeEquals(changed.Verifier!,verifier) ||
                other.Take(file,protectedState))throw new InvalidDataException("Invalid lock settings round trip.");
            File.WriteAllBytes(file,[0,1,2]);
            try{LoadSecurity(file);throw new InvalidOperationException("Damaged lock preferences were accepted.");}
            catch(InvalidDataException){ }
            File.WriteAllBytes(file,[]);
            try{LoadSecurity(file);throw new InvalidOperationException("An empty lock preferences file was accepted.");}
            catch(InvalidDataException){ }
            File.Delete(file);
            File.WriteAllBytes(testDb,[1]);
            try{VerifyStartupLock(testDb);throw new InvalidOperationException("Missing lock preferences were accepted.");}
            catch(InvalidDataException){ }
        }
        finally
        {
            File.Delete(file);
            File.Delete(testDb);
            Directory.Delete(folder);
        }
    }

    void RecordInput(object sender, PreProcessInputEventArgs e)
    {
        if(locked || !HasLock || e.StagingItem.Input is not (MouseButtonEventArgs or MouseWheelEventArgs or KeyEventArgs or TouchEventArgs))
            return;
        if(session.Record(Environment.TickCount64,preferences.IdleMinutes))return;
        e.Cancel();
        Dispatcher.BeginInvoke(DispatcherPriority.Send, ()=>
        {
            if(HasLock && session.Expired(Environment.TickCount64,preferences.IdleMinutes))LockSession();
        });
    }

    async void ProtectionTick(object? sender, EventArgs args)
    {
        if (locked) return;
        if (HasLock && session.Expired(Environment.TickCount64,preferences.IdleMinutes))
        {
            LockSession();
            return;
        }
        if (busy || restoring || cloud!=null) return;
        var p = preferences;
        if (autoRunning || p.BackupDays <= 0 || DateTime.Now < nextCheck || p.LastAuto > DateTime.Now.AddDays(-p.BackupDays)) return;
        nextCheck = DateTime.Now.AddMinutes(15);
        autoRunning = true;
        try
        {
            await Task.Run(() => vault.Create(p.Folder, p.AutoSecret, true));
            if (preferences.AutoSecret == p.AutoSecret && preferences.Folder == p.Folder)
                SavePreferences(preferences with { LastAuto = DateTime.Now });
            autoError = "";
        }
        catch
        {
            autoError = "Automatic backup failed. Check destination access and available space. MoneyFlow will retry in 15 minutes.";
            if (IsActive && !locked) Info(autoError);
        }
        finally { autoRunning = false; }
    }

    readonly HashSet<PasswordBox> visibleSecrets = [];
    PasswordBox SecretBox(bool archive = false)
    {
        // The original migration prompt accepts the full WPF password length.
        // Recovery must never truncate an existing archive's passphrase.
        var box=new PasswordBox { MinHeight = 38, Padding = new Thickness(8), MaxLength = archive ? 0 : 512 };
        box.Loaded+=(_,_)=>visibleSecrets.Add(box);
        box.Unloaded+=(_,_)=>visibleSecrets.Remove(box);
        return box;
    }

    bool PromptUnlock() =>
        preferences.Verifier is {Length:48} verifier &&
        new UnlockPrompt(verifier,preferences.AllowHello,Sinhala).ShowDialog()==true;

    void LockSession()
    {
        if(locked || !HasLock) return;
        locked=true;
        try
        {
            // A different unlock method can resume the same modal dialog.
            // Never leave a pre-filled current password available for reuse.
            foreach(var input in visibleSecrets.ToArray()) input.Clear();
            var windows=System.Windows.Application.Current.Windows.OfType<Window>()
                .Where(w=>w.IsVisible).Select(w=>(Window:w,w.Opacity)).ToArray();
            // Keep dialogs alive without revealing their content in the larger window.
            foreach(var window in windows) window.Window.Opacity=0;
            if(!PromptUnlock())
            {
                if(CloudSavePending || LocalBackupUnconfirmed)
                    MessageBox.Show(Tr("The last Drive backup is unconfirmed. Reopen MoneyFlow and check your latest entries before entering them again.",
                        "අවසන් Drive උපස්ථය තහවුරු වී නැහැ. නැවත සටහන් කිරීමට පෙර MoneyFlow විවෘත කර අවසන් වෙනස්කම් බලන්න."),"MoneyFlow",MessageBoxButton.OK,MessageBoxImage.Warning);
                System.Windows.Application.Current.Shutdown();
                return;
            }
            foreach(var window in windows)
                if(window.Window.IsVisible) window.Window.Opacity=window.Opacity;
            session.Reset(Environment.TickCount64);
            locked=false;
        }
        catch(Exception)
        {
            // A UI or credential error must never reveal the workspace.
            System.Windows.Application.Current.Shutdown(1);
        }
    }

    void ChangeHello()
    {
        if(!HasLock || locked || smoke) return;
        var password=SecretBox();
        bool enable=!preferences.AllowHello;
        var info=Txt(enable
            ? Tr("Allow Windows Hello on this PC after Windows verifies you. Keep your app password or PIN as a fallback.",
                "Windows හඳුනාගැනීමෙන් පසු මෙම පරිගණකයේ Windows Hello සක්‍රිය කරන්න. යෙදුමේ මුරපදය හෝ PIN අංකය ද ආරක්ෂා කර තබන්න.")
            : Tr("Continue using your app password or PIN without Windows Hello.",
                "Windows Hello අක්‍රිය කර යෙදුමේ මුරපදය හෝ PIN අංකය භාවිත කරන්න."),14,Muted);
        var fields=Stack(info,Field(Tr("Current app password or PIN","යෙදුමේ වත්මන් මුරපදය හෝ PIN අංකය"),password));
        try
        {
            if(!Dialog("Windows Hello",fields,() =>
            {
                if(!AppCredential.Verify(password.Password,preferences.Verifier!))
                {
                    password.Clear();
                    throw new ArgumentException(Tr("Incorrect current password or PIN.","වත්මන් මුරපදය හෝ PIN අංකය වැරදියි."));
                }
            },enable?Tr("Verify with Windows","Windows හරහා තහවුරු කරන්න"):Tr("Disable","අක්‍රිය කරන්න"))) return;
        }
        finally{ password.Clear(); }
        if(enable && VerifyWithHello(Tr("Enable Windows Hello for MoneyFlow","MoneyFlow සඳහා Windows Hello සක්‍රිය කරන්න"))!=ConsentStatus.Verified)return;
        SavePreferences(preferences with{AllowHello=enable});
        Refresh();
    }

    ConsentStatus VerifyWithHello(string reason)
    {
        if(locked || smoke || demo)return ConsentStatus.Denied;
        {
            var prompt=new Window
            {
                Title="Windows Hello",Owner=this,Width=390,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,
                Background=Surface,Content=Card(Txt(Tr("Confirm the Windows verification request.",
                    "Windows තහවුරු කිරීමේ ඉල්ලීම අනුමත කරන්න.")))
            };
            var status=ConsentStatus.Cancelled;
            bool started=false;
            prompt.ContentRendered+=async (_,_) =>
            {
                if(!prompt.IsVisible || locked || started) return;
                started=true;
                status=await WindowsHello.Broker.RequestAsync(true,new WindowInteropHelper(prompt).Handle,reason);
                if(prompt.IsVisible)prompt.DialogResult=status==ConsentStatus.Verified;
            };
            if(prompt.ShowDialog()!=true || status!=ConsentStatus.Verified || locked)
            {
                if(!locked) Info(WindowsHello.Explain(status,Sinhala));
                return ConsentStatus.Cancelled;
            }
            return status;
        }
    }

    void ChangeLock()
    {
        var current = SecretBox();
        var next = SecretBox();
        var repeat = SecretBox();
        var time = Pick(SessionTimeout.Minutes, preferences.IdleMinutes);
        var fields = Stack(Txt(Tr("Choose a password of 12+ characters or a PIN of 6+ digits. Windows Hello can be enabled separately on supported devices.",
            "අවම වශයෙන් අක්ෂර 12ක මුරපදයක් හෝ ඉලක්කම් 6ක PIN අංකයක් තෝරන්න. සහාය දක්වන උපාංගවල Windows Hello වෙනම සක්‍රිය කළ හැක."), 14, Muted));
        if (HasLock)
            Append(fields, [Field(Tr("Current password or PIN","වත්මන් මුරපදය හෝ PIN"), current),
                Txt(Tr("Leave both new fields blank to keep the current lock.","වත්මන් මුරපදය තබා ගැනීමට නව කොටස් දෙකම හිස්ව තබන්න."), 13, Muted)], 10, 0);
        var disable = Check(Tr("Remove app lock","අගුල ඉවත් කරන්න"), false);
        Append(fields, [Field(Tr("New password or PIN","නව මුරපදය හෝ PIN"), next), Field(Tr("Repeat","නැවත ඇතුළු කරන්න"), repeat),
            Field(Tr("Minutes before idle lock","අගුලු දැමීමට පෙර මිනිත්තු"), time)], 10, 0);
        if (HasLock) Append(fields, [disable], 10, 0);
        try
        {
            if (Dialog(Tr("App lock", "යෙදුම් අගුල"), fields, () =>
            {
                bool confirmed = HasLock && AppCredential.Verify(current.Password, preferences.Verifier!);
                current.Clear();
                if (HasLock && !confirmed)
                    throw new ArgumentException(Tr("Incorrect current password or PIN.","වත්මන් මුරපදය හෝ PIN අංකය වැරදියි."));
                bool remove = disable.IsChecked == true;
                if (next.Password != repeat.Password) throw new ArgumentException(Tr("The new credentials differ.","නව මුරපද ගැළපෙන්නේ නැත."));
                if (remove && next.Password.Length != 0)
                    throw new ArgumentException(Tr("Clear both new fields to remove the app lock.","අගුල ඉවත් කිරීමට නව මුරපද කොටස් දෙකම හිස් කරන්න."));
                var replacement = next.Password.Length == 0 && HasLock ? null : AppCredential.Create(next.Password);
                SavePreferences(preferences.ChangeLock(confirmed,remove,replacement,(int)time.SelectedItem));
                session.Reset(Environment.TickCount64);
            })) Refresh();
        }
        finally { current.Clear();next.Clear();repeat.Clear(); }
    }

    T UtilityWork<T>(string label, Func<T> work)
    {
        var progress = new Window
        {
            Owner = Host, WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 400, ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height, Background = Surface, Title = "MoneyFlow",
            Content = Card(Stack(Heading(Local(label)), new ProgressBar { IsIndeterminate = true, Height = 5 }))
        };
        T? value = default;
        Exception? problem = null;
        progress.Closing += (_, e) => e.Cancel = busy;
        progress.Loaded += async (_, _) =>
        {
            try { value = await Task.Run(work); }
            catch (Exception ex) { problem = ex; }
            finally { busy = false; progress.Close(); }
        };
        busy = true;
        progress.ShowDialog();
        if (problem is CryptographicException or EndOfStreamException) throw new InvalidDataException("Check the archive passphrase and file integrity.");
        if (problem != null) throw problem;
        return value!;
    }

    void ConfigureBackups(bool schedule)
    {
        var first = SecretBox(archive: !schedule);
        var repeat = SecretBox(archive: !schedule);
        var frequency = Pick(new[] { 1, 3, 7, 14, 30 }, preferences.BackupDays);
        var fields = Stack(Txt(schedule
            ? Tr("Windows protects the saved passphrase under your user account. Keep a separate copy to restore on another PC.",
                "Windows මඟින් සුරැකි මුරපදය ඔබේ ගිණුම යටතේ ආරක්ෂා කරයි. වෙනත් පරිගණකයක භාවිතයට පිටපතක් වෙනම තබාගන්න.")
            : Tr("Choose at least 12 characters. Save this passphrase separately. Lost backup passphrases cannot be recovered.",
                "අවම වශයෙන් අක්ෂර 12ක් තෝරන්න. මුරපදය වෙනම සුරකින්න. නැතිවූ උපස්ථ මුරපදයක් නැවත ලබාගත නොහැක."), 14, Muted),
            Field(Tr("Backup passphrase","උපස්ථ මුරපදය"), first), Field(Tr("Repeat passphrase","මුරපදය නැවත ඇතුළු කරන්න"), repeat));
        if (schedule) Append(fields, [Field(Tr("Interval in days","දින ගණන"), frequency)], 12, 0);
        string password;
        try
        {
            if (!Dialog(schedule ? Tr("Automatic backups","ස්වයංක්‍රීය උපස්ථ") : Tr("Encrypted backup","සංකේතනය කළ උපස්ථය"), fields, () =>
            {
                BackupVault.ValidatePassword(first.Password);
                if (first.Password != repeat.Password) throw new ArgumentException("Passphrases differ.");
            }, schedule ? Tr("Enable and back up","සක්‍රිය කර උපස්ථ කරන්න") : Tr("Create backup","උපස්ථය සාදන්න"))) return;
            password = first.Password;
        }
        finally { first.Clear(); repeat.Clear(); }
        var file = UtilityWork("Creating and verifying backup…", () => vault.Create(preferences.Folder, password, schedule));
        SavePreferences(schedule
            ? preferences with { AutoSecret = password, BackupDays = (int)frequency.SelectedItem, LastAuto = DateTime.Now }
            : preferences with { LastManual = DateTime.Now });
        Info($"Verified archive saved.\n\n{file}");
        Refresh();
    }

    void OpenArchive(string? file, bool restore)
    {
        if (restore && demo) { Info("Restore is available only in the regular workspace."); return; }
        if (restore && (restoring || autoRunning)) { Info("Finish the current backup operation before restoring."); return; }
        if (restore) restoring = true;
        try { ReviewArchive(file, restore); }
        finally { if (restore) restoring = false; }
    }

    void ReviewArchive(string? file, bool restore)
    {
        if (file is null)
        {
            var picker = new OpenFileDialog { Filter = "MoneyFlow backup (*.mfb)|*.mfb", InitialDirectory = preferences.Folder };
            if (picker.ShowDialog(this) != true) return;
            file = picker.FileName;
        }
        var password = SecretBox(archive: true);
        string key;
        try
        {
            if (!Dialog(Tr("Verify backup","උපස්ථය පරීක්ෂා කරන්න"), Stack(Txt(Path.GetFileName(file), 13, Muted),
                Field(Tr("Archive passphrase","උපස්ථ මුරපදය"), password)),
                () => BackupVault.ValidatePassword(password.Password), Tr("Verify","පරීක්ෂා කරන්න"))) return;
            key = password.Password;
        }
        finally { password.Clear(); }
        // Keep the reviewed file unchanged until the user finishes consent and
        // restoration. The vault reads through separate, read-shared handles.
        using var reviewed = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        long count = UtilityWork("Checking archive integrity…", () => vault.Verify(file, key));
        if (!restore) { Info(Tr($"Integrity verified. {count:N0} ledger transactions.", $"උපස්ථය තහවුරු කරන ලදි. ගනුදෙනු {count:N0} කි.")); return; }
        RequireConsent(Tr($"Replace the entire current database with this archive ({count:N0} entries)?\n\nMoneyFlow will first save a verified safety backup using the archive passphrase to\n{preferences.Folder}\n\nThe application will close after restoring.",
            $"දැනට ඇති මුළු දත්ත ගබඩාවම ගනුදෙනු {count:N0} ක් සහිත මෙම උපස්ථයෙන් ප්‍රතිස්ථාපනය කරන්නද?\n\nපළමුව උපස්ථ මුරපදයෙන් ආරක්ෂිත පිටපතක් මෙහි සුරකිනු ඇත.\n{preferences.Folder}\n\nඅවසන් වූ විට යෙදුම වැසෙයි."));
        if(!VerifyLocalDriveBeforeSwitch())return;
        var safety = UtilityWork("Saving current data and restoring…", () => Db.RestoreFromArchive(file, key, preferences.Folder));
        if(localBackup!=null && !FlushLocalBackup())
            Info(Tr("Restored locally. Drive backup is pending and will retry when you reopen the local workspace.",
                "දේශීය දත්ත ප්‍රතිසාධනය කළා. දේශීය ගිණුම නැවත විවෘත කළ විට Drive උපස්ථය නැවත උත්සාහ කරයි."));
        busy = true;
        Info(Tr($"Restored successfully. Reopen MoneyFlow to continue.\n\nSafety backup\n{safety}",
            $"ප්‍රතිසාධනය සාර්ථකයි. MoneyFlow නැවත විවෘත කරන්න.\n\nආරක්ෂිත පිටපත\n{safety}"));
        System.Windows.Application.Current.Shutdown();
    }

    void ShowBackup()
    {
        if(cloud!=null)
        {
            CloudPanel();
            Add(Card(Stack(Heading(Tr("Lock this device","මෙම උපාංගය අගුළු දමන්න")),
                Row(Btn(HasLock?Tr("Manage lock","අගුල සකසන්න"):Tr("Set password or PIN","මුරපදයක් හෝ PIN සකසන්න"),ChangeLock),
                    Btn("Check integrity",()=>{UtilityWork("Checking ledger…",()=>{Db.Verify();return true;});Info("Database and ledger checks passed.");})))));
            return;
        }
        if (demo) Add(Txt(Local("Sample workspace. Backups contain sample records. Restore is disabled in this workspace."), 14, Bad));
        if(!demo || smoke) LocalDrivePanel();
        Button RestoreButton(string caption, string? path)
        {
            var button = Btn(caption, () => OpenArchive(path, true));
            button.IsEnabled = !demo;
            return button;
        }
        var p = preferences;
        var schedule = p.BackupDays == 0 ? Tr("Off","අක්‍රියයි") : Tr($"Every {p.BackupDays} day(s) while open",$"යෙදුම විවෘත විට දින {p.BackupDays} කට වරක්");
        var lockState = HasLock ? Tr($"Locks after {p.IdleMinutes} min",$"මිනිත්තු {p.IdleMinutes} කින් අගුලු වැටේ") : Tr("Off","අක්‍රියයි");
        Add(Card(Stack(Heading(Tr("Encrypted backups", "සංකේතනය කළ උපස්ථ")),
            Txt(p.Folder, 14, Muted),
            Row(Btn(Tr("Back up now", "උපස්ථ කරන්න"), () => ConfigureBackups(false), true),
                Btn(Tr("Choose folder","ෆෝල්ඩරය තෝරන්න"), () =>
                {
                    var select = new OpenFolderDialog { InitialDirectory = p.Folder };
                    if (select.ShowDialog(this) != true) return;
                    SavePreferences(preferences with { Folder = select.FolderName, LastAuto = null });
                    nextCheck = default;
                    Refresh();
                }),
                Btn(Tr("Verify file","පරීක්ෂා කරන්න"), () => OpenArchive(null, false)), RestoreButton(Tr("Restore file","ප්‍රතිසාධනය කරන්න"), null)),
            Txt(Tr("Backups include the database and embedded receipts. Keep previously linked external files and the archive passphrase separately.",
                "උපස්ථයට දත්ත ගබඩාව සහ එහි සුරැකි රිසිට්පත් ඇතුළත් වේ. කලින් සම්බන්ධ කළ බාහිර ගොනු හා උපස්ථ මුරපදය වෙනම සුරකින්න."), 13, Muted))));
        var options = Row(Btn(p.BackupDays == 0 ? Tr("Set schedule","කාලසටහන සකසන්න") : Tr("Change schedule","කාලසටහන වෙනස් කරන්න"), () => ConfigureBackups(true)));
        if (p.BackupDays != 0) Append(options, [Btn(Tr("Turn off","අක්‍රිය කරන්න"), () =>
        {
            SavePreferences(preferences with { BackupDays = 0, AutoSecret = "" });
            Refresh();
        })], 0, 8);
        var protection = Row(Btn(HasLock ? Tr("Manage lock","අගුල සකසන්න") : Tr("Set password or PIN","මුරපදයක් හෝ PIN සකසන්න"), ChangeLock));
        if (HasLock) Append(protection, [Btn(Tr("Lock now","අගුලු දමන්න"), LockSession)], 0, 8);
        var security=Stack(Heading(Tr("App lock", "යෙදුම් අගුල")), Txt(lockState, 14, Muted), protection);
        if(HasLock)
        {
            var hello=Btn(p.AllowHello?Tr("Disable Windows Hello","Windows Hello අක්‍රිය කරන්න")
                :Tr("Enable Windows Hello","Windows Hello සක්‍රිය කරන්න"),ChangeHello);
            hello.IsEnabled=p.AllowHello;
            var availability=Txt("",13,Muted);
            Append(security,[Row(hello),availability],8,0);
            hello.Loaded+=async (_,_) =>
            {
                var status=await WindowsHello.Broker.CheckAsync();
                if(!hello.IsLoaded)return;
                hello.IsEnabled=p.AllowHello || status==ConsentStatus.Available;
                availability.Text=WindowsHello.Explain(status,Sinhala);
            };
        }
        Add(Pair(Card(Stack(Heading(Tr("Automatic backups","ස්වයංක්‍රීය උපස්ථ")), Txt(schedule, 14, Muted), options)),Card(security)));
        if (autoError != "") Add(Txt(Local(autoError), 14, Bad));
        var list = Stack(Heading(Tr("Backup history", "උපස්ථ ඉතිහාසය")));
        var files = Directory.Exists(p.Folder) ? new DirectoryInfo(p.Folder).GetFiles("MoneyFlow-*.mfb")
            .OrderByDescending(f => f.LastWriteTime).Take(30).ToArray() : [];
        if (files.Length == 0) Append(list, [Txt(Tr("No archives in this folder.","මෙම ෆෝල්ඩරයේ උපස්ථ නොමැත."), 14, Muted)], 10, 0);
        foreach (var info in files)
        {
            var label = $"{Stamp(info.LastWriteTime)}    ·    {(info.Name.Contains("-auto-") ? "Automatic" : "Manual")}    ·    {info.Length / 1024m:N1} KB";
            Append(list, [RuleLine(), Apart(Txt(label), Row(Btn(Tr("Verify","පරීක්ෂා කරන්න"), () => OpenArchive(info.FullName, false)),
                RestoreButton(Tr("Restore","ප්‍රතිසාධනය"), info.FullName)))], 10, 0);
        }
        Add(Card(list));
    }
}
