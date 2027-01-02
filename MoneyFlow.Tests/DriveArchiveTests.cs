using MoneyFlow.Infrastructure;
using FakeDrive = MoneyFlow.Tests.CloudWorkspaceTests.FakeDrive;

namespace MoneyFlow.Tests;

public sealed class DriveArchiveTests
{
    const string Subject = "sample-owner";
    const string Source = "4598b89d848d40f18df9d2af9330ad8d";
    const string OtherSource = "cb4a924bd51a44de87545ca5bb6bbf2a";

    [Fact]
    public async Task LostConfirmationResumesTheSameVerifiedPortableArchive()
    {
        const string password = "sample backup only";
        var folder = Directory.CreateTempSubdirectory("MoneyFlow-Drive-Archive-");
        try
        {
            using var db = new Ledger(Path.Combine(folder.FullName, "sample.db"));
            db.CreateProfile("Private fixture", false);
            var vault = new BackupVault(db.Path);
            string original = vault.Create(folder.FullName, password, automatic: true);
            byte[] content = File.ReadAllBytes(original);
            var drive = new FakeDrive { LoseAcknowledgement = true };
            var backup = new DriveArchive(drive, Subject);
            string id = await backup.AllocateAsync(default);
            var error = await Assert.ThrowsAsync<DriveException>(() => backup.UploadAsync(Source, id, content, default));
            Assert.Equal(DriveFailure.Offline, error.Failure);
            drive.Offline = false;
            var reopened = new DriveArchive(drive, Subject);
            Assert.True(await reopened.UploadAsync(Source, id, content, default));
            Assert.Single(drive.Attempts);
            CloudFile file = Assert.Single(await reopened.HistoryAsync(default));
            Assert.Matches("^mf-v1-b-[0-9a-f]{32}-" + Source + "$", file.Name);
            Assert.Equal(id, file.Id);
            string download = Path.Combine(folder.FullName, "restored.mfb");
            File.WriteAllBytes(download, await reopened.DownloadAsync(file, default));
            Assert.Equal(content, File.ReadAllBytes(download));
            Assert.Equal(0, vault.Verify(download, password));
            db.Set("new-key", "only-after-upload");
            db.RestoreFromArchive(download, password, folder.FullName);
            Assert.Empty(db.Get("new-key"));
            Assert.Equal("Private fixture", Assert.Single(db.Profiles()).Name);
            using var cloud = new CloudWorkspace(drive, Subject);
            Assert.Empty(await cloud.VersionsAsync(default));
            var other = new DriveArchive(drive, "someone-else");
            Assert.Empty(await other.HistoryAsync(default));
            await Assert.ThrowsAsync<DriveException>(() => other.DownloadAsync(file, default));
            await Assert.ThrowsAsync<DriveException>(() => other.UploadAsync(Source, id, content, default));
            await Assert.ThrowsAsync<DriveException>(() => backup.UploadAsync(OtherSource, id, content, default));
            Assert.Single(drive.Attempts);
        }
        finally { folder.Delete(true); }
    }

