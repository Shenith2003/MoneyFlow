using System.Security.Cryptography;
using System.Text.Json;

namespace MoneyFlow.Infrastructure;

/// <summary>One-way backup of a local Windows ledger. The ledger stays authoritative.
/// Only encrypted, verified .mfb files enter the outbox or the Drive transport.</summary>
public sealed class LocalDriveBackup
{
    sealed record Attempt(string Name, string Id, string Hash);
    sealed record Options(string Subject, string Email, string Source, string Secret,
        DateTimeOffset? Verified = null, Attempt? Retry = null);
    readonly Ledger ledger;
    readonly BackupVault vault;
    readonly DriveArchive archive;
    readonly string directory, settings, marker;
    readonly byte[] purpose;
    readonly object gate = new();
    readonly CancellationTokenSource stop = new();
    volatile Options options;
    Task? active;
    long revision, confirmed, staged;
    bool stopped;
    int failures;
    DateTimeOffset next;

    public bool Interrupted { get; }
    public string Email => options.Email;
    public Task<GoogleIdentity> ReconnectAsync(GoogleAccount auth,CancellationToken ct) =>
        auth.ReconnectAsync(options.Subject,ct);
    public DateTimeOffset? LastVerified => options.Verified;
    public bool Pending => Interlocked.Read(ref confirmed) != Interlocked.Read(ref revision);
    public bool Running { get { lock(gate) return active is { IsCompleted:false }; } }
    public bool CleanupPending { get; private set; }
    public DriveFailure? Failure { get; private set; }

    static string DirectoryFor(Ledger db) => !db.IsMemory
        ? Path.Combine(Path.GetDirectoryName(db.Path)!,"DriveBackup")
        : throw new InvalidOperationException("Drive archives require a local ledger.");
    static string Settings(string directory) => Path.Combine(directory,"backup.dat");
    public static void ForgetUnreadableSettings(Ledger db) => File.Delete(Settings(DirectoryFor(db)));
    static byte[] Purpose(Ledger db)
    {
        using var key=File.OpenRead(db.Path+".dpapi");
        if(key.Length is <=0 or >65536)throw new InvalidDataException();
        return SHA256.HashData(key);
    }
    static byte[] Entropy(byte[] identity) =>
        [.. "MoneyFlow/local-drive/v1"u8, ..identity];

    public static LocalDriveBackup Enable(Ledger db, GoogleIdentity owner, string passphrase, ICloudDrive drive)
    {
        BackupVault.ValidatePassword(passphrase);
        var dir=DirectoryFor(db);
        Directory.CreateDirectory(dir);
        var data=new Options(owner.Subject,owner.Email,Guid.NewGuid().ToString("N"),passphrase);
        return new(db,data,drive,true);
    }

