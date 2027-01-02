using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

internal sealed record CloudAccess(GoogleAccount Account, GoogleIdentity Identity, ICloudDrive Drive,
    CloudWorkspace Store, Ledger Ledger, string ProtectionPath, MainWindow.StartupTicket Ticket);

public partial class MainWindow
{
    internal static readonly string CloudSettings = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MoneyFlow Cloud");
    static string CloudDefault => Path.Combine(CloudSettings,"use-drive");
    internal static bool PreferDrive => File.Exists(CloudDefault);
    static void RememberDrive(bool enabled)
    {
        if (!enabled) { File.Delete(CloudDefault); return; }
        Directory.CreateDirectory(CloudSettings);
        File.WriteAllText(CloudDefault,"1");
    }

    CloudAccess? cloud;
    volatile bool requiresSync;
    string syncProblem="";
    bool checkingDrive;

    T Remote<T>(string title,Func<CancellationToken,Task<T>> work)
    {
        T Run()
        {
            using var timer=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try { return work(timer.Token).GetAwaiter().GetResult(); }
            catch(OperationCanceledException) { throw new TimeoutException(Tr("Operation cancelled or timed out. Check Drive before retrying.",
                "ක්‍රියාව නතර විය හෝ කාලය ඉකුත් විය. නැවත උත්සාහයට පෙර Drive බලන්න.")); }
        }
        return Dispatcher.CheckAccess() ? UtilityWork(title,Run) : Run();
    }

    string FailureText(Exception ex) => ex switch
    {
        DriveException {Failure:DriveFailure.Quota} => Tr("Drive storage or request quota reached. Check space or retry later.",
            "Drive ඉඩ හෝ ඉල්ලීම් සීමාව ඉක්මවා ඇත. ඉඩ බලන්න හෝ පසුව උත්සාහ කරන්න."),
        DriveException {Failure:DriveFailure.Conflict} => Tr("A newer or competing copy exists. Sync now or reopen to review versions.",
            "නව හෝ ගැටෙන පිටපතක් ඇත. සමමුහුර්ත කරන්න හෝ නැවත විවෘත කර පිටපත් සසඳන්න."),
        DriveException {Failure:DriveFailure.Authorization} => Tr("Reconnect the original Google account.","මුල් Google ගිණුම නැවත සම්බන්ධ කරන්න."),
        HttpRequestException or DriveException {Failure:DriveFailure.Offline} =>
            Tr("Google Drive is offline. Check your connection.","Google Drive සම්බන්ධතාවය පරීක්ෂා කරන්න."),
        InvalidDataException => Tr("Could not verify this copy. Check the Google account, passphrase or recovery key.",
            "පිටපත තහවුරු කළ නොහැක. ගිණුම, මුරපදය හෝ ප්‍රතිසාධන යතුර බලන්න."),
        _ => ex.Message
    };
    string SummaryText(CloudReview review) =>
        $"{Tr("Profiles","පැතිකඩ")}  {review.Profiles:N0}    ·    {Tr("Accounts","ගිණුම්")}  {review.Accounts:N0}    ·    {Tr("Journals","ගනුදෙනු")}  {review.Journals:N0}\n"+
        $"{Tr("Net balances","ශුද්ධ ශේෂ")}   {review.Balances}\nSHA-256   {review.Checksum[..16]}…";
    string CloudTitle => Tr("Cloud & account","වලාකුළ හා ගිණුම");
    string CheckingDrive => Tr("Checking Google Drive…","Google Drive පරීක්ෂා කරමින්…");
    string SavingDrive => Tr("Encrypting and verifying on Drive…","සංකේතනය කර Drive හි තහවුරු කරමින්…");