    // Transport-only fixture. The end-to-end test above exercises a real BackupVault file.
    static byte[] Envelope()
    {
        var bytes = new byte[616];
        "MFVAULT2"u8.CopyTo(bytes);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(32), 512);
        return bytes;
    }

    [Fact]
    public async Task InvalidNamesIdsFormatsSizesAndStaleSelectionsAreRejected()
    {
        var drive = new FakeDrive();
        var backups = new DriveArchive(drive, Subject);
        byte[] bytes = Envelope();
        string id = await backups.AllocateAsync(default);
        await Assert.ThrowsAsync<DriveException>(() => backups.UploadAsync(Source.ToUpperInvariant(), id, bytes, default));
        await Assert.ThrowsAsync<DriveException>(() => backups.UploadAsync(Source, "../invalid", bytes, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => backups.UploadAsync(Source, id, new byte[616], default));
        await Assert.ThrowsAsync<InvalidDataException>(() => backups.UploadAsync(Source, id, bytes[..100], default));
        Assert.Empty(drive.Attempts);
        Assert.True(await backups.UploadAsync(Source, id, bytes, default));
        var file = Assert.Single(await backups.HistoryAsync(default));
        await Assert.ThrowsAsync<DriveException>(() => backups.DownloadAsync(file with { Created = file.Created.AddDays(1) }, default));
        drive.Files[id] = (file, bytes[..200]);
        await Assert.ThrowsAsync<DriveException>(() => backups.DownloadAsync(file, default));
        await Assert.ThrowsAsync<DriveException>(() => backups.UploadAsync(Source, id, bytes, default));
        drive.Files[id] = (file with { Size = Ledger.MaxCloudImageBytes + 1L }, bytes);
        Assert.Empty(await backups.HistoryAsync(default));
        await Assert.ThrowsAsync<DriveException>(() => backups.DownloadAsync(drive.Files[id].File, default));
        drive.Files[id] = (file with { Name = file.Name + "-0" }, bytes);
        Assert.Empty(await backups.HistoryAsync(default));
        await Assert.ThrowsAsync<DriveException>(() => backups.UploadAsync(Source, id, bytes, default));
        Assert.Single(drive.Attempts);
    }

    [Fact]
    public async Task PruneStartsAfterReadBackAndPreservesVerifiedIdOnTiesAndOtherSources()
    {
        var drive = new FakeDrive();
        var fault = new FaultDrive(drive);
        var archive = new DriveArchive(fault, Subject);
        var bytes = Envelope();
        for (int i = 0; i < 8; i++)
            Assert.True(await archive.UploadAsync(Source, await archive.AllocateAsync(default), bytes, default));
        Assert.True(await archive.UploadAsync(OtherSource, "separate", bytes, default));
        Assert.True(await new DriveArchive(drive, "other").UploadAsync(Source, "another", bytes, default));
        await drive.CreateAsync("unrelated", "mf-v1-fff-0", bytes, default);
        var before = drive.Files.Keys.ToArray();
        string id = await archive.AllocateAsync(default);
        fault.Corrupt = true;
        await Assert.ThrowsAsync<DriveException>(() => archive.UploadAsync(Source, id, bytes, default));
        Assert.All(before, key => Assert.True(drive.Files.ContainsKey(key)));
        fault.Corrupt = false;
        fault.RefuseCleanup = true;
        Assert.False(await archive.UploadAsync(Source, id, bytes, default));
        Assert.Equal(10, (await archive.HistoryAsync(default)).Count);
        foreach (var (key, item) in drive.Files.ToArray())
            if (item.File.Name == drive.Files[id].File.Name)
                drive.Files[key] = (item.File with { Created = DateTimeOffset.UnixEpoch }, item.Content);
        fault.RefuseCleanup = false;
        Assert.True(await archive.UploadAsync(Source, id, bytes, default));
        var history = await archive.HistoryAsync(default);
        Assert.Equal(9, history.Count);
        Assert.Equal("separate", history.First().Id);
        Assert.Contains(history, f => f.Id == id);
        Assert.True(drive.Files.ContainsKey("another"));
        Assert.True(drive.Files.ContainsKey("unrelated"));
    }

    sealed class FaultDrive(ICloudDrive inner) : ICloudDrive
    {
        public bool Corrupt, RefuseCleanup;
        public Task<string> GenerateIdAsync(CancellationToken ct) => inner.GenerateIdAsync(ct);
        public Task<IReadOnlyList<CloudFile>> ListAsync(CancellationToken ct) => inner.ListAsync(ct);
        public Task CreateAsync(string id, string name, byte[] data, CancellationToken ct) => inner.CreateAsync(id, name, data, ct);
        public async Task<byte[]> DownloadAsync(string id, CancellationToken ct)
        {
            var bytes = await inner.DownloadAsync(id, ct);
            if (Corrupt) bytes[^1] ^= 1;
            return bytes;
        }
        public Task DeleteAsync(string id, CancellationToken ct) =>
            RefuseCleanup ? throw new DriveException(DriveFailure.Offline) : inner.DeleteAsync(id, ct);
        public Task<CloudQuota> QuotaAsync(CancellationToken ct) => inner.QuotaAsync(ct);
    }
}
