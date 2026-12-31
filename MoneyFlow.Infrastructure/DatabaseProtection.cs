using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using SQLitePCL;

namespace MoneyFlow.Infrastructure;

/// <summary>SQLite3 Multiple Ciphers with a random per-database key. The live key
/// is stored under Windows DPAPI, separated from the portable archive password.</summary>
public static class DatabaseProtection
{
    internal const int KeyBytes = 32;
    const string Missing = "The database and its Windows key must stay together. Preserve the data folder and restore a verified backup in a fresh workspace.";
    const string CannotUnlock = "Unable to unlock the financial database in this Windows account. Keep the original files and restore a verified backup in a fresh workspace.";
    static string WrappedKey(string database) => database + ".dpapi";

    public static bool RequiresMigration(string path)
    {
        if (!File.Exists(path)) return false;
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> prefix = stackalloc byte[16];
        return file.ReadAtLeast(prefix, prefix.Length, false) == prefix.Length && prefix.SequenceEqual("SQLite format 3\0"u8);
    }

    internal static SqliteOpenMode Prepare(string path)
    {
        if (RequiresMigration(path))
            throw new InvalidDataException("This database is unencrypted. Run MoneyFlow and verify an encrypted backup before upgrading it.");
        if (File.Exists(path))
        {
            if (!File.Exists(WrappedKey(path)) || new FileInfo(path).Length == 0) throw new InvalidDataException(Missing);
            return SqliteOpenMode.ReadWrite;
        }
        if (File.Exists(WrappedKey(path)) || HasSidecars(path)) throw new InvalidDataException(Missing);
        var key = RandomNumberGenerator.GetBytes(KeyBytes);
        try { SaveKey(path, key); }
        finally { CryptographicOperations.ZeroMemory(key); }
        return SqliteOpenMode.ReadWriteCreate;
    }

    static bool HasSidecars(string path) => File.Exists(path + "-journal") || File.Exists(path + "-wal") || File.Exists(path + "-shm");

