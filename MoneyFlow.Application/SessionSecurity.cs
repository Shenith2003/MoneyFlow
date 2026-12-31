namespace MoneyFlow.Application;

public enum ConsentStatus
{
    Unavailable, Available, NotConfigured, DisabledByPolicy, Busy, Cancelled, Denied, Verified
}

/// <summary>Only the desktop adapter interacts with the native verification prompt.</summary>
public interface IWindowsConsent
{
    Task<ConsentStatus> AvailabilityAsync();
    Task<ConsentStatus> VerifyAsync(nint owner, string reason);
}

public sealed class WindowsConsent(IWindowsConsent platform)
{
    private int active;

    public async Task<ConsentStatus> CheckAsync()
    {
        try
        {
            // Checking availability can never be taken as proof of identity.
            return await platform.AvailabilityAsync() switch
            {
                ConsentStatus.Available => ConsentStatus.Available,
                ConsentStatus.NotConfigured => ConsentStatus.NotConfigured,
                ConsentStatus.DisabledByPolicy => ConsentStatus.DisabledByPolicy,
                ConsentStatus.Busy => ConsentStatus.Busy,
                _ => ConsentStatus.Unavailable
            };
        }
        catch (Exception) { return ConsentStatus.Unavailable; }
    }

    public async Task<ConsentStatus> RequestAsync(bool optedIn, nint owner, string reason)
    {
        if (!optedIn || owner == 0 || string.IsNullOrWhiteSpace(reason)) return ConsentStatus.Denied;
        if (Interlocked.Exchange(ref active, 1) != 0) return ConsentStatus.Busy;
        try
        {
            var status = await CheckAsync();
            if (status != ConsentStatus.Available) return status;
            return await platform.VerifyAsync(owner, reason) switch
            {
                ConsentStatus.Verified => ConsentStatus.Verified,
                ConsentStatus.Cancelled => ConsentStatus.Cancelled,
                ConsentStatus.Busy => ConsentStatus.Busy,
                _ => ConsentStatus.Denied
            };
        }
        catch (OperationCanceledException) { return ConsentStatus.Cancelled; }
        catch (Exception) { return ConsentStatus.Unavailable; }
        finally { Volatile.Write(ref active, 0); }
    }
}

/// <summary>A delayed dispatcher tick cannot let the first input after expiry reset the deadline.</summary>
public sealed class SessionTimeout(long started)
{
    private long lastInput = started;
    private bool lockPending;

    public static IReadOnlyList<int> Minutes { get; } = Array.AsReadOnly(new[] { 1, 2, 5, 10, 15, 30, 60 });

    public bool Expired(long now, int minutes)
    {
        lockPending |= !Minutes.Contains(minutes) || lastInput < 0 || now < lastInput || now - lastInput >= minutes * 60_000L;
        return lockPending;
    }

    public bool Record(long now, int minutes)
    {
        if (Expired(now, minutes)) return false;
        lastInput = now;
        return true;
    }

    public void Reset(long now) { lastInput = now; lockPending = false; }
}
