using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using SQLitePCL;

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
                    using (var live = DatabaseProtection.OpenLive(database, SqliteOpenMode.ReadOnly))
                    using (var copy = snapshot.Open(SqliteOpenMode.ReadWriteCreate))
                    {
                        live.BackupDatabase(copy);
                        Validate(copy);
                    }
                    Transform(snapshot.Path, temporary, password, true, snapshot.Key);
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
            Transform(file, snapshot.Path, password, false, snapshot.Key);
            using var copy = snapshot.Open(SqliteOpenMode.ReadOnly);
            return Validate(copy);
        }
    }

    public string Restore(string file, string password, string safetyFolder)
    {
        lock (ArchiveSync)
        {
            using var snapshot = new Snapshot(database);
            Transform(file, snapshot.Path, password, false, snapshot.Key);
            using var copy = snapshot.Open(SqliteOpenMode.ReadOnly);
            Validate(copy);
            // No writes to the live database until the incoming archive and a
            // safety copy of the current records have independently verified.
            lock (RestoreGate.Sync)
            {
                var safety = Create(safetyFolder, password);
                using var live = DatabaseProtection.OpenLive(database, SqliteOpenMode.ReadWrite);
                copy.BackupDatabase(live);
                return safety;
            }
        }
    }

    internal static long Validate(SqliteConnection c, SqliteTransaction? tx = null)
    {
        object? Read([System.Diagnostics.CodeAnalysis.ConstantExpected] string query)
        {
            using var command = c.CreateCommand();
            command.Transaction = tx;
            // CA1857 enforces literal validation queries. No archive text enters SQL.
#pragma warning disable CA2100
            command.CommandText = query;
#pragma warning restore CA2100
            return command.ExecuteScalar();
        }
        var version = Read("PRAGMA user_version;");
        if (Read("PRAGMA application_id;") is not 0x4d464c57L ||
            version is not (1L or 2L) ||
            Read("PRAGMA integrity_check;") is not "ok" ||
            Read("PRAGMA foreign_key_check;") != null)
            throw new InvalidDataException("The backup format or database integrity check failed.");

        HashSet<string> Objects(string kind)
        {
            using var command = c.CreateCommand();
            command.Transaction = tx;
            command.CommandText = "SELECT name FROM sqlite_schema WHERE type=$kind";
            command.Parameters.AddWithValue("$kind", kind);
            using var reader = command.ExecuteReader();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read()) names.Add(reader.GetString(0));
            return names;
        }
        var tables = Objects("table");
        var triggers = Objects("trigger");
        if (!tables.IsSupersetOf(["Accounts","Profiles","CashCounts","CashCountItems","AuditLogs",
                "LedgerTransactions","LedgerEntries","SavingsContainers","Corrections","ExchangeRates","CountTransfers","UserSettings"]) ||
            !triggers.IsSupersetOf(["AccountIdentity","AccountOpening","BeginUnposted","NoJournalUpdate","NoJournalDelete","NewEntry",
                "NoEntryUpdate","NoEntryDelete","CheckBalance","NoAuditUpdate","NoAuditDelete"]) ||
            version is 2L && !tables.IsSupersetOf(["AllocationChanges","AccountShares","Contacts"]))
            throw new InvalidDataException("The ledger schema is incomplete.");

        // Independently versioned modules can be entirely absent in earlier
        // backups. Reject partial installs and future versions before restore.
        if (tables.Overlaps(["PlanningSchema","Plans","PlanAccounts","BillPayments","BillAmounts","DebtContacts"]))
        {
            if (!tables.IsSupersetOf(["PlanningSchema","Plans","PlanAccounts","BillPayments"]) ||
                Read("SELECT MAX(Version) FROM PlanningSchema;") is not long planVersion || planVersion is not (1 or 2 or 3) ||
                Read("SELECT MIN(Version) FROM PlanningSchema;") is not 1L ||
                Read("SELECT COUNT(*) FROM PlanningSchema;") is not long revisions || revisions != planVersion)
                throw new InvalidDataException("This planning schema is incomplete or unsupported.");
            if (Read("SELECT COUNT(*) FROM pragma_table_info('BillPayments') WHERE name IN ('JournalId','PlanId','Due');") is not 3L ||
                (planVersion == 3) != (Read("SELECT 1 FROM pragma_table_info('BillPayments') WHERE name='Discount';") is 1L))
                throw new InvalidDataException("The bill payment upgrade is incomplete.");
            if (Read("""
                SELECT 1 FROM BillPayments b
                LEFT JOIN Plans p ON p.Id=b.PlanId
                LEFT JOIN LedgerTransactions j ON j.Id=b.JournalId
                LEFT JOIN Accounts a ON a.Id=j.AccountId
                LEFT JOIN LedgerTransactions r ON r.OriginalId=j.Id AND r.Kind='Reversal'
                WHERE p.Id IS NULL OR p.Type NOT IN ('Bill','Subscription') OR j.Id IS NULL
                    OR j.Kind NOT IN ('Expense','CardPurchase') OR j.Amount<=0 OR a.Id IS NULL
                    OR a.ProfileId<>p.ProfileId OR a.Currency<>p.Currency
                    OR (j.Kind='CardPurchase' AND a.Kind<>'CreditCard') OR r.Date<j.Date
                LIMIT 1
                """) != null)
                throw new InvalidDataException("A bill payment does not match its expense, profile or currency.");
            if (planVersion == 1 && (tables.Overlaps(["BillAmounts","DebtContacts"]) ||
                Read("SELECT 1 FROM pragma_table_info('Plans') WHERE name IN ('Revision','Provider','Installments') LIMIT 1;") != null))
                throw new InvalidDataException("The planning upgrade is incomplete.");
            if (planVersion >= 2)
            {
                if (!tables.IsSupersetOf(["BillAmounts","DebtContacts","Contacts"]) ||
                    Read("SELECT COUNT(*) FROM pragma_table_info('Plans') WHERE name IN ('Revision','Provider','Installments');") is not 3L ||
                    Read("SELECT COUNT(*) FROM pragma_table_info('BillAmounts') WHERE name IN ('PlanId','Due','Amount');") is not 3L ||
                    Read("SELECT COUNT(*) FROM pragma_table_info('DebtContacts') WHERE name IN ('AccountId','ContactId','SubmissionKey');") is not 3L)
                    throw new InvalidDataException("Missing payment or debt data.");
                if (Read("""
                    SELECT 1 FROM DebtContacts d
                    LEFT JOIN Accounts a ON a.Id=d.AccountId LEFT JOIN Contacts c ON c.Id=d.ContactId
                    WHERE a.Id IS NULL OR c.Id IS NULL OR a.ProfileId<>c.ProfileId
                        OR a.Kind NOT IN ('Loan','Payable','Receivable')
                    UNION ALL
                    SELECT 1 FROM Plans p LEFT JOIN PlanAccounts pa ON pa.PlanId=p.Id
                    LEFT JOIN DebtContacts d ON d.AccountId=pa.AccountId
                    LEFT JOIN Contacts c ON c.Id=d.ContactId
                    WHERE p.Type='Loan' AND (d.AccountId IS NULL OR c.ProfileId<>p.ProfileId)
                    LIMIT 1
                    """) != null)
                    throw new InvalidDataException("A loan or debt has an invalid contact.");
                if (Read("""
                    SELECT 1 FROM BillAmounts b LEFT JOIN Plans p ON p.Id=b.PlanId
                    WHERE b.Amount<=0 OR p.Id IS NULL OR p.Type NOT IN ('Bill','Subscription')
                    UNION ALL
                    SELECT 1 FROM BillPayments b LEFT JOIN BillAmounts a ON a.PlanId=b.PlanId AND a.Due=b.Due
                    WHERE a.PlanId IS NULL LIMIT 1
                    """) != null)
                    throw new InvalidDataException("A bill amount or payment link is missing or invalid.");
                if (planVersion == 3 && !BillDiscountsValid(c, tx))
                    throw new InvalidDataException("A bill discount exceeds its invoice amount or is invalid.");
                if (planVersion == 3 && !BillPaymentsFit(c, tx))
                    throw new InvalidDataException("The combined payments exceed the supported range.");
            }
        }
        if (tables.Overlaps(["JournalToolsSchema","ReceiptFiles","JournalReceipts","RemovedJournals","CategoryPaths"]))
        {
            if (!tables.IsSupersetOf(["JournalToolsSchema","ReceiptFiles","JournalReceipts","RemovedJournals","CategoryPaths"]) ||
                !triggers.IsSupersetOf(["ReceiptFrozen","ReceiptPermanent"]) ||
                Read("SELECT MAX(Version) FROM JournalToolsSchema;") is not 1L)
                throw new InvalidDataException("This journal schema is incomplete or unsupported.");
            if (Read("SELECT 1 FROM ReceiptFiles WHERE Id NOT IN (SELECT FileId FROM JournalReceipts) LIMIT 1;") != null)
                throw new InvalidDataException("A stored receipt is missing its journal link.");
            using var command = c.CreateCommand();
            command.Transaction = tx;
            command.CommandText = "SELECT Name,Content,Digest FROM ReceiptFiles";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                // The digest covers the bytes, but a restored attachment must also
                // satisfy the same filename and size rules as Ledger.ReadReceipt.
                var receipt = new Receipt(reader.GetString(0), (byte[])reader.GetValue(1));
                try { receipt.Validate(); }
                catch (InvalidOperationException ex) { throw new InvalidDataException("Invalid stored receipt.", ex); }
                if (!SHA256.HashData(receipt.Content).AsSpan().SequenceEqual((byte[])reader.GetValue(2)))
                    throw new InvalidDataException("A stored receipt is damaged.");
            }
        }
        if (Read("SELECT 1 FROM LedgerTransactions t WHERE t.Posted<>1 OR NOT EXISTS (SELECT 1 FROM LedgerEntries e WHERE e.TransactionId=t.Id) LIMIT 1;") != null ||
            Read("SELECT 1 FROM LedgerEntries e JOIN LedgerTransactions t ON e.TransactionId=t.Id WHERE e.Date<>t.Date LIMIT 1;") != null ||
            Read("SELECT 1 FROM LedgerEntries GROUP BY TransactionId, Currency HAVING SUM(Amount)<>0 LIMIT 1;") != null)
            throw new InvalidDataException("The backup format, database or ledger integrity check failed.");
        JournalIntegrity.Validate(c, tx);
        ValidateReconciliations(c, tx);
        // The original request distinguishes a total entered on its own from
        // a denomination breakdown that has since lost some or all of its rows.
        if (Read("""
            SELECT 1 FROM CashCounts c LEFT JOIN CashCountItems i ON i.CountId=c.Id
            GROUP BY c.Id
            HAVING c.Actual IS NOT json_extract(c.Request,'$.Actual')
                OR c.Expected IS NOT json_extract(c.Request,'$.Expected')
                OR c.AccountId IS NOT json_extract(c.Request,'$.AccountId')
                OR COUNT(i.Id)<>COALESCE(json_array_length(c.Request,'$.Items'),0)
                OR (COUNT(i.Id)>0 AND SUM(i.Value*i.Quantity)<>c.Actual)
            LIMIT 1
            """) != null ||
            Read("""
            SELECT 1 FROM CashCounts c JOIN json_each(c.Request,'$.Items') item
            WHERE item.type<>'null' AND NOT EXISTS (
                SELECT 1 FROM CashCountItems i WHERE i.CountId=c.Id
                AND i.Value=json_extract(item.value,'$.Value')
                AND i.Coin=json_extract(item.value,'$.Coin')
                AND i.Quantity=json_extract(item.value,'$.Quantity')
            ) LIMIT 1
            """) != null)
            throw new InvalidDataException("A cash count no longer matches its recorded request.");
        return (long)Read("SELECT COUNT(*) FROM LedgerTransactions;")!;
    }

    // Cap total actual payments per plan at each instant, so summing payments
    // from multiple accounts and carrying credit always fits in minor units.
    internal static bool BillPaymentsFit(SqliteConnection c, SqliteTransaction? tx,long? planId=null)
    {
        using var cmd=c.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="""
            WITH payments AS (
                SELECT b.PlanId,j.Amount,j.Date AS PaidAt,r.Date AS ReversedAt
                FROM BillPayments b JOIN LedgerTransactions j ON j.Id=b.JournalId
                LEFT JOIN LedgerTransactions r ON r.OriginalId=j.Id AND r.Kind='Reversal'
                WHERE ($plan IS NULL OR b.PlanId=$plan) AND (r.Id IS NULL OR r.Date>j.Date)
            )
            SELECT PlanId,PaidAt AS Moment,Amount AS Delta FROM payments
            UNION ALL
            SELECT PlanId,ReversedAt,-Amount FROM payments WHERE ReversedAt IS NOT NULL
            ORDER BY PlanId,Moment,Delta
            """;
        cmd.Parameters.AddWithValue("$plan",(object?)planId??DBNull.Value);
        using var reader=cmd.ExecuteReader();
        long plan=0;
        decimal balance=0;
        while(reader.Read())
        {
            if(reader.GetInt64(0)!=plan){plan=reader.GetInt64(0);balance=0;}
            balance+=reader.GetInt64(2);
            if(balance is <0 or >long.MaxValue)return false;
        }
        return true;
    }

    // The same test runs under the payment write lock and on a backup snapshot.
    // Only discounts are capped by the gross invoice. Actual cash can create credit.
    internal static bool BillDiscountsValid(SqliteConnection c, SqliteTransaction? tx,
        long? planId = null, long? dueTicks = null)
    {
        using var command = c.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            WITH linked AS (
                SELECT b.PlanId,b.Due,b.Discount,a.Amount,j.Date AS PaidAt,r.Date AS ReversedAt
                FROM BillPayments b JOIN BillAmounts a ON a.PlanId=b.PlanId AND a.Due=b.Due
                JOIN LedgerTransactions j ON j.Id=b.JournalId
                LEFT JOIN LedgerTransactions r ON r.OriginalId=j.Id AND r.Kind='Reversal'
                WHERE ($plan IS NULL OR b.PlanId=$plan) AND ($due IS NULL OR b.Due=$due)
                    AND b.Discount IS NOT 0
            )
            SELECT PlanId,Due,Discount,Amount,PaidAt AS Moment,0 AS Removed,ReversedAt=PaidAt AS Voided FROM linked
            UNION ALL
            SELECT PlanId,Due,Discount,Amount,ReversedAt,1,0 FROM linked WHERE ReversedAt>PaidAt
            ORDER BY PlanId,Due,Moment,Removed DESC
            """;
        command.Parameters.AddWithValue("$plan", (object?)planId ?? DBNull.Value);
        command.Parameters.AddWithValue("$due", (object?)dueTicks ?? DBNull.Value);
        using var rows = command.ExecuteReader();
        (long Plan, long Due)? invoice = null;
        long total = 0;
        while (rows.Read())
        {
            var key = (rows.GetInt64(0), rows.GetInt64(1));
            if (invoice != key) { invoice = key; total = 0; }
            if (rows.GetValue(2) is not long discount || discount < 0 || discount > rows.GetInt64(3)) return false;
            // Same-tick voids never contribute. Other reversals free their discount
            // before new payments at that instant. Test capacity before adding.
            if (!rows.IsDBNull(6) && rows.GetBoolean(6)) continue;
            if (rows.GetBoolean(5))
            {
                if (discount > total) return false;
                total -= discount;
            }
            else
            {
                if (discount > rows.GetInt64(3) - total) return false;
                total += discount;
            }
        }
        return true;
    }

    // Check historical requests against their original linked postings, even
    // when a later reversal or a backdated transaction changes today's balance.
    static void ValidateReconciliations(SqliteConnection c, SqliteTransaction? tx)
    {
        const string error = "A cash count or linked posting no longer matches its recorded request.";
        using var command = c.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT c.Id,c.Request,c.AccountId,c.Expected,c.Actual,c.Date,c.Notes,c.Key,
                c.AdjustmentId,a.Amount,m.TransactionId,t.OtherId,t.Amount
            FROM CashCounts c
            LEFT JOIN LedgerTransactions a ON a.Id=c.AdjustmentId AND a.Kind='Adjustment'
                AND a.AccountId=c.AccountId AND a.Date=c.Date
            LEFT JOIN CountTransfers m ON m.CountId=c.Id
            LEFT JOIN LedgerTransactions t ON t.Id=m.TransactionId AND t.Kind='SavingsWithdrawal'
                AND t.AccountId=c.AccountId AND t.Date=c.Date
            ORDER BY c.Id,m.TransactionId
            """;
        using var reader = command.ExecuteReader();
        long? count = null;
        var destinations = new Dictionary<long, long>();
        while (reader.Read())
        {
            if (count != reader.GetInt64(0))
            {
                if (destinations.Count != 0) throw new InvalidDataException(error);
                count = reader.GetInt64(0);
                Reconciliation request;
                try
                {
                    request = JsonSerializer.Deserialize<Reconciliation>(reader.GetString(1))
                        ?? throw new InvalidDataException(error);
                }
                catch (JsonException ex) { throw new InvalidDataException(error, ex); }
                if (request.AccountId != reader.GetInt64(2) || request.Expected != reader.GetInt64(3) ||
                    request.Actual != reader.GetInt64(4) || request.Date.Ticks != reader.GetInt64(5) ||
                    request.Notes != reader.GetString(6) || request.Key != (reader.IsDBNull(7) ? null : reader.GetString(7)))
                    throw new InvalidDataException(error);

                bool adjusted = request.Approve && request.Actual != request.Expected;
                bool linked = !reader.IsDBNull(8);
                if (adjusted != linked ||
                    adjusted && (reader.IsDBNull(9) || reader.GetInt64(9) != (decimal)request.Actual - request.Expected))
                    throw new InvalidDataException(error);
                foreach (var item in request.Distribute ?? [])
                    if (item is null || item.Amount <= 0 || !destinations.TryAdd(item.AccountId, item.Amount))
                        throw new InvalidDataException(error);
            }
            if (!reader.IsDBNull(10) && (reader.IsDBNull(11) ||
                !destinations.Remove(reader.GetInt64(11), out var amount) || amount != reader.GetInt64(12)))
                throw new InvalidDataException(error);
        }
        if (destinations.Count != 0) throw new InvalidDataException(error);
    }

    static void Transform(string input, string output, string password, bool encrypt, byte[] snapshotKey)
    {
        ValidatePassword(password);
        using var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[40]; // 8 magic, 16 salt, 8 nonce prefix, 8 plaintext length
        if (encrypt)
        {
            "MFVAULT2"u8.CopyTo(header);
            RandomNumberGenerator.Fill(header[8..32]);
            BinaryPrimitives.WriteInt64LittleEndian(header[32..], source.Length);
        }
        else if (source.ReadAtLeast(header, header.Length, false) != header.Length)
            throw new InvalidDataException("The archive header is incomplete.");
        var length = BinaryPrimitives.ReadInt64LittleEndian(header[32..]);
        bool legacy = header[..8].SequenceEqual("MFVAULT1"u8);
        if ((!legacy && !header[..8].SequenceEqual("MFVAULT2"u8)) || length < 512 || length % 512 != 0 || length > 1L << 40 ||
            !encrypt && source.Length != header.Length + (legacy ? 0 : DatabaseProtection.KeyBytes + Tag) +
                length + Tag * ((length + Chunk - 1) / Chunk))
            throw new InvalidDataException("The archive is incomplete or has an unsupported format.");

        // v1 contained a plaintext SQLite image *inside* its encrypted archive.
        // Never materialize that image on disk. Stream it into SQLite-owned memory.
        using var legacyImage = legacy ? new LegacyImage(length) : null;
        using var destination = legacy ? null : new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (encrypt) destination!.Write(header);
        var key = AppCredential.Derive(password, header[8..24]);
        var data = new byte[Chunk];
        var result = new byte[Chunk];
        try
        {
            using var aes = new AesGcm(key, Tag);
            Span<byte> tag = stackalloc byte[Tag], nonce = stackalloc byte[12];
            header[24..32].CopyTo(nonce);
            if (!legacy)
            {
                // V2 includes an independent one-use database key sealed under
                // the archive passphrase. The live Windows key never leaves DPAPI.
                BinaryPrimitives.WriteUInt32BigEndian(nonce[8..], uint.MaxValue);
                Span<byte> sealedKey = stackalloc byte[DatabaseProtection.KeyBytes];
                if (encrypt)
                {
                    aes.Encrypt(nonce, snapshotKey, sealedKey, tag, header);
                    destination!.Write(sealedKey);
                    destination.Write(tag);
                }
                else
                {
                    source.ReadExactly(sealedKey);
                    source.ReadExactly(tag);
                    aes.Decrypt(nonce, sealedKey, tag, snapshotKey, header);
                }
            }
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
                    destination!.Write(transformed);
                    destination.Write(tag);
                }
                else
                {
                    source.ReadExactly(tag);
                    aes.Decrypt(nonce, block, tag, transformed, header);
                    if (legacy) legacyImage!.Copy(result, size, offset);
                    else destination!.Write(transformed);
                }
            }
            if (legacy) legacyImage!.ConvertInto(output, snapshotKey);
            else destination!.Flush(true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(data);
            CryptographicOperations.ZeroMemory(result);
        }
    }

    sealed class LegacyImage : IDisposable
    {
        private readonly long length;
        private readonly IntPtr memory;
        // Construct the managed provider before the first native allocation,
        // including when verifying a legacy file before opening a ledger.
        private readonly SqliteConnection source = new("Data Source=:memory:;Pooling=False");

        public LegacyImage(long size)
        {
            if (size > 1L << 30) throw new InvalidDataException("Legacy archives above 1 GiB must be migrated using their original database.");
            length = size;
            memory = raw.sqlite3_malloc64(size + 32);
            if (memory == IntPtr.Zero) throw new InvalidOperationException("Insufficient memory for a legacy snapshot.");
            Marshal.Copy(new byte[32], 0, memory + (int)size, 32);
        }
        public void Copy(byte[] buffer, int count, long offset) => Marshal.Copy(buffer, 0, memory + (int)offset, count);

        public void ConvertInto(string output, byte[] snapshotKey)
        {
            source.Open();
            if (raw.sqlite3_deserialize(source.Handle, "main", memory, length, length, raw.SQLITE_DESERIALIZE_READONLY) != raw.SQLITE_OK)
                throw new InvalidDataException("Unable to read the legacy database image.");
            DatabaseProtection.ConvertLegacy(source, output, snapshotKey);
        }

        public void Dispose()
        {
            source.Dispose();
            var blank = new byte[Chunk];
            for (long offset = 0; offset < length; offset += Chunk)
                Copy(blank, (int)Math.Min(Chunk, length - offset), offset);
            raw.sqlite3_free(memory);
        }
    }

    sealed class Snapshot(string database) : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(database)!, $".snapshot-{Guid.NewGuid():N}.tmp");
        public byte[] Key { get; } = RandomNumberGenerator.GetBytes(DatabaseProtection.KeyBytes);
        public SqliteConnection Open(SqliteOpenMode mode) => DatabaseProtection.OpenEncrypted(Path, mode, Key);
        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(Key);
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
                File.Delete(Path + suffix);
        }
    }
}
