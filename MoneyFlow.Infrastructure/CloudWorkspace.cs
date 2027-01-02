using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MoneyFlow.Domain;

namespace MoneyFlow.Infrastructure;

public sealed record CloudReview(int Profiles, int Accounts, long Journals, string Balances, string Checksum)
{
    public static CloudReview Inspect(Ledger ledger)
    {
        var accounts = ledger.Accounts().OrderBy(a=>a.Id).ToArray();
        var totals = accounts.GroupBy(a=>a.Currency).OrderBy(g=>g.Key)
            .Select(g=>g.Key+" "+(g.Sum(a=>(decimal)a.Balance)/100m).ToString("N2"));
        var records = ledger.History();
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            accounts.Select(a=>new { a.Id,a.ProfileId,a.Currency,a.Balance })));
        return new(ledger.Profiles().Count,accounts.Length,records.Count,string.Join("  ·  ",totals),
            Convert.ToHexString(digest));
    }
}

/// <summary>One authenticated Google sub, one immutable MoneyFlow history.
/// Only version identifiers and parent references are visible outside AES-GCM.
/// A write is acknowledged after downloading and testing the new copy.</summary>
public sealed class CloudWorkspace : IDisposable
{
    const int Retention = 8;
    // Transport filenames admit only hex digits and hyphens after mf-v1-.
    // A single zero cannot collide with a 32-character parent identifier.
    const string Initial = "0";
    const string RecoveryPrefix = "MFKEY1-";
    const string Invalid = "Cannot open the cloud copy. Check the account, passphrase or recovery key.";
    readonly ICloudDrive drive;
    readonly string prefix, subjectValue;
    readonly SemaphoreSlim serial = new(1,1);
    byte[]? key;
    byte[]? salt;
    string? current;
    bool disposed;
    sealed record Upload(string Id,string Name,byte[] Bytes,byte[] Digest,string[] Parents,CloudReview Review);
    Upload? pending;

