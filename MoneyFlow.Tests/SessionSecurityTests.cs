using MoneyFlow.Application;
using System.Text;
using System.Text.Json;

namespace MoneyFlow.Tests;

public sealed class SessionSecurityTests
{
    static SecurityPreferences LocalSettings() => new(Path.GetTempPath());

    [Fact]
    public void LockChangesRequireConfirmationAndNeverPersistAnOrphanedHelloOptIn()
    {
        var initial = LocalSettings();
        var first = new byte[48];
        var next = Enumerable.Repeat((byte)1, 48).ToArray();
        Assert.Throws<InvalidOperationException>(() => initial.ChangeLock(false, false, null, 5));
        var enabled = initial.ChangeLock(false, false, first, 5);
        Assert.False(enabled.AllowHello);
        var enrolled = enabled with { AllowHello = true };
        Assert.Throws<InvalidOperationException>(() => enrolled.ChangeLock(false, true, null, 1));
        Assert.Throws<InvalidOperationException>(() => enrolled.ChangeLock(false, false, next, 1));
        Assert.Throws<InvalidOperationException>(() => enrolled.ChangeLock(false, false, null, 1));
        Assert.Throws<InvalidOperationException>(() => enrolled.ChangeLock(true, true, next, 1));
        Assert.Throws<InvalidDataException>(() => enrolled.ChangeLock(true, false, [], 1));
        Assert.Throws<InvalidDataException>(() => enrolled.ChangeLock(true, false, null, 0));
        var timed = enrolled.ChangeLock(true, false, null, 10);
        Assert.Same(first, timed.Verifier);
        Assert.Equal(10, timed.IdleMinutes);
        var changed = timed.ChangeLock(true, false, next, 10);
        Assert.Same(next, changed.Verifier);
        var removed = changed.ChangeLock(true, true, null, 10);
        Assert.Null(removed.Verifier);
        Assert.False(removed.AllowHello);
        Assert.False(removed.ChangeLock(false, false, first, 10).AllowHello);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LegacyPreferencesKeepTheirLockAndNeverOptIntoHelloImplicitly(bool enabled)
    {
        byte[]? verifier = enabled ? new byte[48] : null;
        var legacy = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Folder = Path.GetTempPath(), AutoSecret = "", BackupDays = 0, Verifier = verifier, IdleMinutes = 15
        });
        var decoded = SecurityPreferences.Decode(legacy);
        Assert.Equal(verifier, decoded.Verifier);
        Assert.False(decoded.AllowHello);
        Assert.Equal(15, decoded.IdleMinutes);
    }

    [Theory]
    [InlineData("\"IdleMinutes\":5")]
    [InlineData("\"Verifier\":null")]
    [InlineData("\"Verifier\":null,\"IdleMinutes\":5,\"Verifier\":null")]
    [InlineData("\"Verifier\":null,\"IdleMinutes\":5,\"FutureLock\":true")]
    public void AmbiguousProtectionFilesNeverDefaultToUnlocked(string fields)
    {
        string json = "{\"Folder\":" + JsonSerializer.Serialize(Path.GetTempPath()) +
            ",\"BackupDays\":0," + fields + "}";
        Assert.Throws<JsonException>(() => SecurityPreferences.Decode(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void ProtectionFilesValidateCredentialStructureAndBackupConfiguration()
    {
        var initial = LocalSettings();
        foreach (var invalid in new[]
        {
            initial with { Verifier = new byte[47] }, initial with { Verifier = new byte[49] },
            initial with { AllowHello = true }, initial with { Folder = "relative" },
            initial with { BackupDays = -1 }, initial with { BackupDays = 1, AutoSecret = "" },
            initial with { IdleMinutes = -1 }
        })
            Assert.Throws<InvalidDataException>(() => SecurityPreferences.Decode(JsonSerializer.SerializeToUtf8Bytes(invalid)));
        var original = initial with { Verifier = new byte[48], AllowHello = true, SinhalaPrompt = true,
            AutoSecret = "synthetic test field", BackupDays = 7 };
        var decoded = SecurityPreferences.Decode(JsonSerializer.SerializeToUtf8Bytes(original));
        Assert.True(decoded.AllowHello && decoded.SinhalaPrompt);
        Assert.DoesNotContain(original.AutoSecret, decoded.ToString());
        Assert.Equal(original.AutoSecret, decoded.ChangeLock(true, true, null, 5).AutoSecret);
    }

    private sealed class Adapter : IWindowsConsent
    {
        public Func<Task<ConsentStatus>> Available { get; init; } = () => Task.FromResult(ConsentStatus.Available);
        public Func<Task<ConsentStatus>> Result { get; init; } = () => Task.FromResult(ConsentStatus.Verified);
        public int Checks { get; private set; }
        public int Requests { get; private set; }
        public nint Owner { get; private set; }
        public Task<ConsentStatus> AvailabilityAsync() { Checks++; return Available(); }
        public Task<ConsentStatus> VerifyAsync(nint owner, string reason)
        {
            Owner = owner;
            Requests++;
            return Result();
        }
    }

    [Fact]
    public async Task AnUnconfiguredLockOrMissingOwnerCannotShowNativeConsent()
    {
        var platform = new Adapter();
        var broker = new WindowsConsent(platform);
        Assert.Equal(ConsentStatus.Denied, await broker.RequestAsync(false, 888, "Unlock"));
        Assert.Equal(ConsentStatus.Denied, await broker.RequestAsync(true, 0, "Unlock"));
        Assert.Equal(ConsentStatus.Denied, await broker.RequestAsync(true, 888, ""));
        Assert.Equal(0, platform.Checks);
        Assert.Equal(0, platform.Requests);
    }

    [Theory]
    [InlineData(ConsentStatus.Unavailable)]
    [InlineData(ConsentStatus.NotConfigured)]
    [InlineData(ConsentStatus.DisabledByPolicy)]
    [InlineData(ConsentStatus.Busy)]
    [InlineData(ConsentStatus.Verified)]
    [InlineData(ConsentStatus.Denied)]
    [InlineData(ConsentStatus.Cancelled)]
    [InlineData((ConsentStatus)999)]
    public async Task OnlyAvailabilityAllowsAPromptAndCannotUnlockByItself(ConsentStatus availability)
    {
        var platform = new Adapter { Available = () => Task.FromResult(availability) };
        Assert.NotEqual(ConsentStatus.Verified, await new WindowsConsent(platform).RequestAsync(true, 888, "Unlock"));
        Assert.Equal(0, platform.Requests);
    }

    [Theory]
    [InlineData(ConsentStatus.Cancelled)]
    [InlineData(ConsentStatus.Denied)]
    [InlineData(ConsentStatus.Unavailable)]
    [InlineData(ConsentStatus.Available)]
    [InlineData(ConsentStatus.Busy)]
    [InlineData(ConsentStatus.Verified)]
    [InlineData(ConsentStatus.DisabledByPolicy)]
    [InlineData(ConsentStatus.NotConfigured)]
    [InlineData((ConsentStatus)999)]
    public async Task OnlyAnExplicitlyVerifiedResultCanUnlock(ConsentStatus result)
    {
        var platform = new Adapter { Result = () => Task.FromResult(result) };
        var response = await new WindowsConsent(platform).RequestAsync(true, 888, "Unlock");
        Assert.Equal(result == ConsentStatus.Verified, response == ConsentStatus.Verified);
        Assert.Equal((nint)888, platform.Owner);
        Assert.Equal(1, platform.Requests);
    }

    [Fact]
    public async Task ConsentFailureAndCancellationRemainLocked()
    {
        var unavailable = new WindowsConsent(new Adapter { Available = () => throw new NotSupportedException() });
        var cancelled = new WindowsConsent(new Adapter { Result = () => throw new OperationCanceledException() });
        var failure = new WindowsConsent(new Adapter { Result = () => throw new InvalidOperationException() });
        Assert.Equal(ConsentStatus.Unavailable, await unavailable.RequestAsync(true, 1, "Unlock"));
        Assert.Equal(ConsentStatus.Cancelled, await cancelled.RequestAsync(true, 1, "Unlock"));
        Assert.Equal(ConsentStatus.Unavailable, await failure.RequestAsync(true, 1, "Unlock"));
    }

    [Fact]
    public async Task AvailabilityCheckIsReadOnlyAndRecheckedBeforeConsent()
    {
        var status = ConsentStatus.Available;
        var platform = new Adapter { Available = () => Task.FromResult(status) };
        var broker = new WindowsConsent(platform);
        Assert.Equal(ConsentStatus.Available, await broker.CheckAsync());
        Assert.Equal(0, platform.Requests);
        status = ConsentStatus.DisabledByPolicy;
        Assert.Equal(ConsentStatus.DisabledByPolicy, await broker.RequestAsync(true, 888, "Unlock"));
        Assert.Equal(2, platform.Checks);
        Assert.Equal(0, platform.Requests);
    }

    [Fact]
    public async Task InterruptedAvailabilityCheckDoesNotStartConsentOrPreventLaterChecks()
    {
        var ready = new TaskCompletionSource<ConsentStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var platform = new Adapter { Available = () => ready.Task };
        var broker = new WindowsConsent(platform);
        var pending = broker.RequestAsync(true, 888, "Unlock");
        Assert.Equal(ConsentStatus.Busy, await broker.RequestAsync(true, 999, "Unlock"));
        Assert.Equal(1, platform.Checks);
        ready.SetCanceled();
        Assert.Equal(ConsentStatus.Unavailable, await pending);
        Assert.Equal(0, platform.Requests);
        ready = new TaskCompletionSource<ConsentStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        ready.SetResult(ConsentStatus.Available);
        Assert.Equal(ConsentStatus.Verified, await broker.RequestAsync(true, 777, "Unlock"));
        Assert.Equal((nint)777, platform.Owner);
        Assert.Equal(1, platform.Requests);
    }

    [Fact]
    public async Task VerificationErrorRequiresAnExplicitNewRequest()
    {
        bool first = true;
        var platform = new Adapter { Result = () => first
            ? Task.FromException<ConsentStatus>(new InvalidOperationException())
            : Task.FromResult(ConsentStatus.Verified) };
        var broker = new WindowsConsent(platform);
        Assert.Equal(ConsentStatus.Unavailable, await broker.RequestAsync(true, 123, "Unlock"));
        first = false;
        Assert.Equal(ConsentStatus.Denied, await broker.RequestAsync(false, 123, "Unlock"));
        Assert.Equal(1, platform.Requests);
        Assert.Equal(ConsentStatus.Verified, await broker.RequestAsync(true, 123, "Unlock"));
        Assert.Equal(2, platform.Requests);
    }

    [Fact]
    public async Task OnlyOneConsentRequestCanRunAtOnce()
    {
        var result = new TaskCompletionSource<ConsentStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var platform = new Adapter { Result = () => result.Task };
        var broker = new WindowsConsent(platform);
        var first = broker.RequestAsync(true, 888, "Unlock");
        Assert.Equal(ConsentStatus.Busy, await broker.RequestAsync(true, 888, "Unlock"));
        Assert.Equal(1, platform.Requests);
        result.SetResult(ConsentStatus.Cancelled);
        Assert.Equal(ConsentStatus.Cancelled, await first);
        Assert.Equal(ConsentStatus.Cancelled, await broker.RequestAsync(true, 888, "Unlock"));
        Assert.Equal(2, platform.Requests);
    }

    [Fact]
    public void FirstInteractionAtOrAfterExpiryCannotResetTheSession()
    {
        var session = new SessionTimeout(100);
        Assert.True(session.Record(60_099, 1));
        Assert.False(session.Expired(120_098, 1));
        Assert.False(session.Record(120_099, 1));
        Assert.True(session.Expired(120_100, 1));
        Assert.False(session.Record(120_101, 60));
        session.Reset(120_102);
        Assert.True(session.Record(120_103, 1));
    }

    [Fact]
    public void EverySupportedIdleIntervalLocksAtItsDeadlineAndStaysLockedUntilReset()
    {
        foreach (int minutes in SessionTimeout.Minutes)
        {
            const long start = 9_000_000_000L;
            var deadline = start + minutes * 60_000L;
            var session = new SessionTimeout(start);
            Assert.False(session.Expired(deadline - 1, minutes));
            Assert.True(session.Expired(deadline, minutes));
            Assert.False(session.Record(deadline, 60));
            Assert.True(session.Expired(deadline + 1, 60));
            session.Reset(deadline + 2);
            Assert.True(session.Record(deadline + 3, minutes));
        }
    }

    [Fact]
    public void MissedTimerTicksInvalidTimeoutsAndClockResetsRequireVerification()
    {
        Assert.True(new SessionTimeout(0).Expired(3_600_000, 60));
        Assert.True(new SessionTimeout(9).Expired(8, 1));
        Assert.True(new SessionTimeout(long.MinValue).Expired(long.MaxValue, 1));
        Assert.True(new SessionTimeout(1).Expired(2, 0));
        Assert.True(new SessionTimeout(1).Expired(2, int.MaxValue));
    }
}