    // This picker uses only a disposable in-memory Ledger until the user
    // chooses a workspace. An existing local ledger is never auto-imported.
    internal (bool Local,CloudAccess? Access) ChooseStorage(bool localExists,string? smokeFolder=null)
    {
        bool local=false;
        CloudAccess? access=null;
        var auth=new GoogleAccount(smokeFolder ?? CloudSettings);
        Title="MoneyFlow  ·  Google Drive";
        Width=Math.Min(990,SystemParameters.WorkArea.Width);
        Height=Math.Min(605,SystemParameters.WorkArea.Height);
        MinHeight=Math.Min(485,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(520,SystemParameters.WorkArea.Width);
        navHost.Visibility=headerHost.Visibility=Visibility.Collapsed;
        ApplyTheme();
        void SelectLocal()
        {
            if(!localExists) RequireConsent(Tr("Create an encrypted financial database on this PC?","මෙම පරිගණකයේ සංකේතනය කළ දත්ත ගබඩාවක් සාදන්නද?"));
            if(smokeFolder==null && PreferDrive && Confirm(Tr("Open locally by default next time? Settings can reconnect to Drive.",
                "ඊළඟ වර දේශීයව විවෘත කරන්නද? සැකසුම් හරහා Drive නැවත සම්බන්ධ කළ හැක."))) RememberDrive(false);
            local=true;
        }
        void Render()
        {
            Body.Children.Clear();
            var intro=Stack(Logo(),Pill("Google Drive   /   MoneyFlow"),
                Txt(Tr("Your accounts,\non your Drive.","ඔබේ ගිණුම්,\nඔබේ Drive එකේ."),31,Brushes.White,FontWeights.SemiBold),
                Txt(Tr("Encrypted before upload. No local financial database in Cloud Mode.",
                    "උඩුගත කිරීමට පෙර සංකේතනය වේ. Cloud ක්‍රමයේ ගිණුම් දත්ත මෙම පරිගණකයේ ගබඩා නොවේ."),15,Paint("#D3EAE3")));
            intro.Margin=new Thickness(26,32,26,38);
            var status=Txt(auth.Connected ? Tr("Saved sign-in available","පිවිසුම සුරැකී ඇත") :
                auth.Configured ? Tr("MoneyFlow client ready","MoneyFlow සම්බන්ධතාවය සූදානම්") :
                Tr("Set up this PC","මෙම පරිගණකය සකසන්න"),18,Ink,FontWeights.SemiBold);
            var pane=Stack(status,Txt(auth.Configured ?
                Tr("Google opens in your browser. For a passkey, choose Try another way → Use your passkey when Google asks you to sign in.",
                   "Google පිවිසීමේදී බ්‍රවුසරයේ Try another way → Use your passkey තෝරා ඔබේ passkey එක භාවිත කරන්න.") :
                Tr("Import the Desktop client JSON for your dedicated MoneyFlow project. Follow the Google Drive guide in the program folder.",
                   "MoneyFlow සඳහා සැකසූ Desktop client JSON තෝරන්න. වැඩසටහන් ෆෝල්ඩරයේ Google Drive උපදෙස් බලන්න."),14,Muted));
            if(auth.Configured)
                Append(pane,[Btn(auth.Connected?Tr("Continue with Google","Google සමඟ ඉදිරියට"):Tr("Sign in with Google","Google වෙත පිවිසෙන්න"),()=>
                {
                    try
                    {
                        access=Connect(auth,null,openExistingLocal:localExists ? SelectLocal : null);
                        if(access!=null || local) DialogResult=true;
                    }
                    catch(Exception ex){ Info(FailureText(ex)); }
                    finally { if(access==null && !local) Render(); }
                },true)],12,0);
            if(auth.Configured && smokeFolder==null) Append(pane,[PasskeyButton()],8,0);
            if(auth.Connected)
                Append(pane,[Btn(Tr("Recover a Drive version","Drive පිටපතක් ප්‍රතිසාධනය කරන්න"),()=>
                {
                    try { access=Connect(auth,null,true); if(access!=null) DialogResult=true; }
                    catch(Exception ex){Info(FailureText(ex));}
                })],10,0);
            if(!auth.Connected)
                Append(pane,[Btn(Tr("Select Desktop client JSON","Desktop client JSON තෝරන්න"),()=>
                {
                    var select=new OpenFileDialog { Filter="Desktop OAuth client (*.json)|*.json",AddToRecent=false };
                    if(select.ShowDialog(this)!=true)return;
                    auth.Configure(select.FileName);
                    Render();
                },!auth.Configured)],10,0);
            else Append(pane,[Btn(Tr("Disconnect / switch account","විසන්ධි කරන්න / ගිණුම මාරු කරන්න"),()=>
                { try { DisconnectGoogle(auth); } finally { Render(); } })],10,0);
            Append(pane,[RuleLine(),Txt(Tr("Local workspaces stay separate. Nothing moves without your approval.",
                "දේශීය ගිණුම් වෙන්ව තබයි. ඔබේ අවසරයෙන් පමණක් දත්ත මාරු වේ."),13,Muted),
                Btn(localExists?Tr("Open existing local workspace","පවතින දේශීය ගිණුම විවෘත කරන්න"):Tr("Use local storage instead","දේශීය ගබඩාව භාවිත කරන්න"),()=>
                {
                    SelectLocal();
                    DialogResult=true;
                })],14,0);
            var layout=Stack(Apart(Heading(CloudTitle),Btn(Sinhala?"English":"සිංහල",()=>{vm.Sinhala=!Sinhala;Render();})),
                Columns([1,1.2],Hero(intro),Card(pane)));
            layout.Margin=new Thickness(0,40,0,12);layout.MaxWidth=940;
            Add(layout);
        }
        Render();
        if(smokeFolder!=null)
        {
            Loaded+=async (_,_)=>{
                foreach(var si in new[]{false,true})
                {
                    vm.Sinhala=si; Render();
                    await Dispatcher.InvokeAsync(()=>UpdateLayout(),DispatcherPriority.ApplicationIdle);
                    var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)main.ActualWidth,(int)main.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bitmap.Render(main);
                    var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using var file=File.Create(Path.Combine(smokeFolder,si?"si-Drive.png":"Drive.png"));
                    encoder.Save(file);
                }
                DialogResult=false;
            };
        }
        ShowDialog();
        return (local,access);
    }