    public bool Pending => pending != null;
    public async Task<bool> UpToDateAsync(CancellationToken ct)
    {
        var heads=Heads(await VersionsAsync(ct).ConfigureAwait(false));
        return heads.Length==1 && current==heads[0].Id;
    }
    public bool CleanupPending { get; private set; }
    public DateTimeOffset? LastVerified { get; private set; }
    public string RecoveryKey => key == null ? throw new InvalidOperationException() :
        RecoveryPrefix + Convert.ToBase64String(key);
    public CloudWorkspace(ICloudDrive drive,string subject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        this.drive=drive;
        subjectValue=subject;
        prefix="mf-v1-"+Token("MoneyFlow/drive/v1/"+subject)+"-";
    }
    static string Token(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..32];
    static DriveException Conflict() => new(DriveFailure.Conflict);
    static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException(Invalid);
    }
    string[] Parents(string name)
    {
        Require(name.StartsWith(prefix,StringComparison.Ordinal));
        var tail=name[prefix.Length..];
        if (tail==Initial) return [];
        var ids=tail.Split('-');
        Require(ids.Length<=12 && ids.All(x=>x.Length==32 && x.All(char.IsAsciiHexDigit)));
        return ids;
    }
    public async Task<IReadOnlyList<CloudFile>> VersionsAsync(CancellationToken ct) =>
        (await drive.ListAsync(ct).ConfigureAwait(false)).Where(f=>f.Name.StartsWith(prefix,StringComparison.Ordinal))
            .OrderByDescending(f=>f.Created).ThenBy(f=>f.Id,StringComparer.Ordinal).ToArray();

    public CloudFile[] Heads(IReadOnlyList<CloudFile> files)
    {
        var superseded=files.SelectMany(f=>Parents(f.Name)).ToHashSet(StringComparer.Ordinal);
        var heads=files.Where(f=>!superseded.Contains(Token(f.Id))).OrderBy(f=>f.Id,StringComparer.Ordinal).ToArray();
        if (files.Count>0 && heads.Length==0) throw Conflict();
        return heads;
    }
    static string[] Ids(IEnumerable<CloudFile> files)=>files.Select(f=>f.Id).Order(StringComparer.Ordinal).ToArray();
    static byte[] Context(string id,string name,ReadOnlySpan<byte> salt) =>
        Encoding.UTF8.GetBytes("MoneyFlow/drive/v1\n"+id+"\n"+name+"\n"+Convert.ToHexString(salt));

    // The 16-byte salt is public. The secret and recovery key never leave memory.
    // Every retry sends identical sealed bytes to the same generated Drive ID.
    static byte[] Derive(string password,byte[] salt)
    {
        if (!password.StartsWith(RecoveryPrefix,StringComparison.Ordinal))
        {
            BackupVault.ValidatePassword(password);
            return AppCredential.Derive(password,salt);
        }
        var bytes=new byte[32];
        if (!Convert.TryFromBase64String(password[RecoveryPrefix.Length..],bytes,out var n) || n!=bytes.Length)
            throw new InvalidDataException(Invalid);
        return bytes;
    }
    byte[] Seal(byte[] image,string id,string name)
    {
        if (image.Length > Ledger.MaxCloudImageBytes-44) throw new InvalidDataException("Cloud snapshot exceeds 256 MiB.");
        var blob=new byte[checked(image.Length+44)];
        salt!.CopyTo(blob,0);
        RandomNumberGenerator.Fill(blob.AsSpan(16,12));
        using var aes=new AesGcm(key!,16);
        aes.Encrypt(blob.AsSpan(16,12),image,blob.AsSpan(44),blob.AsSpan(28,16),Context(id,name,blob.AsSpan(0,16)));
        return blob;
    }
    byte[] Unseal(byte[] blob,string id,string name,string? password=null)
    {
        Require(blob.Length>=556 && blob.Length<=Ledger.MaxCloudImageBytes);
        Parents(name);
        var incoming=blob[..16];
        var secret=password is null ? key ?? throw new InvalidDataException(Invalid) : Derive(password,incoming);
        var clear=new byte[blob.Length-44];
        try
        {
            if (password is null) Require(incoming.AsSpan().SequenceEqual(salt));
            using var aes=new AesGcm(secret,16);
            aes.Decrypt(blob.AsSpan(16,12),blob.AsSpan(44),blob.AsSpan(28,16),clear,Context(id,name,incoming));
            if (password!=null)
            {
                if (key!=null) CryptographicOperations.ZeroMemory(key);
                key=secret;
                salt=incoming;
            }
            return clear;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(clear);
            if (password!=null) CryptographicOperations.ZeroMemory(secret);
            throw new InvalidDataException(Invalid);
        }
    }
    async Task<T> Locked<T>(Func<Task<T>> operation,CancellationToken ct)
    {
        await serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            return await operation().ConfigureAwait(false);
        }
        finally { serial.Release(); }
    }
    public Task<Ledger> OpenAsync(string password,CancellationToken ct) => Initialize(null,password,ct);
    public Task<Ledger> OpenExistingAsync(string password,CancellationToken ct) => Locked(async ()=>
    {
        var heads=Heads(await VersionsAsync(ct).ConfigureAwait(false));
        if (Pending || heads.Length!=1) throw Conflict();
        return await Load(heads[0],password,ct).ConfigureAwait(false);
    },ct);
    public Task<Ledger> MigrateAsync(byte[] image,string password,CancellationToken ct) =>
        Initialize(image ?? throw new ArgumentNullException(nameof(image)),password,ct);

    Task<Ledger> Initialize(byte[]? image,string password,CancellationToken ct) => Locked(async ()=>
    {
        if (Pending || current!=null) throw Conflict();
        var heads=Heads(await VersionsAsync(ct).ConfigureAwait(false));
        if (heads.Length>1 || image!=null && heads.Length!=0) throw Conflict();
        if (heads.Length==1) return await Load(heads[0],password,ct).ConfigureAwait(false);
        if (password.StartsWith(RecoveryPrefix,StringComparison.Ordinal)) throw new InvalidDataException(Invalid);
        salt=RandomNumberGenerator.GetBytes(16);
        key=Derive(password,salt);
        if (image!=null) return await Publish(image,[],ct).ConfigureAwait(false);
        using var fresh=Ledger.CreateMemory();
        var blank=fresh.ExportImage();
        try { return await Publish(blank,[],ct).ConfigureAwait(false); }
        finally { CryptographicOperations.ZeroMemory(blank); }
    },ct);

    async Task<Ledger> Load(CloudFile file,string? password,CancellationToken ct)
    {
        var bytes=await drive.DownloadAsync(file.Id,ct).ConfigureAwait(false);
        var clear=Unseal(bytes,file.Id,file.Name,password);
        try
        {
            var result=Ledger.CreateMemory(clear);
            current=file.Id;
            LastVerified=DateTimeOffset.UtcNow;
            return result;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public Task SaveAsync(byte[] image,CancellationToken ct) => Locked(async ()=>
    {
        if (current==null || Pending) throw Conflict();
        using var restored = await Publish(image,[current],ct).ConfigureAwait(false);
        return true;
    },ct);

    public Task<Ledger> SyncAsync(CancellationToken ct) => Locked(async ()=>
    {
        if (Pending) return await Confirm(ct).ConfigureAwait(false);
        var heads=Heads(await VersionsAsync(ct).ConfigureAwait(false));
        if (heads.Length!=1) throw Conflict();
        return await Load(heads[0],null,ct).ConfigureAwait(false);
    },ct);

    async Task<Ledger> Publish(byte[] image,string[] expected,CancellationToken ct)
    {
        if (key==null || expected.Length>12) throw Conflict();
        var before=Heads(await VersionsAsync(ct).ConfigureAwait(false));
        if (!Ids(before).SequenceEqual(expected)) throw Conflict();
        var name=prefix+(expected.Length==0 ? Initial : string.Join("-",expected.Select(Token)));
        var id=await drive.GenerateIdAsync(ct).ConfigureAwait(false);
        using (var preview=Ledger.CreateMemory(image))
            pending=new(id,name,Seal(image,id,name),SHA256.HashData(image),expected,CloudReview.Inspect(preview));
        return await Confirm(ct).ConfigureAwait(false);
    }
    async Task<Ledger> Confirm(CancellationToken ct)
    {
        var attempt=pending!;
        var before=await VersionsAsync(ct).ConfigureAwait(false);
        if (!before.Any(f=>f.Id==attempt.Id))
        {
            if (!Ids(Heads(before)).SequenceEqual(attempt.Parents)) throw Conflict();
            await drive.CreateAsync(attempt.Id,attempt.Name,attempt.Bytes,ct).ConfigureAwait(false);
        }
        var remote=await drive.DownloadAsync(attempt.Id,ct).ConfigureAwait(false);
        Require(remote.AsSpan().SequenceEqual(attempt.Bytes));
        var clear=Unseal(remote,attempt.Id,attempt.Name);
        try
        {
            Require(SHA256.HashData(clear).AsSpan().SequenceEqual(attempt.Digest));
            var result=Ledger.CreateMemory(clear);
            try
            {
                Require(CloudReview.Inspect(result)==attempt.Review);
                var versions=await VersionsAsync(ct).ConfigureAwait(false);
                var heads=Heads(versions);
                if (heads.Length!=1 || heads[0].Id!=attempt.Id || heads[0].Name!=attempt.Name)
                    throw Conflict();
                current=attempt.Id;
                pending=null;
                LastVerified=DateTimeOffset.UtcNow;
                await Prune(versions,heads[0],ct).ConfigureAwait(false);
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    // Only retire known ancestors after a verified save. Removing oldest first
    // keeps each remaining generation reachable. Never delete a competing head.
    async Task Prune(IReadOnlyList<CloudFile> files,CloudFile head,CancellationToken ct)
    {
        CleanupPending=false;
        if (files.Count<=Retention) return;
        try
        {
            var remaining=files.ToDictionary(f=>Token(f.Id));
            while (remaining.Count>Retention)
            {
                var oldest=remaining.Values.Where(f=>f.Id!=head.Id && Parents(f.Name).All(p=>!remaining.ContainsKey(p)))
                    .OrderBy(f=>f.Created).FirstOrDefault() ?? throw Conflict();
                await drive.DeleteAsync(oldest.Id,ct).ConfigureAwait(false);
                remaining.Remove(Token(oldest.Id));
            }
        }
        catch(Exception) { CleanupPending=true; }
    }

    public Task<Ledger> ReviewAsync(CloudFile version,string password,CancellationToken ct) =>
        Locked(()=>ReviewAsyncCore(version,password,ct),ct);
    async Task<Ledger> ReviewAsyncCore(CloudFile version,string password,CancellationToken ct)
    {
        using var isolated=new CloudWorkspace(drive,subjectValue);
        return await isolated.Load(version,password,ct).ConfigureAwait(false);
    }

    // Restore is a new version with explicit parents. The caller displays the
    // preview and obtains consent for that exact set of competing heads.
    public Task<Ledger> RestoreAsync(CloudFile version,IReadOnlyList<CloudFile> reviewedHeads,
        string password,CancellationToken ct) => Locked(async ()=>
    {
        var versions=await VersionsAsync(ct).ConfigureAwait(false);
        if (!versions.Contains(version) || !Ids(Heads(versions)).SequenceEqual(Ids(reviewedHeads)) ||
            reviewedHeads.Count==0 || Pending) throw Conflict();
        using var chosen=await ReviewAsyncCore(version,password,ct).ConfigureAwait(false);
        if (key==null)
        {
            var remote=await drive.DownloadAsync(version.Id,ct).ConfigureAwait(false);
            CryptographicOperations.ZeroMemory(Unseal(remote,version.Id,version.Name,password));
        }
        var image=chosen.ExportImage();
        try { return await Publish(image,Ids(reviewedHeads),ct).ConfigureAwait(false); }
        finally { CryptographicOperations.ZeroMemory(image); }
    },ct);

    // Portable user-requested export, still bound to this Google identity.
    // Explicit export uses the same format with an independent random nonce.
    public byte[] ExportEncrypted(byte[] image) => Seal(image,"export",prefix+Initial);
    public Ledger ReadExport(byte[] bytes,string password)
    {
        using var separate=new CloudWorkspace(drive,subjectValue);
        var clear=separate.Unseal(bytes,"export",prefix+Initial,password);
        try { return Ledger.CreateMemory(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public void Dispose()
    {
        serial.Wait();
        try
        {
            disposed=true;
            if (key!=null) CryptographicOperations.ZeroMemory(key);
            pending=null;
            key=null;
        }
        finally { serial.Release(); }
    }
}
