using System.Security.Cryptography;
using System.Text;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed class CloudWorkspaceTests
{
    const string Subject = "synthetic-google-user-one";
    const string Password = "passphrase for test fixtures only";
    const string Marker = "synthetic-private-profile-8291";
    static readonly DateTime Day = new(2026, 1, 2);
    static readonly CancellationToken Ct = CancellationToken.None;

    // A successful Create can become visible on Drive even if the client lost the
    // response. Keep independently owned bytes, as the caller clears its buffers.
    internal sealed class FakeDrive : ICloudDrive
    {
        internal readonly Dictionary<string,(CloudFile File,byte[] Content)> Files = new();
        internal bool LoseAcknowledgement, Offline, Full;
        internal int Creates;
        internal Action? BeforeCreate;
        internal readonly List<(string Id,string Hash)> Attempts = [];
        int allocated;

        void Online(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Offline) throw new DriveException(DriveFailure.Offline);
        }

        public Task<string> GenerateIdAsync(CancellationToken ct)
        {
            Online(ct);
            return Task.FromResult("generated_"+(++allocated).ToString("D8"));
        }

        public Task<IReadOnlyList<CloudFile>> ListAsync(CancellationToken ct)
        {
            Online(ct);
            return Task.FromResult<IReadOnlyList<CloudFile>>(Files.Values.Select(f=>f.File).Reverse().ToArray());
        }

        public Task CreateAsync(string id,string name,byte[] content,CancellationToken ct)
        {
            Online(ct);
            Attempts.Add((id,Convert.ToHexString(SHA256.HashData(content))));
            if (Full) throw new DriveException(DriveFailure.Quota);
            var concurrent=BeforeCreate;
            BeforeCreate=null;
            concurrent?.Invoke();
            if (Files.TryGetValue(id,out var existing))
            {
                if (existing.File.Name != name || !content.AsSpan().SequenceEqual(existing.Content))
                    throw new DriveException(DriveFailure.Conflict);
                return Task.CompletedTask;
            }
            var file = new CloudFile(id,name,content.Length,DateTimeOffset.UnixEpoch.AddMinutes(++Creates));
            Files.Add(id,(file,content.ToArray()));
            if (LoseAcknowledgement)
            {
                LoseAcknowledgement = false;
                Offline = true;
                throw new DriveException(DriveFailure.Offline);
            }
            return Task.CompletedTask;
        }

        public Task<byte[]> DownloadAsync(string id,CancellationToken ct)
        {
            Online(ct);
            return Task.FromResult(Files[id].Content.ToArray());
        }

        public Task DeleteAsync(string id,CancellationToken ct)
        {
            Online(ct);
            if (!Files.Remove(id)) throw new DriveException(DriveFailure.Conflict);
            return Task.CompletedTask;
        }

        public Task<CloudQuota> QuotaAsync(CancellationToken ct)
        {
            Online(ct);
            var used = Files.Values.Sum(f=>f.File.Size);
            return Task.FromResult(new CloudQuota(used,Full ? used : 10_000_000_000L));
        }
    }

    static void Populate(Ledger db)
    {
        var profile = db.CreateProfile(Marker,false);
        var bank = db.CreateAccount(new("Bank",AccountKind.Current,profile,Created:Day),1_000_000);
        var wallet = db.CreateAccount(new("Cash",AccountKind.Wallet,profile,Created:Day));
        var usd = db.CreateAccount(new("USD",AccountKind.ForeignCurrency,profile,"USD",Created:Day));
        db.Post(new(Kind.Transfer,bank,500_000,Day,wallet,Fee:30,Key:"transfer"));
        db.Post(new(Kind.Exchange,bank,10_050,Day,usd,Fee:25,Rate:0.01m,Received:102,Key:"exchange"));
        var planner = new Planner(db);
        var bill = planner.Add(new(PlanType.Bill,"Router",profile,"LKR",new(Day,540_100,Cycle.Monthly),[]));
        planner.Pay(bill,Day,wallet,402_500,Day,"payment",discount:137_600);
    }

    static void CheckBooks(Ledger db)
    {
        db.Verify();
        Assert.True(db.IsMemory);
        Assert.Equal(Marker,Assert.Single(db.Profiles()).Name);
        var accounts = db.Accounts();
        var history = db.History();
        Assert.Equal(4,history.Count);
        Assert.Equal(489_895,accounts.Single(a=>a.Name=="Bank").Balance);
        Assert.Equal(97_500,accounts.Single(a=>a.Name=="Cash").Balance);
        var local = Summary.Calculate(new(null,"LKR"),accounts,history);
        var foreign = Summary.Calculate(new(null,"USD"),accounts,history);
        Assert.Equal((587_395L,0L,402_555L),(local.Net,local.Income,local.Expenses));
        Assert.Equal((102L,2L,0L),(foreign.Net,foreign.Income,foreign.Expenses));
        var planner = new Planner(db);
        var bill = Assert.Single(planner.Cycles(Assert.Single(planner.All()),Day,planner.Payments()));
        Assert.Equal((402_500L,137_600L,0L),(bill.Paid,bill.Discount,bill.Remaining));
        Assert.All(history,j=>Assert.All(j.Entries.GroupBy(e=>e.Currency),g=>Assert.Equal(0,g.Sum(e=>e.Amount))));
    }

    static async Task Save(CloudWorkspace workspace,Ledger db)
    {
        byte[] image = db.ExportImage();
        try { await workspace.SaveAsync(image,Ct); }
        finally { CryptographicOperations.ZeroMemory(image); }
    }

    [Fact]
    public async Task FreshCloudAccountReopensWithPassphraseOrRecoveryAndNoCleartextRecords()
    {
        var drive = new FakeDrive();
        string recovery;
        using (var first = new CloudWorkspace(drive,Subject))
        using (var db = await first.OpenAsync(Password,Ct))
        {
            Assert.True(db.IsMemory);
            Assert.Empty(db.Profiles());
            Assert.NotEmpty(drive.Files);
            recovery = first.RecoveryKey;
            Assert.False(string.IsNullOrWhiteSpace(recovery));
            Assert.NotEqual(Password,recovery);
            Populate(db);
            await Save(first,db);
            Assert.False(first.Pending);
            CheckBooks(db);
        }
        foreach (var (file,content) in drive.Files.Values)
        {
            Assert.StartsWith("mf-v1-",file.Name);
            foreach (var secret in new[]{ Subject,Marker,Password,recovery,"SQLite format 3" })
            {
                Assert.DoesNotContain(secret,file.Name);
                Assert.True(content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret))<0);
            }
        }
        var count = drive.Creates;
        using (var wrong = new CloudWorkspace(drive,Subject))
            await Assert.ThrowsAsync<InvalidDataException>(()=>wrong.OpenAsync("wrong passphrase for fixture",Ct));
        foreach (var key in new[]{Password,recovery})
        {
            using var another = new CloudWorkspace(drive,Subject);
            using var restored = await another.OpenAsync(key,Ct);
            CheckBooks(restored);
        }
        Assert.Equal(count,drive.Creates);
    }

    [Fact]
    public async Task MigrationVerifiesRestoredNumbersAndRefusesToReplaceExistingDrive()
    {
        var drive = new FakeDrive();
        using var source = Ledger.CreateMemory();
        Populate(source);
        var image = source.ExportImage();
        var digest = SHA256.HashData(image);
        try
        {
            using var session = new CloudWorkspace(drive,Subject);
            using var restored = await session.MigrateAsync(image,Password,Ct);
            CheckBooks(restored);
            CheckBooks(source);
            Assert.Equal(digest,SHA256.HashData(source.ExportImage()));
            int count = drive.Creates;
            using var other = new CloudWorkspace(drive,Subject);
            var error = await Assert.ThrowsAsync<DriveException>(()=>other.MigrateAsync(source.ExportImage(),Password,Ct));
            Assert.Equal(DriveFailure.Conflict,error.Failure);
            Assert.Equal(count,drive.Creates);
        }
        finally { CryptographicOperations.ZeroMemory(image); }
    }

    [Fact]
    public async Task DelayedWriterCannotReplaceAnotherComputersNewerState()
    {
        var drive = new FakeDrive();
        using var first = new CloudWorkspace(drive,Subject);
        using var second = new CloudWorkspace(drive,Subject);
        using var a = await first.OpenAsync(Password,Ct);
        using var b = await second.OpenAsync(Password,Ct);
        Populate(a);
        b.CreateProfile("Stale workspace",false);
        await Save(first,a);
        var count = drive.Creates;
        var error = await Assert.ThrowsAsync<DriveException>(()=>Save(second,b));
        Assert.Equal(DriveFailure.Conflict,error.Failure);
        Assert.Equal(count,drive.Creates);
        using var reader = new CloudWorkspace(drive,Subject);
        using var verified = await reader.OpenAsync(Password,Ct);
        CheckBooks(verified);
    }

    [Fact]
    public async Task RetryAfterLostAcknowledgementPublishesOneCopyOfTheWholeTransfer()
    {
        var drive = new FakeDrive();
        using var session = new CloudWorkspace(drive,Subject);
        using var db = await session.OpenAsync(Password,Ct);
        Populate(db);
        int before = drive.Creates;
        drive.LoseAcknowledgement = true;
        var error = await Assert.ThrowsAsync<DriveException>(()=>Save(session,db));
        Assert.Equal(DriveFailure.Offline,error.Failure);
        Assert.True(session.Pending);
        drive.Offline = false;
        using var confirmed = await session.SyncAsync(Ct);
        Assert.False(session.Pending);
        Assert.Equal(before+1,drive.Creates);
        CheckBooks(confirmed);
        using var second = await session.SyncAsync(Ct);
        Assert.Equal(before+1,drive.Creates);
        CheckBooks(second);
    }

    [Fact]
    public async Task QuotaFailureNeverAcknowledgesBootstrapAndCanResumeOnceSpaceReturns()
    {
        var drive = new FakeDrive { Full=true };
        using var session = new CloudWorkspace(drive,Subject);
        var error = await Assert.ThrowsAsync<DriveException>(()=>session.OpenAsync(Password,Ct));
        Assert.Equal(DriveFailure.Quota,error.Failure);
        Assert.True(session.Pending);
        Assert.Empty(drive.Files);
        drive.Full = false;
        using var restored = await session.SyncAsync(Ct);
        Assert.False(session.Pending);
        Assert.Empty(restored.Profiles());
        Assert.Single(drive.Files);
        Assert.NotEmpty(drive.Attempts);
        Assert.All(drive.Attempts,a=>Assert.Equal(drive.Attempts[0],a));
    }

    [Fact]
    public async Task TwoSimultaneousWritersRequireExplicitSelectionAndPreserveBothCopies()
    {
        var drive=new FakeDrive();
        using var a=new CloudWorkspace(drive,Subject);
        using var b=new CloudWorkspace(drive,Subject);
        using var one=await a.OpenAsync(Password,Ct);
        using var two=await b.OpenExistingAsync(Password,Ct);
        one.CreateProfile("First",false);
        two.CreateProfile("Second",false);
        // Interleave writers after both observed the same head.
        drive.BeforeCreate=()=>Save(b,two).GetAwaiter().GetResult();
        var conflict=await Assert.ThrowsAsync<DriveException>(()=>Save(a,one));
        Assert.Equal(DriveFailure.Conflict,conflict.Failure);
        using var resolver=new CloudWorkspace(drive,Subject);
        var latest=await resolver.VersionsAsync(Ct);
        var choices=resolver.Heads(latest);
        Assert.Equal(2,choices.Length);
        await Assert.ThrowsAsync<DriveException>(()=>resolver.OpenExistingAsync(Password,Ct));
        using var selected=await resolver.ReviewAsync(choices[0],Password,Ct);
        using var chosen=await resolver.RestoreAsync(choices[0],choices,Password,Ct);
        Assert.Equal(Assert.Single(selected.Profiles()).Name,Assert.Single(chosen.Profiles()).Name);
        Assert.Single(resolver.Heads(await resolver.VersionsAsync(Ct)));
        Assert.Equal(4,drive.Files.Count);
        await Assert.ThrowsAsync<DriveException>(()=>resolver.RestoreAsync(choices[1],choices,Password,Ct));
    }

    [Fact]
    public async Task AutomaticCommitPublishesBeforeVisibilityAndManualSyncRecoversAConfirmedTransfer()
    {
        var drive=new FakeDrive();
        using var workspace=new CloudWorkspace(drive,Subject);
        using var db=await workspace.OpenAsync(Password,Ct);
        db.CommitCloud=image=>workspace.SaveAsync(image,Ct).GetAwaiter().GetResult();
        var profile=db.CreateProfile("Profile",false);
        var wallet=db.CreateAccount(new("Wallet",AccountKind.Wallet,profile,Created:Day),10_000);
        var bank=db.CreateAccount(new("Bank",AccountKind.Current,profile,Created:Day));
        drive.LoseAcknowledgement=true;
        Assert.Throws<DriveException>(()=>db.Post(new(Kind.Transfer,wallet,1_000,Day,bank,Fee:20,Key:"one transfer")));
        Assert.True(workspace.Pending);
        Assert.Single(db.History());
        drive.Offline=false;
        using var incoming=await workspace.SyncAsync(Ct);
        db.AdoptVerified(incoming);
        Assert.Equal(2,db.History().Count);
        Assert.Equal(8_980,db.Accounts().Single(x=>x.Id==wallet).Balance);
        Assert.Equal(1_000,db.Accounts().Single(x=>x.Id==bank).Balance);
        Assert.False(workspace.Pending);
        Assert.True(await workspace.UpToDateAsync(Ct));
        db.Verify();
    }

    [Fact]
    public async Task RetentionAndExplicitEncryptedExportAreBoundToTheOriginalAccount()
    {
        var drive=new FakeDrive();
        using var workspace=new CloudWorkspace(drive,Subject);
        using var db=await workspace.OpenAsync(Password,Ct);
        Populate(db);
        for(int i=0;i<10;i++)
        {
            db.Set("check",i.ToString());
            await Save(workspace,db);
        }
        Assert.Equal(8,drive.Files.Count);
        Assert.Single(workspace.Heads(await workspace.VersionsAsync(Ct)));
        var sealedCopy=workspace.ExportEncrypted(db.ExportImage());
        using var other=new CloudWorkspace(drive,"a different subject");
        Assert.Throws<InvalidDataException>(()=>other.ReadExport(sealedCopy,Password));
        using var export=workspace.ReadExport(sealedCopy,workspace.RecoveryKey);
        CheckBooks(export);
        Assert.Equal("9",export.Get("check"));
        sealedCopy[^1]^=1;
        Assert.Throws<InvalidDataException>(()=>workspace.ReadExport(sealedCopy,Password));
    }

    [Fact]
    public async Task SamePassphraseNeverExposesAnotherSubjectsLedger()
    {
        var drive = new FakeDrive();
        using var owner = new CloudWorkspace(drive,Subject);
        using var db = await owner.OpenAsync(Password,Ct);
        Populate(db);
        await Save(owner,db);
        var old = drive.Files.ToDictionary(f=>f.Key,f=>SHA256.HashData(f.Value.Content));
        using var other = new CloudWorkspace(drive,"synthetic-google-user-two");
        try
        {
            using var isolated = await other.OpenAsync(Password,Ct);
            Assert.Empty(isolated.Profiles());
            Assert.Empty(isolated.History());
        }
        catch (InvalidDataException) { }
        catch (DriveException e) when (e.Failure==DriveFailure.Conflict) { }
        foreach (var (id,digest) in old) Assert.Equal(digest,SHA256.HashData(drive.Files[id].Content));
        using var reader = new CloudWorkspace(drive,Subject);
        using var verified = await reader.OpenAsync(Password,Ct);
        CheckBooks(verified);
    }
}
