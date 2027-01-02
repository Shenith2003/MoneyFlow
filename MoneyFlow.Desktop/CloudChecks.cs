using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    // --smoke only. No Google client, token, cloud preferences or network.
    sealed class SmokeDrive : ICloudDrive
    {
        public bool Offline, LoseAck;
        public int Creates;
        readonly Dictionary<string,(CloudFile File,byte[] Data)> files=new();
        public Task<string> GenerateIdAsync(CancellationToken ct) => Task.FromResult(Guid.NewGuid().ToString("N"));
        public Task<IReadOnlyList<CloudFile>> ListAsync(CancellationToken ct) =>
            Offline ? throw new DriveException(DriveFailure.Offline) :
            Task.FromResult<IReadOnlyList<CloudFile>>(files.Values.Select(i=>i.File).ToArray());
        public Task CreateAsync(string id,string name,byte[] content,CancellationToken ct)
        {
            files.Add(id,(new(id,name,content.Length,DateTimeOffset.UtcNow),content.ToArray()));
            Creates++;
            if(LoseAck)throw new DriveException(DriveFailure.Offline);
            return Task.CompletedTask;
        }
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct) => Task.FromResult(files[id].Data.ToArray());
        public Task DeleteAsync(string id,CancellationToken ct) { files.Remove(id); return Task.CompletedTask; }
        public Task<CloudQuota> QuotaAsync(CancellationToken ct) =>
            Task.FromResult(new CloudQuota(files.Values.Sum(v=>v.File.Size),null));
    }

    async Task CheckCloudPanel(string folder)
    {
        if(!smoke || !demo) throw new InvalidOperationException();
        var drive=new SmokeDrive();
        const string subject="sample-only";
        const string passphrase="simulated sign-in fixture";
        var testDir=Directory.CreateTempSubdirectory("MF-Cloud-UI-");
        try
        {
            using var store=new CloudWorkspace(drive,subject);
            using var memory=await store.OpenAsync(passphrase,default);
            var id=memory.CreateProfile("Example",false);
            var account=memory.CreateAccount(new("Wallet",AccountKind.Wallet,id,Created:DateTime.Today),5000);
            var window=new MainWindow(memory,smoke:true){Owner=this,Width=1120,Height=800,ShowInTaskbar=false};
            var path=Path.Combine(testDir.FullName,"sample");
            var ticket=VerifyStartupLock(path) ?? throw new InvalidOperationException();
            var access=new CloudAccess(new GoogleAccount(testDir.FullName),new(subject,"example@example.invalid"),
                drive,store,memory,path,ticket);
            window.AttachCloud(access);
            window.vm.Load();window.ApplyTheme();
            if(!window.InitializeProtection(path,ticket))throw new InvalidOperationException();
            window.Show();
            try
            {
                memory.Post(new(Kind.Expense,account,1234,DateTime.Now,Category:"Sample"));
                using var remote=new CloudWorkspace(drive,subject);
                using var again=await remote.OpenExistingAsync(passphrase,default);
                if(again.Accounts().Single().Balance!=3766 || again.History().Count!=2 || File.Exists(path))
                    throw new InvalidOperationException("Cloud posting or in-memory isolation failed.");
                long balance=3766;
                foreach(var lost in new[]{false,true})
                {
                    int before=drive.Creates;
                    drive.Offline=!lost;
                    drive.LoseAck=lost;
                    try { memory.Post(new(Kind.Expense,account,100,DateTime.Now,Category:"Sample")); }
                    catch(InvalidOperationException) when(window.CloudSavePending) { }
                    if(!window.CloudSavePending || !File.Exists(CloudMarker(path)) ||
                        store.Pending!=lost || memory.Accounts().Single().Balance!=balance)
                        throw new InvalidOperationException("Unconfirmed edit escaped close protection.");
                    drive.LoseAck=drive.Offline=false;
                    window.retryCloudAt=0;
                    await window.RetryCloudSaveAsync();
                    await window.pageReady;
                    balance-=100;
                    if(window.CloudSavePending || File.Exists(CloudMarker(path)) || drive.Creates!=before+1 ||
                        window.requiresSync || memory.Accounts().Single().Balance!=balance)
                        throw new InvalidOperationException("Cloud retry did not confirm exactly one posting.");
                }
                foreach(var si in new[]{false,true})
                {
                    window.vm.Sinhala=si;
                    window.Go("Backup");
                    await window.Dispatcher.InvokeAsync(()=>window.UpdateLayout(),DispatcherPriority.ApplicationIdle);
                    var view=window.main;
                    var bitmap=new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bitmap.Render(view);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var output=File.Create(Path.Combine(folder,si?"si-Cloud.png":"Cloud.png"));
                    encoder.Save(output);
                }
            }
            finally { window.cloudClosed=true;window.Close(); }
        }
        finally { testDir.Delete(true); }
    }
}
