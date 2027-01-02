using System.Security.Cryptography;
using System.Text;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using FakeDrive = MoneyFlow.Tests.CloudWorkspaceTests.FakeDrive;

namespace MoneyFlow.Tests;

public sealed class LocalDriveBackupTests : IDisposable
{
    readonly DirectoryInfo folder=Directory.CreateTempSubdirectory("MF-AutoDrive-");
    readonly FakeDrive drive=new();
    readonly GoogleIdentity owner=new("sample-account","sample@example.invalid");
    readonly Ledger db;
    const string Passphrase="synthetic test backup passphrase";
    readonly long wallet;
    string Folder=>Path.Combine(folder.FullName,"DriveBackup");

    public LocalDriveBackupTests()
    {
        db=new Ledger(Path.Combine(folder.FullName,"moneyflow.db"));
        var id=db.CreateProfile("test-only-private-profile",false);
        wallet=db.CreateAccount(new("Cash",AccountKind.Wallet,id,Created:DateTime.Today),50000);
    }
    public void Dispose() { db.Dispose();folder.Delete(true); }
    LocalDriveBackup Resume()=>LocalDriveBackup.Resume(db,subject=>{
        Assert.Equal(owner.Subject,subject);
        return drive;
    })!;

    [Fact]
    public async Task ACommitDuringUploadQueuesAnotherVerifiedSnapshotAndRestoresExactBalance()
    {
        Assert.Null(LocalDriveBackup.Resume(db,_=>throw new Exception()));
        var backup=LocalDriveBackup.Enable(db,owner,Passphrase,drive);
        Assert.True(backup.Pending);
        drive.BeforeCreate=()=>db.Post(new(Kind.Expense,wallet,4025,DateTime.Now,Category:"Sample"));
        await Task.WhenAll(Enumerable.Range(0,4).Select(_=>backup.RunAsync()));
        Assert.True(backup.Pending);
        Assert.True(await backup.FlushAsync());
        Assert.Equal(2,drive.Creates);
        Assert.NotNull(backup.LastVerified);
        Assert.Empty(Directory.GetFiles(Folder,"*.mfb"));
        var history=new DriveArchive(drive,owner.Subject);
        var recent=(await history.HistoryAsync(default)).First();
        var bytes=await history.DownloadAsync(recent,default);
        Assert.DoesNotContain("test-only-private-profile",Encoding.UTF8.GetString(bytes));
        var copy=Path.Combine(folder.FullName,"copy.mfb");
        File.WriteAllBytes(copy,bytes);
        using var restored=new Ledger(Path.Combine(folder.FullName,"restore.db"));
        restored.RestoreFromArchive(copy,Passphrase,folder.FullName);
        Assert.Equal(45975,restored.Accounts().Single().Balance);
        backup.Stop();
        var reopened=Resume();
        Assert.False(reopened.Interrupted);
        Assert.False(reopened.Pending);
        Assert.Equal(backup.LastVerified,reopened.LastVerified);
        reopened.Stop(true);
        Assert.Null(LocalDriveBackup.Resume(db,_=>drive));
        Assert.Equal(2,drive.Files.Count);
    }

    [Fact]
    public async Task AmbiguousDeliveryAndOfflineChangesSurviveRestartWithoutDuplicatingTheOriginalUpload()
    {
        drive.LoseAcknowledgement=true;
        var backup=LocalDriveBackup.Enable(db,owner,Passphrase,drive);
        Assert.False(await backup.FlushAsync());
        Assert.True(backup.Pending);
        Assert.Null(backup.LastVerified);
        Assert.Equal(DriveFailure.Offline,backup.Failure);
        Assert.Single(Directory.GetFiles(Folder,"*.mfb"));
        var protectedFile=File.ReadAllBytes(Path.Combine(Folder,"backup.dat"));
        foreach(var text in new[]{Passphrase,owner.Email,owner.Subject})
            Assert.DoesNotContain(text,Encoding.UTF8.GetString(protectedFile));
        db.Set("offline-edit","keep");
        backup.Stop();
        drive.Offline=false;
        var next=Resume();
        Assert.True(next.Interrupted);
        Assert.True(await next.FlushAsync());
        Assert.Equal(2,drive.Creates);
        Assert.Equal(2,drive.Attempts.Count);
        Assert.Equal("keep",db.Get("offline-edit"));
        next.Stop();
    }

    [Fact]
    public async Task NoUploadBeforeConsentOrAcrossDatabasesAndNoSilentSuccessOnQuotaFailure()
    {
        using var cloud=Ledger.CreateMemory();
        Assert.Throws<InvalidOperationException>(()=>LocalDriveBackup.Enable(cloud,owner,Passphrase,drive));
        Assert.Throws<ArgumentException>(()=>LocalDriveBackup.Enable(db,owner,"tiny",drive));
        var live=LocalDriveBackup.Enable(db,owner,Passphrase,drive);
        drive.Full=true;
        Assert.False(await live.FlushAsync());
        Assert.Equal(DriveFailure.Quota,live.Failure);
        Assert.True(live.Pending);
        Assert.Empty(drive.Files);
        drive.Full=false;
        Assert.True(await live.FlushAsync());
        Assert.Equal(drive.Attempts[0],drive.Attempts[1]);
        live.Stop();
        using var other=new Ledger(Path.Combine(folder.FullName,"different.db"));
        Assert.ThrowsAny<CryptographicException>(()=>LocalDriveBackup.Resume(other,_=>drive));
        var settings=Path.Combine(Folder,"backup.dat");
        var damaged=File.ReadAllBytes(settings);
        damaged[^1]^=1;
        File.WriteAllBytes(settings,damaged);
        Assert.ThrowsAny<CryptographicException>(()=>Resume());
    }

    [Fact]
    public void HelloRequiresFreshVerificationAndIsolatesAccountsAndDamagedKeys()
    {
        var key="MFKEY1-"+Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var first=new DriveUnlock(folder.FullName,owner.Subject);
        var other=new DriveUnlock(folder.FullName,"other-account");
        Assert.Throws<UnauthorizedAccessException>(()=>first.Enroll(key,ConsentStatus.Available));
        Assert.False(first.Enabled);
        first.Enroll(key,ConsentStatus.Verified);
        Assert.False(other.Enabled);
        var file=Assert.Single(folder.GetFiles("*.hello"));
        Assert.DoesNotContain(key,Encoding.UTF8.GetString(File.ReadAllBytes(file.FullName)));
        foreach(var unverified in Enum.GetValues<ConsentStatus>().Where(s=>s!=ConsentStatus.Verified))
            Assert.Throws<UnauthorizedAccessException>(()=>first.Unlock(unverified));
        Assert.Equal(key,first.Unlock(ConsentStatus.Verified));
        other.Enroll(key,ConsentStatus.Verified);
        var second=folder.GetFiles("*.hello").Single(f=>f.Name!=file.Name);
        File.Copy(file.FullName,second.FullName,true);
        Assert.ThrowsAny<CryptographicException>(()=>other.Unlock(ConsentStatus.Verified));
        File.WriteAllBytes(file.FullName,[]);
        Assert.Throws<InvalidDataException>(()=>first.Unlock(ConsentStatus.Verified));
        first.Forget();
        Assert.False(first.Enabled);
    }
}
