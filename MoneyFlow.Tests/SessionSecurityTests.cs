using MoneyFlow.Application;

namespace MoneyFlow.Tests;

public sealed class SessionSecurityTests
{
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
    public void MissedTimerTicksInvalidTimeoutsAndClockResetsRequireVerification()
    {
        Assert.True(new SessionTimeout(0).Expired(3_600_000, 60));
        Assert.True(new SessionTimeout(9).Expired(8, 1));
        Assert.True(new SessionTimeout(long.MinValue).Expired(long.MaxValue, 1));
        Assert.True(new SessionTimeout(1).Expired(2, 0));
        Assert.True(new SessionTimeout(1).Expired(2, int.MaxValue));
    }
}
