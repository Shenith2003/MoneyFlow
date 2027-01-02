using System.Security.Cryptography;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using FakeDrive = MoneyFlow.Tests.CloudWorkspaceTests.FakeDrive;

namespace MoneyFlow.Tests;

// Each client has its own key, version cursor, and private SQLite connection.
// Only the synthetic, in-memory Drive service is shared.
public sealed class CloudAcceptanceTests
{
    const string Owner = "synthetic-owner";
    const string Password = "synthetic migration phrase";
    static readonly DateTime Due = new(2025, 1, 2);

    static void Populate(Ledger ledger)
    {
        var profile = ledger.CreateProfile("Household", false);
        var wallet = ledger.CreateAccount(new("Wallet", AccountKind.Wallet, profile, Created: Due), 1_000_000);
        var planner = new Planner(ledger);
        var bill = planner.Add(new(PlanType.Bill, "Router", profile, "LKR", new(Due, 540_100, Cycle.Monthly), []));
        planner.Pay(bill, Due, wallet, 402_500, Due, "January", discount: 137_600);
    }

    static void VerifyBooks(Ledger ledger, bool secondPayment = false)
    {
        ledger.Verify();
        var wallet = Assert.Single(ledger.Accounts());
        var history = ledger.History();
        Assert.Equal(secondPayment ? 3 : 2, history.Count);
        var totals = Summary.Calculate(new(null, "LKR"), ledger.Accounts(), history);
        var expense = secondPayment ? 602_500L : 402_500L;
        Assert.Equal((1_000_000L - expense, 0L, expense), (totals.Net, totals.Income, totals.Expenses));
        Assert.Equal(totals.Net, wallet.Balance);
        var planner = new Planner(ledger);
        var payments = planner.Payments();
        Assert.Equal(secondPayment ? 2 : 1, payments.Count);
        var cycles = planner.Cycles(Assert.Single(planner.All()), Due.AddMonths(2), payments).ToArray();
        Assert.Equal((540_100L, 402_500L, 137_600L, 0L),
            (cycles[0].Amount, cycles[0].Paid, cycles[0].Discount, cycles[0].Remaining));
        if (secondPayment)
        {
            Assert.Equal((190_000L, 200_000L, -10_000L),
                (cycles[1].Amount, cycles[1].Paid, cycles[1].Remaining));
            Assert.Equal((10_000L, 530_100L), (cycles[2].CreditIn, cycles[2].Remaining));
        }
    }

    [Fact]
    public async Task MigratedBillAndCreditConvergeOnTwoClientsAfterInterruptedPayment()
    {
        var folder = Directory.CreateTempSubdirectory("MoneyFlow-Cloud-Acceptance-");
        try
        {
            using var local = new Ledger(Path.Combine(folder.FullName, "synthetic.db"));
            Populate(local);
            var original = File.ReadAllBytes(local.Path);
            var drive = new FakeDrive();
            using var first = new CloudWorkspace(drive, Owner);
            using var second = new CloudWorkspace(drive, Owner);
            var image = local.ExportImage();
            Ledger migrated;
            try { migrated = await first.MigrateAsync(image, Password, default); }
            finally { CryptographicOperations.ZeroMemory(image); }
            using var a = migrated;
            using var b = await second.OpenExistingAsync(first.RecoveryKey, default);
            Assert.Equal(CloudReview.Inspect(local), CloudReview.Inspect(b));
            VerifyBooks(b);
            a.CommitCloud = bytes => first.SaveAsync(bytes, default).GetAwaiter().GetResult();
            b.CommitCloud = bytes => second.SaveAsync(bytes, default).GetAwaiter().GetResult();

            // On Drive the new revision exists, but the payer never got the acknowledgement.
            drive.LoseAcknowledgement = true;
            var planner = new Planner(b);
            var february = Due.AddMonths(1);
            var failure = Assert.Throws<DriveException>(() => planner.Pay(Assert.Single(planner.All()).Id,
                february, Assert.Single(b.Accounts()).Id, 200_000, february, "February", billTotal: 190_000));
            Assert.Equal(DriveFailure.Offline, failure.Failure);
            Assert.True(second.Pending);
            VerifyBooks(b);
            drive.Offline = false;

            // A stale edit on the other PC must not replace the unacknowledged payment.
            Assert.False(await first.UpToDateAsync(default));
            var stale = Assert.Throws<DriveException>(() => a.CreateProfile("Stale", false));
            Assert.Equal(DriveFailure.Conflict, stale.Failure);
            Assert.Single(a.Profiles());
            using (var incoming = await first.SyncAsync(default)) a.AdoptVerified(incoming);
            using (var confirmed = await second.SyncAsync(default)) b.AdoptVerified(confirmed);
            Assert.False(second.Pending);
            Assert.True(await first.UpToDateAsync(default));
            Assert.True(await second.UpToDateAsync(default));
            Assert.Equal(2, drive.Creates);
            VerifyBooks(a, true);
            VerifyBooks(b, true);
            Assert.Equal(CloudReview.Inspect(a), CloudReview.Inspect(b));
            VerifyBooks(local);
            Assert.Equal(original, File.ReadAllBytes(local.Path));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task ExportRecoversIntoANewWorkspaceOnlyForTheOriginalSubject()
    {
        byte[] archive;
        string recovery;
        using (var source = new CloudWorkspace(new FakeDrive(), Owner))
        using (var ledger = await source.OpenAsync(Password, default))
        {
            Populate(ledger);
            recovery = source.RecoveryKey;
            var image = ledger.ExportImage();
            try { archive = source.ExportEncrypted(image); }
            finally { CryptographicOperations.ZeroMemory(image); }
        }

        // The original remote copies are gone. A fresh workspace uses a new key.
        const string replacement = "synthetic replacement phrase";
        var drive = new FakeDrive();
        using var target = new CloudWorkspace(drive, Owner);
        using var blank = await target.OpenAsync(replacement, default);
        using var other = new CloudWorkspace(drive, "synthetic-other");
        Assert.Empty(await other.VersionsAsync(default));
        Assert.Throws<InvalidDataException>(() => other.ReadExport(archive, recovery));
        Assert.Throws<InvalidDataException>(() => target.ReadExport(archive, replacement));
        using var preview = target.ReadExport(archive, recovery);
        VerifyBooks(preview);
        Assert.Empty(blank.Profiles());
        Assert.Single(drive.Files);

        var restored = preview.ExportImage();
        try { await target.SaveAsync(restored, default); }
        finally { CryptographicOperations.ZeroMemory(restored); }
        blank.AdoptVerified(preview);
        using var reader = new CloudWorkspace(drive, Owner);
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.OpenExistingAsync(recovery, default));
        using var reopened = await reader.OpenExistingAsync(replacement, default);
        VerifyBooks(reopened);
        Assert.Equal(CloudReview.Inspect(blank), CloudReview.Inspect(reopened));
        Assert.Empty(await other.VersionsAsync(default));
        Assert.Equal(2, drive.Creates);
    }
}
