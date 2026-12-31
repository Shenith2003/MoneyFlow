using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    sealed record SecurityPreferences(string Folder, string AutoSecret = "", int BackupDays = 0,
        DateTime? LastAuto = null, DateTime? LastManual = null, byte[]? Verifier = null, int IdleMinutes = 5);
    SecurityPreferences preferences = null!;
    string preferencesFile = "";
    BackupVault vault = null!;
    bool HasLock => preferences?.Verifier != null;
    DateTime? LastBackup => new[] { preferences?.LastAuto, preferences?.LastManual }.Max();
    bool locked, autoRunning, busy, restoring;
    string autoError = "";
    DateTime nextCheck;
    long lastInput;
    readonly DispatcherTimer protectionTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    bool InitializeProtection(string databasePath)
    {
        vault = new BackupVault(databasePath);
        string location = Path.GetDirectoryName(databasePath)!;
        preferencesFile = Path.Combine(location, "security.dat");
        preferences = File.Exists(preferencesFile)
            ? JsonSerializer.Deserialize<SecurityPreferences>(ProtectedData.Unprotect(
                File.ReadAllBytes(preferencesFile), null, DataProtectionScope.CurrentUser)) ?? throw new InvalidDataException("Unreadable security preferences.")
            : new SecurityPreferences(Path.Combine(location, "Backups"));
        if (HasLock && !PromptUnlock()) return false;
        lastInput = Environment.TickCount64;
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

    void SavePreferences(SecurityPreferences changed)
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(changed);
        try
        {
            var encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            var tmp = preferencesFile + ".new";
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, preferencesFile, true);
            preferences = changed;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    void RecordInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is MouseButtonEventArgs or MouseWheelEventArgs or KeyEventArgs or TouchEventArgs)
            lastInput = Environment.TickCount64;
    }

    async void ProtectionTick(object? sender, EventArgs args)
    {
        if (locked || busy || restoring) return;
        if (HasLock && Environment.TickCount64 - lastInput >= preferences.IdleMinutes * 60_000L)
        {
            LockSession();
            return;
        }
        var p = preferences;
        if (autoRunning || p.BackupDays <= 0 || DateTime.Now < nextCheck || p.LastAuto?.AddDays(p.BackupDays) > DateTime.Now) return;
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

    PasswordBox SecretBox() => new() { MinHeight = 38, Padding = new Thickness(8), MaxLength = 512 };

    bool PromptUnlock()
    {
        var secret = SecretBox();
        var error = Txt("", 13, Bad);
        var window = new Window
        {
            Title = "MoneyFlow", Width = 410, ResizeMode = ResizeMode.NoResize, Background = Surface,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, SizeToContent = SizeToContent.Height,
            FontFamily = FontFamily
        };
        int attempts = 0;
        var unlock = new Button { Content = Tr("Unlock", "විවෘත කරන්න"), IsDefault = true,
            Background = Accent, Foreground = OnAccent, Style = (Style)FindResource("Action") };
        unlock.Click += async (_, e) =>
        {
            e.Handled = true;
            if (!unlock.IsEnabled) return;
            if (AppCredential.Verify(secret.Password, preferences.Verifier!)) { window.DialogResult = true; return; }
            secret.Clear();
            unlock.IsEnabled = false;
            int seconds = Math.Min(30, 1 << Math.Min(5, attempts++));
            error.Text = Tr($"Incorrect credential. Try again in {seconds} s.", $"මුරපදය වැරදියි. තත්පර {seconds} කින් යළි උත්සාහ කරන්න.");
            await Task.Delay(seconds * 1000);
            unlock.IsEnabled = true;
            error.Text = "";
            secret.Focus();
        };
        var quit = Btn(Tr("Exit", "පිටවන්න"), () => window.DialogResult = false);
        var content = Stack(Txt("MoneyFlow", 24, Ink, FontWeights.SemiBold), Field(Tr("Password or PIN", "මුරපදය හෝ PIN"), secret), error, Row(unlock, quit));
        content.Margin = new Thickness(26);
        window.Content = content;
        window.Loaded += (_, _) => secret.Focus();
        return window.ShowDialog() == true;
    }

    void LockSession()
    {
        if (locked || !HasLock) return;
        locked = true;
        var windows = System.Windows.Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible).ToArray();
        foreach (var window in windows) window.Opacity = 0;
        if (!PromptUnlock()) { System.Windows.Application.Current.Shutdown(); return; }
        foreach (var window in windows) window.Opacity = 1;
        lastInput = Environment.TickCount64;
        locked = false;
    }

    void ChangeLock()
    {
        var current = SecretBox();
        var next = SecretBox();
        var repeat = SecretBox();
        var time = Pick(new[] { 1, 2, 5, 10, 15, 30, 60 }, preferences.IdleMinutes);
        var fields = Stack(Txt(Tr("Choose a password of 12+ characters or a PIN of 6+ digits. This protects the app interface. Use Windows drive encryption for the database.",
            "අවම වශයෙන් අක්ෂර 12ක මුරපදයක් හෝ ඉලක්කම් 6ක PIN අංකයක් තෝරන්න. මෙය යෙදුමට පිවිසීම පාලනය කරයි. දත්ත ගබඩාව සඳහා Windows ධාවක සංකේතනය භාවිත කරන්න."), 14, Muted));
        if (HasLock)
            Append(fields, [Field(Tr("Current password or PIN","වත්මන් මුරපදය හෝ PIN"), current),
                Txt(Tr("Leave both new fields blank to keep the current lock.","වත්මන් මුරපදය තබා ගැනීමට නව කොටස් දෙකම හිස්ව තබන්න."), 13, Muted)], 10, 0);
        var disable = Check(Tr("Remove app lock","අගුල ඉවත් කරන්න"), false);
        Append(fields, [Field(Tr("New password or PIN","නව මුරපදය හෝ PIN"), next), Field(Tr("Repeat","නැවත ඇතුළු කරන්න"), repeat),
            Field(Tr("Minutes before idle lock","අගුලු දැමීමට පෙර මිනිත්තු"), time)], 10, 0);
        if (HasLock) Append(fields, [disable], 10, 0);
        if (Dialog(Tr("App lock", "යෙදුම් අගුල"), fields, () =>
        {
            if (HasLock && !AppCredential.Verify(current.Password, preferences.Verifier!))
                throw new ArgumentException("Incorrect current password or PIN.");
            if (next.Password != repeat.Password) throw new ArgumentException("The new credentials differ.");
            var verifier = disable.IsChecked == true ? null : next.Password == "" && HasLock ? preferences.Verifier : AppCredential.Create(next.Password);
            SavePreferences(preferences with { Verifier = verifier, IdleMinutes = (int)time.SelectedItem });
        })) Refresh();
    }

    T UtilityWork<T>(string label, Func<T> work)
    {
        var progress = new Window
        {
            Owner = Host, WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 400, ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height, Background = Surface, Title = "MoneyFlow",
            Content = Card(Stack(Heading(label), new ProgressBar { IsIndeterminate = true, Height = 5 }))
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
        var first = SecretBox();
        var repeat = SecretBox();
        var frequency = Pick(new[] { 1, 3, 7, 14, 30 }, preferences.BackupDays);
        var fields = Stack(Txt(schedule
            ? Tr("Windows protects the saved passphrase under your user account. Keep a separate copy to restore on another PC.",
                "Windows මඟින් සුරැකි මුරපදය ඔබේ ගිණුම යටතේ ආරක්ෂා කරයි. වෙනත් පරිගණකයක භාවිතයට පිටපතක් වෙනම තබාගන්න.")
            : Tr("Choose at least 12 characters. Save this passphrase separately. Lost backup passphrases cannot be recovered.",
                "අවම වශයෙන් අක්ෂර 12ක් තෝරන්න. මුරපදය වෙනම සුරකින්න. නැතිවූ උපස්ථ මුරපදයක් නැවත ලබාගත නොහැක."), 14, Muted),
            Field(Tr("Backup passphrase","උපස්ථ මුරපදය"), first), Field(Tr("Repeat passphrase","මුරපදය නැවත ඇතුළු කරන්න"), repeat));
        if (schedule) Append(fields, [Field(Tr("Interval in days","දින ගණන"), frequency)], 12, 0);
        if (!Dialog(schedule ? Tr("Automatic backups","ස්වයංක්‍රීය උපස්ථ") : Tr("Encrypted backup","සංකේතනය කළ උපස්ථය"), fields, () =>
        {
            BackupVault.ValidatePassword(first.Password);
            if (first.Password != repeat.Password) throw new ArgumentException("Passphrases differ.");
        }, schedule ? Tr("Enable and back up","සක්‍රිය කර උපස්ථ කරන්න") : Tr("Create backup","උපස්ථය සාදන්න"))) return;
        string password = first.Password;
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
        var password = SecretBox();
        if (!Dialog(Tr("Verify backup","උපස්ථය පරීක්ෂා කරන්න"), Stack(Txt(Path.GetFileName(file), 13, Muted),
            Field(Tr("Archive passphrase","උපස්ථ මුරපදය"), password)),
            () => BackupVault.ValidatePassword(password.Password), Tr("Verify","පරීක්ෂා කරන්න"))) return;
        string key = password.Password;
        // Keep the reviewed file unchanged until the user finishes consent and
        // restoration. The vault reads through separate, read-shared handles.
        using var reviewed = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        long count = UtilityWork("Checking archive integrity…", () => vault.Verify(file, key));
        if (!restore) { Info(Tr($"Integrity verified. {count:N0} ledger transactions.", $"උපස්ථය තහවුරු කරන ලදි. ගනුදෙනු {count:N0} කි.")); return; }
        RequireConsent(Tr($"Replace the entire current database with this archive ({count:N0} entries)?\n\nMoneyFlow will first save a verified safety backup using the archive passphrase to\n{preferences.Folder}\n\nThe application will close after restoring.",
            $"දැනට ඇති මුළු දත්ත ගබඩාවම ගනුදෙනු {count:N0} ක් සහිත මෙම උපස්ථයෙන් ප්‍රතිස්ථාපනය කරන්නද?\n\nපළමුව උපස්ථ මුරපදයෙන් ආරක්ෂිත පිටපතක් මෙහි සුරකිනු ඇත.\n{preferences.Folder}\n\nඅවසන් වූ විට යෙදුම වැසෙයි."));
        var safety = UtilityWork("Saving current data and restoring…", () => vault.Restore(file, key, preferences.Folder));
        busy = true;
        Info(Tr($"Restored successfully. Reopen MoneyFlow to continue.\n\nSafety backup\n{safety}",
            $"ප්‍රතිසාධනය සාර්ථකයි. MoneyFlow නැවත විවෘත කරන්න.\n\nආරක්ෂිත පිටපත\n{safety}"));
        System.Windows.Application.Current.Shutdown();
    }

    void ShowBackup()
    {
        if (demo) Add(Txt("Sample workspace. Backups contain sample records. Restore is disabled in this workspace.", 14, Bad));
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
            Txt(Tr("Each backup includes the SQLite database. Keep external receipt files and your archive passphrase separately.",
                "සෑම උපස්ථයකම SQLite දත්ත ගබඩාව අඩංගුය. රිසිට්පත් ගොනු සහ මුරපදය වෙනම සුරකින්න."), 13, Muted))));
        var options = Row(Btn(p.BackupDays == 0 ? Tr("Set schedule","කාලසටහන සකසන්න") : Tr("Change schedule","කාලසටහන වෙනස් කරන්න"), () => ConfigureBackups(true)));
        if (p.BackupDays != 0) Append(options, [Btn(Tr("Turn off","අක්‍රිය කරන්න"), () =>
        {
            SavePreferences(preferences with { BackupDays = 0, AutoSecret = "" });
            Refresh();
        })], 0, 8);
        var protection = Row(Btn(HasLock ? Tr("Manage lock","අගුල සකසන්න") : Tr("Set password or PIN","මුරපදයක් හෝ PIN සකසන්න"), ChangeLock));
        if (HasLock) Append(protection, [Btn(Tr("Lock now","අගුලු දමන්න"), LockSession)], 0, 8);
        Add(Pair(Card(Stack(Heading(Tr("Automatic backups","ස්වයංක්‍රීය උපස්ථ")), Txt(schedule, 14, Muted), options)),
            Card(Stack(Heading(Tr("App lock", "යෙදුම් අගුල")), Txt(lockState, 14, Muted), protection))));
        if (autoError != "") Add(Txt(autoError, 14, Bad));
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
