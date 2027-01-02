using System.Security.Cryptography;
using System.Text;

namespace MoneyFlow.Infrastructure;

/// <summary>Immutable encrypted local backups in Drive app data. A subject may
/// have several devices. Each device prunes only its own verified history.</summary>
public sealed class DriveArchive
{
    const int Retention = 8;
    const int MinimumBytes = 40 + DatabaseProtection.KeyBytes + 16 + 512 + 16;
    readonly ICloudDrive drive;
    readonly string prefix;

    public DriveArchive(ICloudDrive drive, string subject)
    {
        ArgumentNullException.ThrowIfNull(drive);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        this.drive = drive;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("MoneyFlow/backup/v1/" + subject));
        prefix = "mf-v1-b-" + Convert.ToHexStringLower(hash.AsSpan(0, 16)) + "-";
    }

    static bool ValidSource(ReadOnlySpan<char> source) =>
        source.Length == 32 && source.IndexOfAnyExcept("0123456789abcdef") < 0;

    static bool ValidId(string id) => id is { Length: > 0 and <= 256 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    static DriveException Conflict() => new(DriveFailure.Conflict);

    bool Owns(CloudFile file) => ValidId(file.Id) && file.Created != default &&
        file.Size is >= MinimumBytes and <= Ledger.MaxCloudImageBytes &&
        file.Name.StartsWith(prefix, StringComparison.Ordinal) &&
        ValidSource(file.Name.AsSpan(prefix.Length));

    public async Task<IReadOnlyList<CloudFile>> HistoryAsync(CancellationToken ct) =>
        (await drive.ListAsync(ct).ConfigureAwait(false)).Where(Owns)
            .OrderByDescending(f => f.Created).ThenBy(f => f.Id, StringComparer.Ordinal).ToArray();

    public async Task<string> AllocateAsync(CancellationToken ct)
    {
        var id = await drive.GenerateIdAsync(ct).ConfigureAwait(false);
        return ValidId(id) ? id : throw Conflict();
    }

    // The caller verifies the archive with its passphrase. Reject an accidental
    // plaintext export or truncated envelope before it can leave the device.
    static void RequireArchive(byte[] bytes)
    {
        if (bytes.Length is < MinimumBytes or > Ledger.MaxCloudImageBytes ||
            !bytes.AsSpan().StartsWith("MFVAULT2"u8))
            throw new InvalidDataException("Choose a valid encrypted MoneyFlow backup up to 256 MiB.");
    }

    public async Task<byte[]> DownloadAsync(CloudFile file, CancellationToken ct)
    {
        if (!Owns(file) || !(await HistoryAsync(ct).ConfigureAwait(false)).Contains(file)) throw Conflict();
        byte[] bytes = await drive.DownloadAsync(file.Id, ct).ConfigureAwait(false);
        if (bytes.Length != file.Size) throw Conflict();
        RequireArchive(bytes);
        return bytes;
    }

    /// <summary>Retry with the same ID and bytes until verified. False means the
    /// upload is verified but cleanup of older versions needs another attempt.</summary>
    public async Task<bool> UploadAsync(string source, string id, byte[] encrypted, CancellationToken ct)
    {
        if (!ValidSource(source) || !ValidId(id)) throw Conflict();
        RequireArchive(encrypted);
        var name = prefix + source;
        // Check the full namespace before creating. A conflicting ID may belong
        // to a cloud workspace or a backup from a different account or device.
        var files = await drive.ListAsync(ct).ConfigureAwait(false);
        if (!files.Any(f => f.Id == id))
        {
            await drive.CreateAsync(id, name, encrypted, ct).ConfigureAwait(false);
            files = await drive.ListAsync(ct).ConfigureAwait(false);
        }
        var saved = files.SingleOrDefault(f => f.Id == id);
        if (saved == null || saved.Name != name || saved.Size != encrypted.Length || !Owns(saved))
            throw Conflict();
        var remote = await drive.DownloadAsync(id, ct).ConfigureAwait(false);
        if (!remote.AsSpan().SequenceEqual(encrypted)) throw Conflict();

        // Never prune before read-back or retire the verified revision on a timestamp tie.
        var expired = files.Where(f => f.Id != id && f.Name == name && Owns(f))
            .OrderByDescending(f => f.Created).ThenBy(f => f.Id, StringComparer.Ordinal)
            .Skip(Retention - 1).Reverse();
        try
        {
            foreach (var old in expired) await drive.DeleteAsync(old.Id, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception) { return false; }
    }
}