    void DisconnectGoogle(GoogleAccount auth)
    {
        Remote(Tr("Signing out…","ඉවත් වෙමින්…"),async ct=>{await auth.DisconnectAsync(ct);return true;});
    }

    string? AskCloudSecret(bool create)
    {
        var first=SecretBox(archive:true);
        var second=SecretBox(archive:true);
        var pane=Stack(Txt(create?
            Tr("Choose a private passphrase of at least 12 characters. Save it separately. Google cannot reset it.",
                "අවම අක්ෂර 12ක පෞද්ගලික මුරපදයක් වෙනම සුරකින්න. Google වෙතින් එය නැවත ලබාගත නොහැක.") :
            Tr("Use the passphrase or recovery key you saved when setting up MoneyFlow.",
                "ඔබ සුරැකි මුරපදය හෝ ප්‍රතිසාධන යතුර භාවිත කරන්න."),14,Muted),
            Field(create?Tr("New passphrase","නව මුරපදය"):Tr("Passphrase or recovery key","මුරපදය හෝ ප්‍රතිසාධන යතුර"),first));
        if(create) Append(pane,[Field(Tr("Repeat passphrase","මුරපදය නැවත ඇතුළු කරන්න"),second)],10,0);
        try
        {
            if(!Dialog(CloudTitle,pane,()=>{
                BackupVault.ValidatePassword(first.Password);
                if(create && (first.Password!=second.Password || first.Password.StartsWith("MFKEY1-",StringComparison.Ordinal)))
                    throw new ArgumentException(Tr("Match the passphrases and avoid the recovery key prefix.","මුරපද ගළපන්න. යතුරේ උපසර්ගය භාවිත නොකරන්න."));
            },Tr("Continue","ඉදිරියට"))) return null;
            return first.Password;
        }
        finally { first.Clear();second.Clear(); }
    }

