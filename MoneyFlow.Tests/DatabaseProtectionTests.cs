using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using Xunit.Abstractions;

namespace MoneyFlow.Tests;

public sealed class DatabaseProtectionTests(ITestOutputHelper output) : IDisposable
{
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("MoneyFlow-protection-");
    string Database => Path.Combine(directory.FullName, "Savings #1 % ගිණුම.db");
    const string Secret = "Savings-Entry-Private-7491";
    const string Password = "portable fixture password";

    public void Dispose() => directory.Delete(true);

    [Fact]
    public void FreshStoresAreEncryptedAndRequireTheRightWindowsKey()
    {
        var ledger = new Ledger(Database);
        ledger.CreateProfile(Secret, false);
        var before = File.ReadAllBytes(Database);
        Assert.False(DatabaseProtection.RequiresMigration(Database));
        Assert.DoesNotContain(Secret, Encoding.UTF8.GetString(before));
        Assert.DoesNotContain("LedgerTransactions", Encoding.UTF8.GetString(before));
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {DataSource=Database,Pooling=false,Mode=SqliteOpenMode.ReadOnly}.ToString()))
        {
            db.Open();
            using var sql = db.CreateCommand();
            sql.CommandText = "SELECT COUNT(*) FROM sqlite_schema";
            Assert.Throws<SqliteException>(() => sql.ExecuteScalar());
        }
        var file = Database + ".dpapi";
        var wrapped = File.ReadAllBytes(file);
        File.Delete(file);
        Assert.Throws<InvalidDataException>(() => new Ledger(Database));
        File.WriteAllBytes(file, [12, 99, 12, 34]);
        Assert.Throws<InvalidDataException>(() => new Ledger(Database));
        var other = new Ledger(Path.Combine(directory.FullName, "other.db"));
        File.Copy(other.Path + ".dpapi", file, true);
        Assert.Throws<InvalidDataException>(() => new Ledger(Database));
        Assert.Equal(before, File.ReadAllBytes(Database));
        File.WriteAllBytes(file, wrapped);
        var restored = new Ledger(Database);
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 100; ++i) Assert.Equal(Secret, Assert.Single(restored.Profiles()).Name);
        output.WriteLine($"100 short encrypted reads, including DPAPI unwrap • {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void RollbackJournalProtectsExistingFinancialTextAndRollbackRetainsIt()
    {
        var ledger = new Ledger(Database);
        ledger.Set("memo", Secret);
        using (var db = ledger.Open())
        {
            using var tx = db.BeginTransaction();
            using var sql = db.CreateCommand();
            sql.Transaction = tx;
            sql.CommandText = "UPDATE UserSettings SET Value='temporary' WHERE Key='memo'";
            sql.ExecuteNonQuery();
            using var journal = new FileStream(Database + "-journal", FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            byte[] bytes = new byte[journal.Length];
            journal.ReadExactly(bytes);
            Assert.True(bytes.Length > 4096);
            Assert.DoesNotContain(Secret, Encoding.UTF8.GetString(bytes));
        }
        Assert.Equal(Secret, ledger.Get("memo"));
    }

    [Fact]
    public void OnboardingPersistsTogetherAndRefusesDuplicateSetup()
    {
        var ledger=new Ledger(Database);
        using(var db=ledger.Open())
        using(var command=db.CreateCommand())
        {
            command.CommandText="""
                CREATE TRIGGER reject_language BEFORE INSERT ON UserSettings WHEN NEW.Key='language'
                BEGIN SELECT RAISE(ABORT,'Interrupted setup'); END;
                """;
            command.ExecuteNonQuery();
            Assert.Throws<SqliteException>(()=>ledger.CreateWorkspace("පවුල",false,"LKR","සිංහල"));
            Assert.Empty(ledger.Profiles());
            Assert.Equal("",ledger.Get("profile"));
            Assert.Equal("",ledger.Get("currency"));
            command.CommandText="DROP TRIGGER reject_language";
            command.ExecuteNonQuery();
        }
        var id=ledger.CreateWorkspace("පවුල",false,"LKR","සිංහල");
        var reopened=new Ledger(Database);
        Assert.Equal("පවුල",Assert.Single(reopened.Profiles()).Name);
        Assert.Equal(id.ToString(),reopened.Get("profile"));
        Assert.Equal("සිංහල",reopened.Get("language"));
        Assert.Equal("LKR",reopened.Get("currency"));
        Assert.Throws<InvalidOperationException>(()=>reopened.CreateWorkspace("Second",true,"USD","English"));
        Assert.Empty(reopened.Accounts());
        Assert.Empty(reopened.History());
    }

    [Fact]
    public void ColdStartRecoversAPartiallyFlushedEncryptedTransaction()
    {
        // Freeze an on-disk crash image after dirty pages have spilled, but
        // before the commit marker. The writer is paused during both copies.
        var ledger=new Ledger(Database);
        var committed=Enumerable.Range(0,64).ToDictionary(i=>"field-"+i,i=>new string('A',6000)+i);
        ledger.SetMany(committed);
        var copy=Path.Combine(directory.FullName,"interrupted.db");
        var before=File.ReadAllBytes(Database);
        using(var connection=ledger.Open())
        {
            using var command=connection.CreateCommand();
            command.CommandText="PRAGMA cache_size=5;PRAGMA cache_spill=ON";
            command.ExecuteNonQuery();
            using var transaction=connection.BeginTransaction();
            command.Transaction=transaction;
            command.CommandText="UPDATE UserSettings SET Value=replace(Value,'A','B') WHERE Key LIKE 'field-%'";
            Assert.Equal(committed.Count,command.ExecuteNonQuery());
            foreach(var suffix in new[]{"","-journal",".dpapi"})
            {
                using var source=File.Open(Database+suffix,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var target=File.Open(copy+suffix,FileMode.CreateNew,FileAccess.Write);
                source.CopyTo(target);
            }
            Assert.False(before.AsSpan().SequenceEqual(File.ReadAllBytes(copy)));
            Assert.True(new FileInfo(copy+"-journal").Length>4096);
        }
        var recovered=new Ledger(copy);
        recovered.Verify();
        foreach(var pair in committed)Assert.Equal(pair.Value,recovered.Get(pair.Key));
        Assert.False(File.Exists(copy+"-journal"));
    }

    [Fact]
    public void CheckedMigrationConfirmsBackupAndRestoresAcrossIndependentKeys()
    {
        var store = Database;
        CreatePlaintext(store);
        Assert.True(DatabaseProtection.RequiresMigration(store));
        Assert.Throws<InvalidDataException>(() => new Ledger(store));
        var archive = DatabaseProtection.Migrate(store, directory.FullName, Password);
        var current = new Ledger(store);
        Assert.Equal(Secret, Assert.Single(current.Profiles()).Name);
        Assert.False(DatabaseProtection.RequiresMigration(store));
        Assert.True(File.ReadAllBytes(archive).AsSpan().StartsWith("MFVAULT2"u8));
        var fresh = new Ledger(Path.Combine(directory.FullName, "replacement.db"));
        fresh.CreateProfile("Replacement", true);
        var vault = new BackupVault(fresh.Path);
        var safety = vault.Restore(archive, Password, directory.FullName);
        var restored = new Ledger(fresh.Path);
        Assert.Equal(Secret, Assert.Single(restored.Profiles()).Name);
        restored.Verify();
        Assert.True(File.Exists(safety));
        Assert.False(DatabaseProtection.RequiresMigration(fresh.Path));
        Assert.Empty(directory.GetFiles("*.upgrade*"));
        Assert.Empty(directory.GetFiles(".snapshot-*"));
    }

    [Fact]
    public void MigrationRefusesUnrecoverableLegacyInputsAndPreservesOriginalWhenBackupFails()
    {
        CreatePlaintext(Database);
        var original = File.ReadAllBytes(Database);
        File.WriteAllText(Database + "-journal", "Unfinished recovery");
        Assert.Throws<InvalidDataException>(() => DatabaseProtection.Migrate(Database, directory.FullName, Password));
        File.Delete(Database + "-journal");
        Assert.ThrowsAny<IOException>(() => DatabaseProtection.Migrate(Database, Database, Password));
        Assert.Equal(original, File.ReadAllBytes(Database));
        Assert.False(File.Exists(Database + ".dpapi"));
        Assert.Empty(directory.GetFiles("*.upgrade*"));
        Assert.Throws<ArgumentException>(() => DatabaseProtection.Migrate(Database, directory.FullName, "short"));
        Assert.Equal(original, File.ReadAllBytes(Database));
    }

    [Fact]
    public void LegacyArchiveLoadsInMemoryAndRestoresAnEncryptedLedger()
    {
        string old = Path.Combine(directory.FullName,"legacy.db");
        CreatePlaintext(old);
        string incoming = old + ".mfb";
        SaveV1Archive(File.ReadAllBytes(old), incoming);
        var fresh = new Ledger(Database);
        var vault = new BackupVault(Database);
        Assert.Equal(0, vault.Verify(incoming, Password));
        vault.Restore(incoming, Password, directory.FullName);
        var restored = new Ledger(Database);
        Assert.Equal(Secret, Assert.Single(restored.Profiles()).Name);
        Assert.False(DatabaseProtection.RequiresMigration(Database));
        Assert.Empty(directory.GetFiles(".snapshot-*"));
    }

    [Fact]
    public void SnapshotIsPortableAndTamperingCannotReplaceLiveAccounts()
    {
        var ledger = new Ledger(Database);
        var profile = ledger.CreateProfile("Wallet",false);
        var cash = ledger.CreateAccount(new("Pocket",AccountKind.Wallet,profile), 50000);
        ledger.Post(new(Kind.Expense,cash,500,DateTime.Now,Description:Secret));
        var vault = new BackupVault(Database);
        string archive = vault.Create(directory.FullName,Password);
        var bytes = File.ReadAllBytes(archive);
        Assert.DoesNotContain(Secret,Encoding.UTF8.GetString(bytes));
        foreach(int position in new[] {43, 75, 90, bytes.Length-1})
        {
            bytes[position] ^= 1;
            File.WriteAllBytes(archive, bytes);
            Assert.ThrowsAny<CryptographicException>(() => vault.Restore(archive, Password, directory.FullName));
            bytes[position] ^= 1;
        }
        Assert.Equal(49500,Assert.Single(ledger.Accounts()).Balance);
        Assert.Empty(directory.GetFiles(".snapshot-*"));
    }

    [Theory]
    [InlineData("INSERT INTO PlanningSchema VALUES(99)")]
    [InlineData("INSERT INTO JournalToolsSchema VALUES(99)")]
    [InlineData("DROP TRIGGER CheckBalance")]
    [InlineData("DROP TABLE Contacts")]
    [InlineData("INSERT INTO ReceiptFiles(Name,Content,Digest) VALUES('receipt.pdf',x'0102',zeroblob(32))")]
    public void DamagedAndUnsupportedSnapshotsNeverBecomeVerifiedBackups(string damage)
    {
        var ledger = new Ledger(Database);
        using (var db = ledger.Open())
        using (var sql = db.CreateCommand())
        {
            sql.CommandText = damage;
            sql.ExecuteNonQuery();
        }
        var vault = new BackupVault(Database);
        Assert.Throws<InvalidDataException>(() => vault.Create(directory.FullName, Password));
        Assert.Empty(directory.GetFiles("*.mfb*"));
        Assert.Empty(directory.GetFiles(".snapshot-*"));
    }

    [Fact]
    public void FutureSchemaFromLegacyArchiveNeverReplacesCurrentLedger()
    {
        string old = Path.Combine(directory.FullName,"legacy.db");
        CreatePlaintext(old);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=old,Pooling=false }.ToString()))
        {
            db.Open();
            using var sql = db.CreateCommand();
            sql.CommandText = "PRAGMA user_version=99";
            sql.ExecuteNonQuery();
        }
        string archive = Path.Combine(directory.FullName,"legacy.mfb");
        SaveV1Archive(File.ReadAllBytes(old), archive);
        var current = new Ledger(Database);
        current.CreateProfile("Current", false);
        var vault = new BackupVault(Database);
        Assert.Throws<InvalidDataException>(() => vault.Restore(archive, Password, directory.FullName));
        Assert.Equal("Current", Assert.Single(current.Profiles()).Name);
        Assert.Single(directory.GetFiles("*.mfb"));
        Assert.Empty(directory.GetFiles(".snapshot-*"));
    }

    static void CreatePlaintext(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=path,Pooling=false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        var source = typeof(Ledger).Assembly.GetManifestResourceStream("MoneyFlow.Infrastructure.Migrations.001Ledger.sql");
        using var sql = new StreamReader(source!);
        command.CommandText = sql.ReadToEnd() +
            " PRAGMA application_id=0x4d464c57; PRAGMA user_version=1; INSERT INTO Profiles(Name,Business) VALUES($name,0);";
        command.Parameters.AddWithValue("$name",Secret);
        command.ExecuteNonQuery();
    }

    // Generate the old public file format using only the synthetic v1 database above.
    static void SaveV1Archive(byte[] bytes, string path)
    {
        Assert.True(bytes.Length < 1024*1024);
        byte[] header = new byte[40];
        "MFVAULT1"u8.CopyTo(header);
        RandomNumberGenerator.Fill(header.AsSpan(8,24));
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(32),bytes.Length);
        var key = Rfc2898DeriveBytes.Pbkdf2(Password,header.AsSpan(8,16),600_000,HashAlgorithmName.SHA256,32);
        using var aes = new AesGcm(key,16);
        byte[] nonce=new byte[12], tag=new byte[16], encrypted=new byte[bytes.Length];
        header.AsSpan(24,8).CopyTo(nonce);
        aes.Encrypt(nonce,bytes,encrypted,tag,header);
        using var file=File.Create(path);
        file.Write(header);
        file.Write(encrypted);
        file.Write(tag);
    }
}
