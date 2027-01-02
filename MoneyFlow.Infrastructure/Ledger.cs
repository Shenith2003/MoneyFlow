using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using SQLitePCL;

namespace MoneyFlow.Infrastructure;

/// <summary>Every mutation owns one immediate write transaction. Local connections
/// are short-lived. Cloud workspaces use a private in-memory connection.</summary>
public sealed partial class Ledger : ILedger, IDisposable
{
    private const int SchemaVersion = 2;
    private const int ApplicationId = 0x4d464c57; // MFLW
    private readonly SqliteOpenMode mode;
    public string Path { get; }
    /// <summary>Raised on the writer's thread after a local commit or archive
    /// restore. Mark the workspace dirty here and queue backup work separately.</summary>
    public event Action? LocalChanged;
    partial void InitializePlans(SqliteConnection db, SqliteTransaction tx);

    public Ledger(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        mode = DatabaseProtection.Prepare(Path);
        Write(Initialize);
        // Losing the original file while the app is open must not create a new database.
        mode = SqliteOpenMode.ReadWrite;
    }

    private bool Initialize(SqliteConnection db, SqliteTransaction tx)
    {
        var version = Scalar(db, tx, "PRAGMA user_version");
        var id = Scalar(db, tx, "PRAGMA application_id");
        if (version > SchemaVersion)
            throw new InvalidDataException("This file requires a newer version of MoneyFlow.");
        if (id != ApplicationId && (id != 0 || version != 0 ||
            Scalar(db, tx, "SELECT count(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'") != 0))
            throw new InvalidDataException("This is not a MoneyFlow database.");
        if (version < 1)
        {
            ApplyMigration(db,tx,"001Ledger.sql");
            Run(db, tx, "PRAGMA application_id=0x4d464c57; PRAGMA user_version=1;");
        }
        if (Scalar(db, tx, "SELECT 1 FROM LedgerTransactions WHERE Posted=0 LIMIT 1") != 0)
            throw new InvalidDataException("Unfinished ledger entries detected. Restore a verified backup.");
        if (version < 2)
        {
            ApplyMigration(db,tx,"002Profiles.sql");
            Run(db, tx, "PRAGMA user_version=2;");
        }
        InitializePlans(db, tx);
        Run(db,tx,"CREATE INDEX IF NOT EXISTS AuditEntity ON AuditLogs(Entity,EntityId)");
        return true;
    }

    public SqliteConnection Open() => IsMemory ? OpenMemorySnapshot() : DatabaseProtection.OpenLive(Path, mode);

    internal T Read<T>(Func<SqliteConnection, T> action)
    {
        if (IsMemory)
        {
            lock (memoryGate) return action(ActiveMemory);
        }
        using var db = Open();
        return action(db);
    }

    internal T Write<T>(Func<SqliteConnection, SqliteTransaction, T> action)
    {
        if (IsMemory) return WriteMemory(action);
        T result;
        bool changed;
        lock (RestoreGate.Sync)
        {
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            var before = raw.sqlite3_total_changes(db.Handle);
            result = action(db, tx);
            tx.Commit();
            changed = raw.sqlite3_total_changes(db.Handle) != before;
        }
        // An idempotent posting can return its original ID without changing any rows.
        if (changed) NotifyLocalChanged();
        return result;
    }

    public string RestoreFromArchive(string file, string password, string safetyFolder)
    {
        if (IsMemory) throw new InvalidOperationException("Choose a local workspace to restore an archive.");
        string safety = new BackupVault(Path).Restore(file, password, safetyFolder);
        NotifyLocalChanged();
        return safety;
    }

    private void NotifyLocalChanged()
    {
        // The change is durable. An observer failure must never prompt the user
        // to re-enter a payment or prevent the other observers from running.
        foreach (var notify in Delegate.EnumerateInvocationList(LocalChanged))
        {
            try { notify(); }
            catch (Exception) { }
        }
    }

    private static void ApplyMigration(SqliteConnection db, SqliteTransaction tx, [ConstantExpected] string file)
    {
        if(file is not ("001Ledger.sql" or "002Profiles.sql" or "003JournalTools.sql"))
            throw new InvalidDataException("Unknown ledger migration.");
        using var source=typeof(Ledger).Assembly.GetManifestResourceStream("MoneyFlow.Infrastructure.Migrations."+file)
            ?? throw new InvalidDataException("Missing ledger migration.");
        using var reader=new StreamReader(source);
        using var command=db.CreateCommand();
        command.Transaction=tx;
        // Only embedded, allowlisted resources are accepted. Never read SQL from disk.
#pragma warning disable CA2100
        command.CommandText=reader.ReadToEnd();
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private static SqliteCommand Sql(SqliteConnection db, SqliteTransaction? tx, [ConstantExpected] string sql, params object?[] args)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        // CA1857 enforces compile-time SQL at each call site. User values are bound below.
#pragma warning disable CA2100
        command.CommandText = sql;
#pragma warning restore CA2100
        for (var i = 0; i < args.Length; i++)
            command.Parameters.AddWithValue($"@p{i}", args[i] switch
            {
                null => DBNull.Value,
                DateTime time => time.Ticks,
                DateOnly date => date.DayNumber,
                Enum value => value.ToString(),
                decimal value => value.ToString(CultureInfo.InvariantCulture),
                var value => value
            });
        return command;
    }

    private static void Run(SqliteConnection db, SqliteTransaction? tx, [ConstantExpected] string sql, params object?[] args)
    {
        using var command = Sql(db, tx, sql, args);
        command.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection db, SqliteTransaction? tx, [ConstantExpected] string sql, params object?[] args)
    {
        using var command = Sql(db, tx, sql, args);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static List<T> Query<T>(SqliteConnection db, SqliteTransaction? tx, [ConstantExpected] string sql,
        Func<SqliteDataReader, T> map, params object?[] args)
    {
        using var command = Sql(db, tx, sql, args);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }
}
