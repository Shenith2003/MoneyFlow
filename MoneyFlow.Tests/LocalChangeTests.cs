using System.Security.Cryptography;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

public sealed partial class LedgerTests
{
    [Fact]
    public void LocalChangedSignalsCommittedBatchesOnceOutsideTheWriteLock()
    {
        long wallet = Add(AccountKind.Wallet, 500);
        var first = new Posting(Kind.Expense, wallet, 100, Day, Key: "first");
        var second = new Posting(Kind.Expense, wallet, 50, Day, Key: "second");
        var commits = new List<(long Balance, bool HoldsLock)>();
        ledger.LocalChanged += () => throw new IOException("Simulated observer failure");
        void Observe() => commits.Add((Balance(wallet), Monitor.IsEntered(RestoreGate.Sync)));
        ledger.LocalChanged += Observe;

        ledger.Verify();
        _ = ledger.ReviewWorkspaceReset();
        Assert.Throws<InvalidOperationException>(() => ledger.PostBatch([first, second with { Amount = 501 }]));
        Assert.Equal(500, Balance(wallet));
        Assert.Empty(commits);

        var ids = ledger.PostBatch([first, second]);
        Assert.Equal(ids[0], ledger.Post(first));
        Assert.Equal((350L, false), Assert.Single(commits));
        ledger.LocalChanged -= Observe;
        ledger.Set("language", "English");
        Assert.Single(commits);
    }

    [Fact]
    public void LocalChangedIncludesSettingsResetAndVerifiedRestoreButExcludesFailedRestore()
    {
        const string password = "archive fixture phrase";
        var folder = Directory.CreateTempSubdirectory("MoneyFlow-Change-");
        try
        {
            var counts = new List<int>();
            ledger.LocalChanged += () => counts.Add(ledger.Profiles().Count);
            ledger.Set("language", "English");
            string archive = new BackupVault(path).Create(folder.FullName, password);
            ledger.ClearWorkspace(ledger.ReviewWorkspaceReset());
            Assert.ThrowsAny<CryptographicException>(() =>
                ledger.RestoreFromArchive(archive, "wrong fixture phrase", folder.FullName));
            Assert.Equal([1, 0], counts);
            var safety = ledger.RestoreFromArchive(archive, password, folder.FullName);
            Assert.True(File.Exists(safety));
            Assert.Equal([1, 0, 1], counts);
            Assert.Equal("English", ledger.Get("language"));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void MemoryWorkspacesCannotStartLocalBackupOrRestore()
    {
        using var memory = Ledger.CreateMemory();
        int changes = 0;
        memory.LocalChanged += () => changes++;
        memory.CreateProfile("Sample", false);
        Assert.Throws<InvalidOperationException>(() => memory.RestoreFromArchive("unused", "unused", "unused"));
        Assert.Equal(0, changes);
    }
}