    public static LocalDriveBackup? Resume(Ledger db, Func<string,ICloudDrive> bind)
    {
        var dir=DirectoryFor(db);
        var file=Settings(dir);
        if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        byte[] encrypted;
        try
        {
            using var stream=File.OpenRead(file);
            if(stream.Length is <=0 or >65536)throw new InvalidDataException();
            encrypted=new byte[stream.Length];
            stream.ReadExactly(encrypted);
        }
        catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        var clear=ProtectedData.Unprotect(encrypted,Entropy(Purpose(db)),DataProtectionScope.CurrentUser);
        try
        {
            var data=JsonSerializer.Deserialize<Options>(clear) ?? throw new InvalidDataException();
            BackupVault.ValidatePassword(data.Secret);
            if(string.IsNullOrWhiteSpace(data.Subject)||string.IsNullOrWhiteSpace(data.Email)||
                !Guid.TryParseExact(data.Source,"N",out _)) throw new InvalidDataException();
            return new(db,data,bind(data.Subject),false);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    LocalDriveBackup(Ledger db,Options data,ICloudDrive drive,bool enable)
    {
        ledger=db;
        vault=new(db.Path);
        directory=DirectoryFor(db);
        settings=Settings(directory);
        marker=Path.Combine(directory,"open");
        purpose=Entropy(Purpose(db));
        options=data;
        archive=new(drive,data.Subject);
        Interrupted=!enable && (File.Exists(marker) || data.Retry!=null || data.Verified==null);
        if(enable && File.Exists(settings))throw new IOException("Drive backup is already configured.");
        // Arm before accepting edits, including the gap between a SQLite commit
        // and its notification. A crash schedules a conservative fresh backup.
        using(var file=new FileStream(marker,FileMode.Create,FileAccess.Write,FileShare.Read))
        {
            file.WriteByte(1);
            file.Flush(true);
        }
        if(enable)Persist(data,false);
        if(enable || Interrupted) Request();
        ledger.LocalChanged+=Request;
    }

    void Persist(Options update,bool overwrite=true)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        var clear=JsonSerializer.SerializeToUtf8Bytes(update);
        try
        {
            var encrypted=ProtectedData.Protect(clear,purpose,DataProtectionScope.CurrentUser);
            if(encrypted.Length>65536)throw new InvalidDataException();
            var tmp=settings+"."+Guid.NewGuid().ToString("N")+".new";
            try
            {
                using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    file.Write(encrypted);
                    file.Flush(true);
                }
                File.Move(tmp,settings,overwrite);
                options=update;
            }
            finally { File.Delete(tmp); }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public void Request() => Interlocked.Increment(ref revision);

    // Called by the desktop timer, explicit retry and the close dialog. There
    // is exactly one writer. New commits during read-back require another pass.
    public Task RunAsync(bool force=false)
    {
        lock(gate)
        {
            if(stopped) return Task.CompletedTask;
            if(active is {IsCompleted:false})return active;
            if(!Pending || !force && DateTimeOffset.UtcNow<next)return Task.CompletedTask;
            return active=Task.Run(UploadAsync);
        }
    }

    string ArchivePath(Attempt attempt)
    {
        if(attempt.Name!=Path.GetFileName(attempt.Name) || !attempt.Name.StartsWith("MoneyFlow-auto-",StringComparison.Ordinal)
            || !attempt.Name.EndsWith(".mfb",StringComparison.Ordinal))throw new InvalidDataException();
        return Path.Combine(directory,attempt.Name);
    }
    static byte[] ReadArchive(string path)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length is <=0 or >Ledger.MaxCloudImageBytes)throw new InvalidDataException();
        var bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    async Task UploadAsync()
    {
        try
        {
            using var ct=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            ct.CancelAfter(TimeSpan.FromMinutes(5));
            var retry=options.Retry;
            byte[] bytes;
            if(retry==null)
            {
                var id=await archive.AllocateAsync(ct.Token).ConfigureAwait(false);
                ct.Token.ThrowIfCancellationRequested();
                staged=Interlocked.Read(ref revision);
                var path=vault.Create(directory,options.Secret,true);
                try
                {
                    bytes=ReadArchive(path);
                    retry=new(Path.GetFileName(path),id,Convert.ToHexString(SHA256.HashData(bytes)));
                    Persist(options with { Retry=retry });
                }
                catch { File.Delete(path);throw; }
            }
            else
            {
                var path=ArchivePath(retry);
                if(!File.Exists(path))
                {
                    // Never recreate a lost encrypted file with a previously
                    // allocated Drive ID. Start a new revision from the local DB.
                    Persist(options with {Retry=null});
                    throw new InvalidDataException();
                }
                bytes=ReadArchive(path);
                if(Convert.ToHexString(SHA256.HashData(bytes))!=retry.Hash)throw new InvalidDataException();
            }
            ct.Token.ThrowIfCancellationRequested();
            CleanupPending=!await archive.UploadAsync(options.Source,retry.Id,bytes,ct.Token).ConfigureAwait(false);
            Persist(options with {Verified=DateTimeOffset.UtcNow,Retry=null});
            // A retry loaded from a previous process has staged == 0. Make a
            // second, fresh archive before declaring the current ledger covered.
            Interlocked.Exchange(ref confirmed,staged);
            failures=0;
            next=default;
            Failure=null;
            try { File.Delete(ArchivePath(retry)); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){CleanupPending=true;}
        }
        catch(Exception ex)
        {
            Failure=ex switch
            {
                DriveException error => error.Failure,
                HttpRequestException or OperationCanceledException => DriveFailure.Offline,
                InvalidOperationException => DriveFailure.Authorization,
                _ => DriveFailure.Other
            };
            next=DateTimeOffset.UtcNow.AddSeconds(Math.Min(300,5 << Math.Min(failures++,6)));
        }
    }

    public async Task<bool> FlushAsync()
    {
        // At most one older outbox item plus the latest local revision.
        for(int i=0;i<2 && Pending;i++)
        {
            await RunAsync(true).ConfigureAwait(false);
            if(Failure!=null)break;
        }
        return !Pending;
    }

    public void Stop(bool disable=false)
    {
        lock(gate)
        {
            if(stopped)return;
            if(disable)
            {
                if(active is {IsCompleted:false})throw new InvalidOperationException("Wait for the current backup.");
                File.Delete(settings);
            }
            stopped=true;
            ledger.LocalChanged-=Request;
            stop.Cancel();
            try
            {
                if(disable || !Pending) File.Delete(marker);
                if(disable && options.Retry is { } attempt) File.Delete(ArchivePath(attempt));
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){CleanupPending=true;}
        }
    }
}
