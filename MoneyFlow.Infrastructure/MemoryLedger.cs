using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MoneyFlow.Infrastructure;

public sealed partial class Ledger
{
    // Bound simultaneous working copies during validation, publication and recovery.
    public const int MaxCloudImageBytes = 256 * 1024 * 1024;
    private readonly object memoryGate = new();
    private readonly object publishGate = new();
    private SqliteConnection? active;
    private Action<byte[]>? publish;
    private bool publishing;
    public bool IsMemory => mode == SqliteOpenMode.Memory;
    private SqliteConnection ActiveMemory => active ?? throw new ObjectDisposedException(nameof(Ledger));

    /// <summary>Creates a private workspace without a database file, key file,
    /// pooled connection or SQLite disk journal. The caller owns the input bytes.</summary>
    public static Ledger CreateMemory(byte[]? image = null) => new(image, SqliteOpenMode.Memory);

    // Swap a verified remote snapshot without publishing it again.
    public void AdoptVerified(Ledger incoming)
    {
        if (!IsMemory || !incoming.IsMemory || ReferenceEquals(this,incoming))
            throw new InvalidOperationException("Choose another in-memory workspace.");
        var bytes = incoming.ExportImage();
        try
        {
            lock (publishGate)
            {
                if (publishing) throw new InvalidOperationException("Finish saving first.");
                lock (memoryGate)
                {
                    var previous = ActiveMemory;
                    active = NewMemory(bytes);
                    previous.Dispose();
                }
            }
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
    }

    private Ledger(byte[]? image, SqliteOpenMode memoryMode)
    {
        Path = ":memory:";
        mode = memoryMode;
        var db = NewMemory(image);
        try
        {
            // Validate before migrations as well as after. An invalid input must
            // never turn into a new, empty database that could replace real data.
            if (image != null) BackupVault.Validate(db);
            using (var tx = db.BeginTransaction(deferred:false))
            {
                Initialize(db, tx);
                tx.Commit();
            }
            BackupVault.Validate(db);
            active = db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    /// <summary>Set before exposing the workspace to the user. A staging or
    /// preview ledger has no callback. Return only after the remote revision is
    /// confirmed, or throw to discard the mutation. Bytes are cleared on return.</summary>
    public Action<byte[]>? CommitCloud
    {
        get { lock (publishGate) return publish; }
        set
        {
            if (!IsMemory) throw new InvalidOperationException("A local ledger cannot publish automatically.");
            lock (publishGate)
            {
                ObjectDisposedException.ThrowIf(active == null, this);
                if (publishing) throw new InvalidOperationException("A cloud save is in progress.");
                publish = value;
            }
        }
    }

    /// <summary>Returns a validated plaintext SQLite image for immediate
    /// encryption. The caller is responsible for clearing it after use.</summary>
    public byte[] ExportImage() => Read(db =>
    {
        using var tx = db.BeginTransaction(deferred:true);
        BackupVault.Validate(db, tx);
        // Read the decrypted pager within the same snapshot. This also works
        // for SQLite3MC pages with encryption-reserved bytes, without a temp file.
        var image = Serialize(db, tx);
        try { tx.Commit(); return image; }
        catch { CryptographicOperations.ZeroMemory(image); throw; }
    });

    // Audit reports need a disposable connection. Return a read-only copy so
    // no external SQL write can bypass publication or mutate the active ledger.
    private SqliteConnection OpenMemorySnapshot()
    {
        lock (memoryGate)
        {
            var snapshot = NewMemory(source:ActiveMemory);
            try { Run(snapshot, null, "PRAGMA query_only=ON"); return snapshot; }
            catch { snapshot.Dispose(); throw; }
        }
    }

    private T WriteMemory<T>(Func<SqliteConnection,SqliteTransaction,T> action)
    {
        lock (publishGate)
        {
            if (publishing) throw new InvalidOperationException("A cloud save is in progress.");
            SqliteConnection? candidate;
            lock (memoryGate) candidate = NewMemory(source:ActiveMemory);
            publishing = true;
            try
            {
                var before = raw.sqlite3_total_changes(candidate.Handle);
                T result;
                using (var tx = candidate.BeginTransaction(deferred:false))
                {
                    result = action(candidate, tx);
                    tx.Commit();
                }
                // An idempotent retry may return the previous journal untouched.
                if (raw.sqlite3_total_changes(candidate.Handle) == before) return result;
                if (publish != null)
                {
                    BackupVault.Validate(candidate);
                    var image = Serialize(candidate, null);
                    try { publish(image); }
                    finally { CryptographicOperations.ZeroMemory(image); }
                }
                // Concurrent readers saw only the previous confirmed revision.
                // Swap just once after acceptance. On failure dispose the candidate.
                lock (memoryGate) (active, candidate) = (candidate, active);
                return result;
            }
            finally
            {
                publishing = false;
                candidate?.Dispose();
            }
        }
    }

    private static SqliteConnection NewMemory(byte[]? image = null, SqliteConnection? source = null)
    {
        var db = new SqliteConnection("Data Source=:memory:;Mode=Memory;Cache=Private;Pooling=False");
        try
        {
            db.Open();
            if (image != null || source != null)
            {
                IntPtr buffer;
                int length;
                if (image != null)
                {
                    CheckImage(image);
                    length = image.Length;
                    buffer = raw.sqlite3_malloc64(length);
                    if (buffer == IntPtr.Zero) throw new InvalidOperationException("Insufficient memory to open the workspace.");
                    try { Marshal.Copy(image, 0, buffer, length); }
                    catch { EraseAndFree(buffer, length); throw; }
                }
                else buffer = CopyPages(source!, null, out length);
                // SQLite owns and frees this allocation even on deserialize errors.
                int flags = raw.SQLITE_DESERIALIZE_FREEONCLOSE | raw.SQLITE_DESERIALIZE_RESIZEABLE;
                if (raw.sqlite3_deserialize(db.Handle, "main", buffer, length, length, flags) != raw.SQLITE_OK)
                    throw new InvalidDataException("Unable to load the cloud workspace.");
            }
            Run(db, null, """
                PRAGMA trusted_schema=OFF;
                PRAGMA temp_store=MEMORY;
                PRAGMA journal_mode=MEMORY;
                PRAGMA secure_delete=ON;
                PRAGMA foreign_keys=ON;
                PRAGMA recursive_triggers=ON;
                """);
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static void CheckImage(byte[] image)
    {
        if (image.Length is < 512 or > MaxCloudImageBytes ||
            !image.AsSpan(0,16).SequenceEqual("SQLite format 3\0"u8) ||
            image[18] != 1 || image[19] != 1 ||
            BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(68)) != ApplicationId)
            throw new InvalidDataException("Invalid or unsupported MoneyFlow cloud image.");
        int pageSize = BinaryPrimitives.ReadUInt16BigEndian(image.AsSpan(16));
        if (pageSize == 1) pageSize = 65536;
        long pages = BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(28));
        if (pageSize < 512 || (pageSize & (pageSize-1)) != 0 || pages * pageSize != image.Length)
            throw new InvalidDataException("The cloud workspace has an invalid page count.");
    }

    private static IntPtr CopyPages(SqliteConnection db, SqliteTransaction? tx, out int length)
    {
        long bytes = checked(Scalar(db,tx,"PRAGMA page_size") * Scalar(db,tx,"PRAGMA page_count"));
        if (bytes is < 512 or > MaxCloudImageBytes)
            throw new InvalidDataException("The workspace exceeds the supported cloud snapshot size.");
        length = (int)bytes;
        var buffer = raw.sqlite3_serialize(db.Handle, "main", out long size, 0);
        if (buffer == IntPtr.Zero) throw new InvalidOperationException("Unable to copy the workspace in memory.");
        if (size == bytes) return buffer;
        raw.sqlite3_free(buffer);
        throw new InvalidDataException("The workspace changed while taking a snapshot.");
    }

    private static byte[] Serialize(SqliteConnection db, SqliteTransaction? tx)
    {
        var buffer = CopyPages(db, tx, out int length);
        try
        {
            var result = new byte[length];
            try
            {
                Marshal.Copy(buffer, result, 0, length);
                CheckImage(result);
                return result;
            }
            catch { CryptographicOperations.ZeroMemory(result); throw; }
        }
        finally { EraseAndFree(buffer, length); }
    }

    private static readonly byte[] Blank = new byte[64 * 1024];
    private static void EraseAndFree(IntPtr buffer, int length)
    {
        try
        {
            for (int offset = 0; offset < length; offset += Blank.Length)
                Marshal.Copy(Blank, 0, buffer + offset, Math.Min(Blank.Length, length - offset));
        }
        finally { raw.sqlite3_free(buffer); }
    }

    public void Dispose()
    {
        if (!IsMemory) return;
        lock (publishGate)
        lock (memoryGate)
        {
            if (publishing) throw new InvalidOperationException("A cloud save is in progress.");
            publish = null;
            active?.Dispose();
            active = null;
        }
    }
}
