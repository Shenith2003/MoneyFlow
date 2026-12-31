using Microsoft.Data.Sqlite;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MoneyFlow.Infrastructure;

// Serialize the pre-restore snapshot and replacement with all app database
// writes. Readers can continue until SQLite takes the destination write lock.
internal static class RestoreGate
{
    internal static readonly object Sync = new();
}

public static class AppCredential
{
    const int Iterations = 600_000;

    public static byte[] Create(string secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 6 ||
            (secret.Length < 12 && !secret.All(char.IsAsciiDigit)))
            throw new ArgumentException("Use at least 12 characters or a numeric PIN of 6 or more digits.");
        var salt = RandomNumberGenerator.GetBytes(16);
        return [..salt, ..Derive(secret, salt)];
    }

    public static bool Verify(string secret, byte[] verifier)
    {
        if (verifier.Length != 48) return false;
        var hashed = Derive(secret, verifier.AsSpan(0, 16));
        try { return CryptographicOperations.FixedTimeEquals(hashed, verifier.AsSpan(16)); }
        finally { CryptographicOperations.ZeroMemory(hashed); }
    }

    internal static byte[] Derive(string secret, ReadOnlySpan<byte> salt) =>
        Rfc2898DeriveBytes.Pbkdf2(secret, salt, Iterations, HashAlgorithmName.SHA256, 32);
}

/// <summary>
/// SQLite online snapshots. Live database files, WAL and SHM are never moved.
/// The archive authenticates the full header, length and position of each chunk.
/// </summary>
public sealed class BackupVault(string databasePath)
{
    const int Chunk = 1024 * 1024, Tag = 16;
    readonly string database = Path.GetFullPath(databasePath);
    static readonly object ArchiveSync = new();