    static void SaveKey(string path, byte[] secret)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("MoneyFlow requires Windows user data protection.");
        var wrapped = ProtectedData.Protect(secret, null, DataProtectionScope.CurrentUser);
        var destination = WrappedKey(path);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(wrapped);
                output.Flush(true);
            }
            File.Move(temp, destination);
        }
        finally { File.Delete(temp); }
    }

    static byte[] LoadKey(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("MoneyFlow requires Windows user data protection.");
        var file = new FileInfo(WrappedKey(path));
        if (!file.Exists || file.Length is <= 0 or > 65536) throw new InvalidDataException(Missing);
        try
        {
            var secret = ProtectedData.Unprotect(File.ReadAllBytes(file.FullName), null, DataProtectionScope.CurrentUser);
            if (secret.Length == KeyBytes) return secret;
            CryptographicOperations.ZeroMemory(secret);
            throw new InvalidDataException(CannotUnlock);
        }
        catch (CryptographicException) { throw new InvalidDataException(CannotUnlock); }
    }

    internal static SqliteConnection OpenLive(string path, SqliteOpenMode mode)
    {
        var secret = LoadKey(path);
        try { return OpenEncrypted(path, mode, secret); }
        catch (SqliteException e) when (e.SqliteErrorCode == raw.SQLITE_NOTADB) { throw new InvalidDataException(CannotUnlock); }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, Mode = mode, DefaultTimeout = 15
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    internal static SqliteConnection OpenEncrypted(string path, SqliteOpenMode mode, ReadOnlySpan<byte> secret)
    {
        if (secret.Length != KeyBytes) throw new InvalidDataException(CannotUnlock);
        if (mode != SqliteOpenMode.ReadWriteCreate && new FileInfo(path).Length == 0) throw new InvalidDataException(Missing);
        var c = Connect(path, mode);
        Span<byte> rawKey = stackalloc byte[4 + KeyBytes * 2];
        try
        {
            using var command = c.CreateCommand();
            command.CommandText = "PRAGMA cipher='chacha20'";
            if (command.ExecuteScalar() is not "chacha20")
                throw new InvalidOperationException("The SQLite encryption provider is unavailable.");
            // Supply the high-entropy key via the native interface, never via a
            // connection string or interpolated SQL. Require an active codec.
            "raw:"u8.CopyTo(rawKey);
            if (!Convert.TryToHexString(secret, rawKey[4..], out int n) || n != KeyBytes * 2 ||
                raw.sqlite3_key(c.Handle, rawKey) != raw.SQLITE_OK)
                throw new InvalidDataException(CannotUnlock);
            command.CommandText = "SELECT sqlite3mc_codec_data('cipher_salt')";
            if (command.ExecuteScalar() is not string { Length: 32 }) throw new InvalidDataException(CannotUnlock);
            command.CommandText = """
                PRAGMA trusted_schema=OFF;
                PRAGMA foreign_keys=ON;
                PRAGMA recursive_triggers=ON;
                PRAGMA synchronous=FULL;
                PRAGMA temp_store=MEMORY;
                """;
            command.ExecuteNonQuery();
            return c;
        }
        catch { c.Dispose(); throw; }
        finally { CryptographicOperations.ZeroMemory(rawKey); }
    }

    // VACUUM INTO re-packs pages when changing the reserved bytes needed by the
    // cipher. SQLite's online backup API cannot convert plaintext pages directly.
    // Use a parameter and only a generated, temporary filename. Never log the URI.
    internal static void ConvertLegacy(SqliteConnection source, string output, byte[] secret)
    {
        try
        {
            using var cmd = source.CreateCommand();
            cmd.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA temp_store=MEMORY; PRAGMA synchronous=FULL;";
            cmd.ExecuteNonQuery();
            long count = BackupVault.Validate(source);
            cmd.CommandText = "VACUUM INTO $file";
            cmd.Parameters.AddWithValue("$file", new Uri(Path.GetFullPath(output)).AbsoluteUri +
                "?cipher=chacha20&key=raw:" + Convert.ToHexString(secret));
            cmd.ExecuteNonQuery();
            if (RequiresMigration(output)) throw new InvalidDataException("Unable to encrypt the destination.");
            using var check = OpenEncrypted(output, SqliteOpenMode.ReadOnly, secret);
            if (BackupVault.Validate(check) != count) throw new InvalidDataException("The encrypted copy did not match the source.");
        }
        catch (SqliteException) { throw new InvalidDataException("Could not convert the legacy database. Check its integrity and available disk space."); }
    }

    /// <summary>Only called after explicit consent. The original stays unchanged
    /// until a checked encrypted candidate and portable archive both exist.</summary>
    public static string Migrate(string path, string backupFolder, string backupPassword)
    {
        BackupVault.ValidatePassword(backupPassword);
        path = Path.GetFullPath(path);
        if (!RequiresMigration(path)) throw new InvalidDataException("Select an existing plaintext MoneyFlow database.");
        if (HasSidecars(path))
            throw new InvalidDataException("Close other copies of MoneyFlow. If a recovery journal remains, recover the original with its previous version before upgrading.");
        string candidate = path + "." + Guid.NewGuid().ToString("N") + ".upgrade";
        // A power failure between installing the new key and replacing the old
        // database leaves a plaintext original and a valid, reusable wrapped key.
        bool pending = File.Exists(WrappedKey(path));
        var key = pending ? LoadKey(path) : RandomNumberGenerator.GetBytes(KeyBytes);
        try
        {
            using var guard = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using (var source = Connect(path, SqliteOpenMode.ReadOnly))
                ConvertLegacy(source, candidate, key);
            SaveKey(candidate, key);
            var safety = new BackupVault(candidate).Create(backupFolder, backupPassword);
            // Open the copy using the Windows-protected key and apply any current
            // schema migrations before touching the original database.
            new Ledger(candidate).Verify();
            if (HasSidecars(path) || HasSidecars(candidate)) throw new InvalidDataException("Database recovery pending. Close MoneyFlow before upgrading.");
            if (!pending) File.Move(WrappedKey(candidate), WrappedKey(path));
            File.Replace(candidate, path, null);
            return safety;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            File.Delete(WrappedKey(candidate));
            foreach (string suffix in new[]{ "", "-journal", "-wal", "-shm" }) File.Delete(candidate + suffix);
        }
    }
}