    CloudAccess? Connect(GoogleAccount auth,Ledger? migrate,bool recover=false,Action? openExistingLocal=null)
    {
        var who=Remote(Tr("Continue in your browser…","බ්‍රවුසරයෙන් ඉදිරියට යන්න…"),
            ct=>auth.Connected?auth.ResumeAsync(ct):auth.ConnectAsync(ct));
        var location=Path.Combine(CloudSettings,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("MoneyFlow/v1/"+who.Subject))));
        Directory.CreateDirectory(location);
        var protection=Path.Combine(location,"cloud-session");
        var ticket=VerifyStartupLock(protection);
        if(ticket==null) return null;
        WarnInterruptedCloudSave(protection);
        var drive=new GoogleDrive(ct=>auth.GetAccessTokenAsync(who.Subject,ct));
        var store=new CloudWorkspace(drive,who.Subject);
        Ledger? opened=null;
        bool transferred=false;
        try
        {
            var versions=Remote(CheckingDrive,store.VersionsAsync);
            var heads=store.Heads(versions);
            if(migrate!=null && heads.Length!=0)
                throw new InvalidOperationException(Tr("This account already has MoneyFlow data. Open it instead. Migration only uses an empty Drive workspace.",
                    "මෙම ගිණුමේ MoneyFlow දත්ත තිබේ. ඒවා විවෘත කරන්න. මාරු කළ හැක්කේ හිස් ඉඩකට පමණි."));
            if(migrate!=null && (Private || locked || autoRunning)) throw new InvalidOperationException(
                Tr("Close privacy mode and wait for backups to finish.","පෞද්ගලික මාදිලිය ඉවත් කර උපස්ථ අවසන් වන තෙක් සිටින්න."));
            if(recover && heads.Length==0) throw new InvalidDataException();
            if(heads.Length==0 && openExistingLocal!=null)
            {
                // Return through normal local startup, including its lock. Migration
                // remains a separate, explicit action in the unlocked workspace.
                var choice=Pick(new[]{
                    Tr("Open existing local workspace","පවතින දේශීය ගිණුම විවෘත කරන්න"),
                    Tr("Create a separate empty Drive workspace","Drive හි වෙනම හිස් ගිණුමක් සාදන්න")});
                if(!Dialog(Tr("Your Drive workspace is empty","Drive හි තවම ගිණුම් දත්ත නැහැ"),
                    Stack(Pill(who.Email),
                        Txt(Tr("For automatic Drive backups, open your local workspace and choose Backup & restore → Enable Drive backup. To switch to cloud storage, use Settings → Review migration. Backups stay separate.",
                            "ස්වයංක්‍රීය උපස්ථ සඳහා දේශීය ගිණුම විවෘත කර උපස්ථ හා ප්‍රතිසාධනය → Drive උපස්ථ සක්‍රිය කරන්න තෝරන්න. වලාකුළට මාරු වීමට සැකසුම් → දත්ත මාරුව බලන්න තෝරන්න. උපස්ථ වෙනම පවතී.")),
                        Txt(Tr("Creating a separate workspace here prevents later migration to this Google account. The local records stay on this PC.",
                            "මෙහි වෙනම ගිණුමක් සෑදූ පසු මෙම Google ගිණුමට දේශීය දත්ත මාරු කළ නොහැක. මුල් දත්ත මෙම පරිගණකයේ පවතී."),14,Bad),
                        Field(Tr("Choose how to continue","ඉදිරියට යන ආකාරය තෝරන්න"),choice)),
                    ()=>{},Tr("Continue","ඉදිරියට"),620)) return null;
                if(choice.SelectedIndex!=1)
                {
                    openExistingLocal();
                    return null;
                }
            }
            if(heads.Length>1 || recover)
            {
                if(heads.Length>1) Info(Tr("Two devices saved different versions. Compare them and explicitly choose the version to keep as current. Previous versions remain in history.",
                    "උපාංග දෙකක වෙනස් පිටපත් ඇත. ඒවා සසඳා වත්මන් පිටපත තෝරන්න. කලින් පිටපත් ඉතිහාසයේ පවතී."));
                opened=ChooseRevision(store,versions,who.Email,protection);
                if(opened==null) return null;
            }
            else
            {
                if(!Confirm(who.Email+"\n\n"+(heads.Length==0 ?
                    Tr("Set up encrypted MoneyFlow storage in this Google account? Keep your passphrase and recovery key separately.",
                    "මෙම Google ගිණුමේ සංකේතනය කළ MoneyFlow ගබඩාව සකසන්නද? මුරපදය හා යතුර වෙනම සුරකින්න.") :
                    Tr("Open the encrypted workspace for this account?","මෙම ගිණුමේ සංකේතනය කළ දත්ත විවෘත කරන්නද?")))) return null;
                var shortcut=new DriveUnlock(CloudSettings,who.Subject);
                var useHello=heads.Length==1 && shortcut.Enabled && Confirm(
                    Tr("Use Windows Hello to unlock Drive on this PC? Choose No to enter your passphrase or recovery key.",
                        "Windows Hello මඟින් Drive විවෘත කරන්නද? මුරපදය හෝ යතුර ඇතුළු කිරීමට No තෝරන්න."));
                var secret=useHello?ReadHelloKey(shortcut):null;
                var usingKey=secret!=null;
                secret??=AskCloudSecret(heads.Length==0);
                if(secret==null || locked) return null;
                if(migrate!=null)
                {
                    var image=UtilityWork(Tr("Reviewing local records…","දේශීය දත්ත පරීක්ෂා කරමින්…"),migrate.ExportImage);
                    try
                    {
                        using var preview=Ledger.CreateMemory(image);
                        var counts=CloudReview.Inspect(preview);
                        if(locked || !Dialog(Tr("Review migration","මාරුව තහවුරු කරන්න"),
                            Stack(Pill(who.Email),Txt(SummaryText(counts),15),Txt($"{image.Length/1048576d:N2} MiB",13,Muted),
                            Txt(Tr("Copy all profiles, embedded receipts, settings and journals to this private Drive. The original local workspace and its backups stay unchanged. External files are not copied.",
                                "සියලු පැතිකඩ, ඇතුළත් රිසිට්පත්, සැකසුම් සහ ගනුදෙනු මෙම Drive එකට පිටපත් කරයි. මුල් දේශීය ගොනු හා උපස්ථ වෙනස් නොවේ. බාහිර ගොනු පිටපත් නොවේ."),14,Muted)),
                            ()=>{},Tr("Encrypt & migrate","සංකේතනය කර මාරු කරන්න"),610) || locked) return null;
                        opened=PublishToDrive(protection,()=>Remote(SavingDrive,ct=>store.MigrateAsync(image,secret,ct)));
                        if(CloudReview.Inspect(opened)!=counts)throw new InvalidDataException();
                        Info(Tr("Drive restore verified. All counts, balances and the snapshot checksum agree. Your original is unchanged.",
                            "නැවත ලබාගත් පිටපතේ ගණන්, ශේෂ හා පරීක්ෂණ අගය ගැළපේ. මුල් පිටපත වෙනස් වී නැහැ."));
                    }
                    finally { CryptographicOperations.ZeroMemory(image); }
                }
                else if(heads.Length==0)
                    opened=PublishToDrive(protection,()=>Remote(SavingDrive,ct=>store.OpenAsync(secret,ct)));
                else
                {
                    try { opened=Remote(CheckingDrive,ct=>store.OpenExistingAsync(secret,ct)); }
                    catch(InvalidDataException) when(usingKey)
                    {
                        Info(Tr("The saved key could not unlock this version. Enter your passphrase or recovery key.",
                            "සුරැකි යතුරෙන් මෙම පිටපත විවෘත කළ නොහැක. මුරපදය හෝ යතුර ඇතුළු කරන්න."));
                        secret=AskCloudSecret(false);
                        if(secret==null || locked)return null;
                        opened=Remote(CheckingDrive,ct=>store.OpenExistingAsync(secret,ct));
                    }
                }
                if(heads.Length==0 && !locked) ShowRecovery(store);
            }
            RememberDrive(true);
            transferred=true;
            return new(auth,who,drive,store,opened,protection,ticket);
        }
        finally { if(!transferred){opened?.Dispose();store.Dispose();} }
    }
    void ShowRecovery(CloudWorkspace store)
    {
        if(locked || Private) return;
        var value=Box(store.RecoveryKey);
        value.IsReadOnly=true;
        try
        {
            Dialog(Tr("Save your recovery key","ප්‍රතිසාධන යතුර සුරකින්න"),
                Stack(Txt(Tr("Keep this key in a password manager separate from Drive. It unlocks this account’s cloud copies. We cannot replace a lost key or passphrase.",
                    "මෙම යතුර Drive වෙතින් වෙන්ව මුරපද කළමනාකරුවක තබන්න. යතුර සහ මුරපදය දෙකම අහිමි වුවහොත් නැවත ලබාදීමට අපට නොහැක.")),value),width:650);
        }
        finally { value.Clear(); }
    }

    Ledger? ChooseRevision(CloudWorkspace store,IReadOnlyList<CloudFile> files,string email,string protection)
    {
        var heads=store.Heads(files);
        var picker=Pick(files.Select((f,i)=>$"{i+1}   ·   {f.Created.LocalDateTime:g}   ·   {f.Size/1048576d:N2} MiB"+
            (heads.Contains(f)?"   •   "+Tr("Current","වත්මන්"):"")).ToList());
        var preview=Txt("",14,Muted);
        CloudFile? selected=null;
        string? secret=null;
        var view=Btn(Tr("Preview selected version","තේරූ පිටපත බලන්න"),()=>
        {
            selected=null;
            if(picker.SelectedIndex<0)return;
            var file=files[picker.SelectedIndex];
            secret=AskCloudSecret(false);
            if(secret==null)return;
            using var copy=Remote(CheckingDrive,ct=>store.ReviewAsync(file,secret,ct));
            preview.Text=SummaryText(CloudReview.Inspect(copy));
            selected=file;
        });
        picker.SelectionChanged+=(_,_)=>{selected=null;preview.Text="";};
        if(!Dialog(Tr("Drive version history","Drive පිටපත් ඉතිහාසය"),
            Stack(Pill(email),picker,Row(view),preview,Txt(Tr("Restore the selected version as a new copy. This replaces the active view for all devices. Nothing is merged.",
                "තේරූ පිටපත නව පිටපතක් ලෙස තබයි. එය සියලු උපාංගවල වත්මන් දත්ත වෙනුවට යෙදේ. දත්ත ඒකාබද්ධ නොවේ."),13,Muted)),
            ()=>{
                if(selected==null) throw new ArgumentException(Tr("Preview this version first.","පළමුව පිටපත බලන්න."));
                RequireConsent(Tr("Use this version for the entire account?","මෙම පිටපත මුළු ගිණුමටම යොදන්නද?"));
            },Tr("Restore as new version","නව පිටපතක් ලෙස යොදන්න"),660) || locked) return null;
        return PublishToDrive(protection,()=>Remote(SavingDrive,ct=>store.RestoreAsync(selected!,heads,secret!,ct)));
    }

    internal void AttachCloud(CloudAccess access)
    {
        cloud=access;
        Title="MoneyFlow  ·  Google Drive";
        Db.CommitCloud=image=>SaveCloudEdit(access,image);
        var retry=new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromSeconds(5) };
        retry.Tick+=async (_,_)=>await RetryCloudSaveAsync();
        if(!smoke) retry.Start();
        var watch=new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromMinutes(2) };
        watch.Tick+=async (_,_)=>{
            if(!IsActive || busy || locked || checkingDrive || requiresSync || CloudSavePending || OwnedWindows.Count>0 || !IsVisible)return;
            var version=access.Store.LastVerified;
            checkingDrive=true;
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
                var same=await access.Store.UpToDateAsync(timeout.Token);
                if(cloudClosed || busy || requiresSync || CloudSavePending || version!=access.Store.LastVerified)return;
                if(same) syncProblem="";
                else if(IsVisible && !locked)
                {
                    requiresSync=true;
                    syncProblem=Tr("A different version is on Drive. Sync before editing.","Drive හි වෙනස් පිටපතක් ඇත. සංස්කරණයට පෙර සමමුහුර්ත කරන්න.");
                    Title="MoneyFlow  ·  "+syncProblem;
                    if(IsActive && OwnedWindows.Count==0 && !Private &&
                        (vm.Page=="Dashboard" || Confirm(syncProblem+"\n\n"+Tr("Load now?","දැන් ලබාගන්නද?")))) SyncDrive();
                }
            }
            catch(Exception ex) { if(!requiresSync && !CloudSavePending)syncProblem=FailureText(ex); }
            finally { checkingDrive=false; UpdateCloudStatus(); }
        };
        if(!smoke) watch.Start();
        Closing+=CloudClosing;
        Closed+=(_,_)=>{
            cloudClosed=true;
            watch.Stop();retry.Stop();
            retryCancellation?.Cancel();
            verifiedCloudEdit?.Dispose();
            access.Store.Dispose();Db.Dispose();
            queuedCloudEdit=null;
        };
    }

    void AdoptCloud(Ledger copy)
    {
        Db.AdoptVerified(copy);
        requiresSync=false;syncProblem="";
        vm.Load();ApplyTheme();
        Title="MoneyFlow  ·  Google Drive";
        if(Db.Profiles().Count==0) Welcome(); else Go("Dashboard");
    }
    void SyncDrive()
    {
        if(cloud==null || locked || busy || retryingCloudSave)return;
        try
        {
            verifiedCloudEdit??=Remote(CheckingDrive,ct=>ResumeCloudSaveAsync(cloud,ct));
            ApplyVerifiedEdit(cloud);
            Info(Tr("Drive copy verified and loaded.","Drive පිටපත තහවුරු කර විවෘත කළා."));
        }
        catch(Exception ex)
        {
            CloudSaveFailed(ex);Info(syncProblem);
        }
    }

    void DriveBackup()
    {
        if(cloud==null || locked || busy)return;
        var snapshot=Db.ExportImage();
        try { Db.CommitCloud!(snapshot); }
        finally { CryptographicOperations.ZeroMemory(snapshot); }
        Info(Tr("Drive backup verified.","Drive උපස්ථය තහවුරු කළා."));
    }

    void ConfigureCloud(bool migrate)
    {
        if(!VerifyLocalDriveBeforeSwitch())return;
        var auth=new GoogleAccount(CloudSettings);
        if(!auth.Configured)
        {
            var picker=new OpenFileDialog{Filter="MoneyFlow Desktop OAuth client (*.json)|*.json",AddToRecent=false};
            if(picker.ShowDialog(this)!=true)return;
            auth.Configure(picker.FileName);
        }
        if(!migrate)
        {
            if(Confirm(Tr("Open the cloud sign-in screen on restart? Local records stay here.",
                "නැවත විවෘත කරන විට Google පිවිසුම පෙන්වන්නද? දේශීය දත්ත මෙහි පවතී.")))
            { RememberDrive(true);RestartWorkspace(); }
            return;
        }
        if(HasLock && !PromptUnlock())return;
        var migrated=Connect(auth,Db);
        if(migrated==null)return;
        migrated.Store.Dispose();
        migrated.Ledger.Dispose();
        RestartWorkspace();
    }
    void RestartWorkspace()
    {
        ((App)System.Windows.Application.Current).Restart=true;
        Close();
        if(IsVisible)((App)System.Windows.Application.Current).Restart=false;
    }
    void SignOutCloud()
    {
        if(cloud==null || busy || checkingDrive)return;
        if(CloudSavePending)
        {
            Info(Tr("An upload is unconfirmed. Use Sync now before disconnecting. If you close MoneyFlow without syncing, you may lose the pending change.",
                "උඩුගත කිරීම තහවුරු වී නැහැ. විසන්ධි කිරීමට පෙර දැන් සමමුහුර්ත කරන්න තෝරන්න. සමමුහුර්ත නොකර MoneyFlow වැසුවොත් එම වෙනස නැති විය හැක."));
            return;
        }
        RequireConsent(Tr("Disconnect Google on this PC and return to sign-in? Drive copies will remain.",
            "මෙම පරිගණකයේ Google විසන්ධි කර පිවිසුමට යන්නද? Drive පිටපත් ඉතිරි වේ."));
        if(!PreferDrive) RememberDrive(true);
        try { DisconnectGoogle(cloud.Account); }
        catch(Exception ex){Info(FailureText(ex));}
        if(!cloud.Account.Connected)RestartWorkspace();
    }

    void ExportCloud()
    {
        if(cloud==null || locked || requiresSync)return;
        var dialog=new SaveFileDialog { Filter="MoneyFlow encrypted cloud export (*.mfcloud)|*.mfcloud",
            FileName="MoneyFlow-"+DateTime.Today.ToString("yyyyMMdd")+".mfcloud",AddToRecent=false };
        if(dialog.ShowDialog(this)!=true || locked)return;
        var bytes=Db.ExportImage();
        try
        {
            var sealedCopy=cloud.Store.ExportEncrypted(bytes);
            using var recovered=cloud.Store.ReadExport(sealedCopy,cloud.Store.RecoveryKey);
            if(CloudReview.Inspect(recovered)!=CloudReview.Inspect(Db))throw new InvalidDataException();
            using var output=new FileStream(dialog.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(sealedCopy);
            output.Flush(true);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        Info(Tr("Encrypted export complete.","සංකේතනය කළ පිටපත සූදානම්."));
    }
    void ImportCloud()
    {
        if(cloud==null || locked || requiresSync)return;
        var dialog=new OpenFileDialog{Filter="MoneyFlow encrypted cloud export (*.mfcloud)|*.mfcloud",AddToRecent=false};
        if(dialog.ShowDialog(this)!=true || locked)return;
        var pass=AskCloudSecret(false);
        if(pass==null)return;
        using var input=new FileStream(dialog.FileName,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is < 556 or > Ledger.MaxCloudImageBytes)throw new InvalidDataException();
        byte[] bytes=new byte[(int)input.Length];
        input.ReadExactly(bytes);
        using var preview=cloud.Store.ReadExport(bytes,pass);
        RequireConsent(SummaryText(CloudReview.Inspect(preview))+"\n\n"+Tr("Publish this export as a new current version on Drive?",
            "මෙම පිටපත Drive හි නව වත්මන් පිටපත ලෙස තබන්නද?"));
        if(locked)return;
        var data=preview.ExportImage();
        try { Db.CommitCloud!(data);AdoptCloud(preview); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    void CloudPanel()
    {
        if(demo)
        {
            Add(Card(Stack(Heading(CloudTitle),Txt(Tr("Sample workspace. Google sign-in and uploads are disabled.",
                "ආදර්ශ දත්ත සඳහා Google පිවිසුම සහ උඩුගත කිරීම අක්‍රියයි."),14,Muted))));
            return;
        }
        if(cloud==null)
        {
            LocalDrivePanel();
            Add(Card(Stack(Apart(Heading(CloudTitle),Pill(Tr("Local storage","දේශීය ගබඩාව"))),
                Txt(Tr("Keep using this PC, open your own Drive workspace or copy this ledger after a verified preview. Your original files stay here.",
                    "මෙම පරිගණකය භාවිත කරන්න, Drive විවෘත කරන්න හෝ සසඳා බැලීමෙන් පසු පිටපත් කරන්න. මුල් දත්ත මෙහි පවතී."),14,Muted),
                Row(Btn(Tr("Connect Google Drive","Google Drive සම්බන්ධ කරන්න"),()=>ConfigureCloud(false),true),
                    Btn(Tr("Review migration","දත්ත මාරුව බලන්න"),()=>ConfigureCloud(true))))));
            return;
        }
        var access=cloud;
        var store=access.Store;
        var quota=Txt(Tr("Check available space on your Google account.","ඔබේ Google ගිණුමේ ඉඩ බලන්න."),13,Muted);
        var space=Btn(Tr("Check storage","ගබඩා ඉඩ බලන්න"),()=>{
            var q=Remote(CheckingDrive,access.Drive.QuotaAsync);
            quota.Text=$"{q.Used/1048576d:N1} MiB   /   "+(q.Limit is long limit?$"{limit/1048576d:N1} MiB":"∞");
        });
        var badge=Pill("");
        var details=Txt("",14,Muted);
        var problem=Txt("",14,Bad);
        void Status()
        {
            var label=(TextBlock)badge.Child;
            label.Text=CloudStatusText();
            label.Foreground=CloudSavePending || requiresSync || syncProblem!="" ? Bad : Good;
            details.Text=Tr("Auto backup on   ·   Last verified","ස්වයංක්‍රීය උපස්ථ සක්‍රියයි   ·   අවසන් තහවුරුව")+"   "+store.LastVerified?.ToLocalTime().ToString("G");
            problem.Text=syncProblem;
            problem.Visibility=syncProblem==""?Visibility.Collapsed:Visibility.Visible;
        }
        badge.Loaded+=(_,_)=>{cloudStatusChanged+=Status;Status();};
        badge.Unloaded+=(_,_)=>cloudStatusChanged-=Status;
        Status();
        var recovery=Btn(Tr("View recovery key","ප්‍රතිසාධන යතුර බලන්න"),()=>{
            if(HasLock && !PromptUnlock())return;
            var secret=AskCloudSecret(false);
            if(secret==null || locked)return;
            var heads=store.Heads(Remote(CheckingDrive,store.VersionsAsync));
            if(heads.Length!=1)throw new DriveException(DriveFailure.Conflict);
            using var verified=Remote(CheckingDrive,ct=>store.ReviewAsync(heads[0],secret,ct));
            ShowRecovery(store);
        });
        var history=Btn(Tr("Version history","පිටපත් ඉතිහාසය"),()=>{
            if(CloudSavePending || verifiedCloudEdit!=null){Info(Tr("Use Sync now first. Reopen to resolve conflicting versions.","පළමුව සමමුහුර්ත කරන්න. ගැටෙන පිටපත් සඳහා නැවත විවෘත කරන්න."));return;}
            var versions=Remote(CheckingDrive,store.VersionsAsync);
            try
            {
                using var restored=ChooseRevision(store,versions,access.Identity.Email,access.ProtectionPath);
                if(restored!=null) AdoptCloud(restored);
            }
            catch(Exception ex) when(store.Pending) { CloudSaveFailed(ex);Info(syncProblem); }
        });
        Add(Card(Stack(Apart(Heading(CloudTitle),badge),
            Txt(Private?"••••":access.Identity.Email,17,Ink,FontWeights.SemiBold),
            details,problem,
            Row(Btn(Tr("Sync now","දැන් සමමුහුර්ත කරන්න"),SyncDrive,true),space,
                Btn(Tr("Disconnect / switch","විසන්ධි කරන්න / මාරු කරන්න"),SignOutCloud)),quota)),
            DriveSignInPanel(access),
            Card(Stack(Heading(Tr("Encrypted recovery","සංකේතනය කළ ප්‍රතිසාධනය")),
            Txt(Tr("Each change is uploaded and verified before confirmation. Drive keeps up to eight recent versions after cleanup. An export saves an encrypted file only where you choose.",
                "එක් එක් වෙනස උඩුගත කර තහවුරු කරයි. පිරිසිදු කිරීමෙන් පසු මෑත පිටපත් අටක් දක්වා තබාගනී. නිර්යාත කළ ගොනුව සංකේතනය කර ඔබ තෝරන ස්ථානයේ පමණක් සුරකියි."),14,Muted),
            Txt(store.CleanupPending?Tr("Old versions await cleanup on the next save.","ඊළඟ සුරැකීමේදී පැරණි පිටපත් ඉවත් කරනු ඇත."):"",13,Bad),
            Row(history,recovery,Btn(Tr("Back up now","දැන් උපස්ථ කරන්න"),DriveBackup)),
            Row(Btn(Tr("Export encrypted","සංකේතනය කර නිර්යාත කරන්න"),ExportCloud),
                Btn(Tr("Restore export","නිර්යාතය ප්‍රතිසාධනය"),ImportCloud)))));
    }
}