    public static void ValidatePassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 12)
            throw new ArgumentException("Use a backup passphrase of at least 12 characters.");
    }

    public string Create(string folder, string password, bool automatic = false)
    {
        ValidatePassword(password);
        lock (ArchiveSync)
        {
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"MoneyFlow-{(automatic ? "auto" : "manual")}-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.mfb");
            var temporary = file + ".partial";
            try
            {
                using (var snapshot = new Snapshot(database))
                {
                    using (var live = Connect(database, SqliteOpenMode.ReadOnly))
                    using (var copy = Connect(snapshot.Path, SqliteOpenMode.ReadWriteCreate))
                    {
                        live.BackupDatabase(copy);
                        Validate(copy);
                    }
                    Transform(snapshot.Path, temporary, password, true);
                }
                Verify(temporary, password);
                File.Move(temporary, file);
                return file;
            }
            finally { File.Delete(temporary); }
        }
    }

    public long Verify(string file, string password)
    {
        lock (ArchiveSync)
        {
            using var snapshot = new Snapshot(database);
            Transform(file, snapshot.Path, password, false);
            using var copy = Connect(snapshot.Path, SqliteOpenMode.ReadOnly);
            return Validate(copy);
        }
    }

    public string Restore(string file, string password, string safetyFolder)
    {
        lock (ArchiveSync)
        {
            using var snapshot = new Snapshot(database);
            Transform(file, snapshot.Path, password, false);
            using var copy = Connect(snapshot.Path, SqliteOpenMode.ReadOnly);
            Validate(copy);
            // No writes to the live database until the incoming archive and a
            // safety copy of the current records have independently verified.
            lock (RestoreGate.Sync)
            {
                var safety = Create(safetyFolder, password);
                using var live = Connect(database, SqliteOpenMode.ReadWrite);
                copy.BackupDatabase(live);
                return safety;
            }
        }
    }

    static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, Mode = mode, ForeignKeys = true
        }.ToString());
        try
        {
            c.Open();
            using var command = c.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema=OFF;";
            command.ExecuteNonQuery();
            return c;
        }
        catch { c.Dispose(); throw; }
    }

    static long Validate(SqliteConnection c)
    {
        object? Read(string query)
        {
            using var command = c.CreateCommand();
            command.CommandText = query;
            return command.ExecuteScalar();
        }
        if (Read("PRAGMA application_id;") is not 0x4d464c57L ||
            Read("PRAGMA user_version;") is not (1L or 2L) ||
            Read("PRAGMA integrity_check;") is not "ok" ||
            Read("PRAGMA foreign_key_check;") != null ||
            Read("SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND lower(name) IN ('accounts','profiles','cashcounts','cashcountitems','auditlogs','ledgertransactions','ledgerentries');") is not 7L ||
            Read("SELECT 1 FROM LedgerTransactions t WHERE t.Posted<>1 OR NOT EXISTS (SELECT 1 FROM LedgerEntries e WHERE e.TransactionId=t.Id) LIMIT 1;") != null ||
            Read("SELECT 1 FROM LedgerEntries e JOIN LedgerTransactions t ON e.TransactionId=t.Id WHERE e.Date<>t.Date LIMIT 1;") != null ||
            Read("SELECT 1 FROM LedgerEntries GROUP BY TransactionId, Currency HAVING SUM(Amount)<>0 LIMIT 1;") != null ||
            Read("SELECT 1 FROM CashCounts c JOIN CashCountItems i ON i.CountId=c.Id GROUP BY c.Id HAVING SUM(i.Value*i.Quantity)<>c.Actual LIMIT 1;") != null)
            throw new InvalidDataException("The backup format, database or ledger integrity check failed.");
        return (long)Read("SELECT COUNT(*) FROM LedgerTransactions;")!;
    }

    static void Transform(string input, string output, string password, bool encrypt)
    {
        ValidatePassword(password);
        using var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[40]; // 8 magic, 16 salt, 8 nonce prefix, 8 plaintext length
        if (encrypt)
        {
            "MFVAULT1"u8.CopyTo(header);
            RandomNumberGenerator.Fill(header[8..32]);
            BinaryPrimitives.WriteInt64LittleEndian(header[32..], source.Length);
        }
        else source.ReadExactly(header);
        var length = BinaryPrimitives.ReadInt64LittleEndian(header[32..]);
        if (!header[..8].SequenceEqual("MFVAULT1"u8) || length <= 0 || length > 1L << 40 ||
            !encrypt && source.Length != header.Length + length + Tag * ((length + Chunk - 1) / Chunk))
            throw new InvalidDataException("The archive is incomplete or has an unsupported format.");

        using var destination = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (encrypt) destination.Write(header);
        var key = AppCredential.Derive(password, header[8..24]);
        var data = new byte[Chunk];
        var result = new byte[Chunk];
        try
        {
            using var aes = new AesGcm(key, Tag);
            Span<byte> tag = stackalloc byte[Tag], nonce = stackalloc byte[12];
            header[24..32].CopyTo(nonce);
            for (long offset = 0; offset < length; offset += Chunk)
            {
                BinaryPrimitives.WriteUInt32BigEndian(nonce[8..], checked((uint)(offset / Chunk)));
                var size = (int)Math.Min(Chunk, length - offset);
                var block = data.AsSpan(0, size);
                var transformed = result.AsSpan(0, size);
                source.ReadExactly(block);
                if (encrypt)
                {
                    aes.Encrypt(nonce, block, transformed, tag, header);
                    destination.Write(transformed);
                    destination.Write(tag);
                }
                else
                {
                    source.ReadExactly(tag);
                    aes.Decrypt(nonce, block, tag, transformed, header);
                    destination.Write(transformed);
                }
            }
            destination.Flush(true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(data);
            CryptographicOperations.ZeroMemory(result);
        }
    }

    sealed class Snapshot(string database) : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(database)!, $".snapshot-{Guid.NewGuid():N}.tmp");
        public void Dispose()
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
                File.Delete(Path + suffix);
        }
    }
}
