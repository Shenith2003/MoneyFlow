using System.Globalization;
using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;

namespace MoneyFlow.Infrastructure;

/// <summary>Short-lived connections. Every mutation owns one immediate write transaction.</summary>
public sealed partial class Ledger : ILedger
{
    private const int SchemaVersion = 2;
    private const int ApplicationId = 0x4d464c57; // MFLW
    private readonly string connectionString;
    public string Path { get; }
    partial void InitializePlans(SqliteConnection db, SqliteTransaction tx);

    public Ledger(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path, ForeignKeys = true, Pooling = false, DefaultTimeout = 15,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
        Write((db, tx) =>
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
                using var stream = typeof(Ledger).Assembly.GetManifestResourceStream(
                    "MoneyFlow.Infrastructure.Migrations.001Ledger.sql")
                    ?? throw new InvalidDataException("The ledger migration is missing.");
                using var reader = new StreamReader(stream);
                Run(db, tx, reader.ReadToEnd());
                Run(db, tx, $"PRAGMA application_id={ApplicationId}; PRAGMA user_version=1;");
            }
            if (Scalar(db, tx, "SELECT 1 FROM LedgerTransactions WHERE Posted=0 LIMIT 1") != 0)
                throw new InvalidDataException("Unfinished ledger entries detected. Restore a verified backup.");
            if (version < 2)
            {
                using var stream = typeof(Ledger).Assembly.GetManifestResourceStream(
                    "MoneyFlow.Infrastructure.Migrations.002Profiles.sql")
                    ?? throw new InvalidDataException("The profile migration is missing.");
                using var reader = new StreamReader(stream);
                Run(db, tx, reader.ReadToEnd());
                Run(db, tx, "PRAGMA user_version=2;");
            }
            InitializePlans(db, tx);
            return true;
        });
        // Losing the original file while the app is open must not create a new database.
        connectionString = new SqliteConnectionStringBuilder(connectionString)
            { Mode = SqliteOpenMode.ReadWrite }.ToString();
    }

    public SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            Run(db, null, """
                PRAGMA synchronous=FULL;
                PRAGMA trusted_schema=OFF;
                PRAGMA recursive_triggers=ON;
                PRAGMA temp_store=MEMORY;
                """);
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal T Read<T>(Func<SqliteConnection, T> action)
    {
        using var db = Open();
        return action(db);
    }

    internal T Write<T>(Func<SqliteConnection, SqliteTransaction, T> action)
    {
        lock (RestoreGate.Sync)
        {
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            var result = action(db, tx);
            tx.Commit();
            return result;
        }
    }

    private static SqliteCommand Sql(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] args)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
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

    private static void Run(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] args)
    {
        using var command = Sql(db, tx, sql, args);
        command.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] args)
    {
        using var command = Sql(db, tx, sql, args);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static List<T> Query<T>(SqliteConnection db, SqliteTransaction? tx, string sql,
        Func<SqliteDataReader, T> map, params object?[] args)
    {
        using var command = Sql(db, tx, sql, args);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }
}
