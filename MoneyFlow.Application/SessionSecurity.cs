using System.Text.Json;
using System.Text.Json.Serialization;

namespace MoneyFlow.Application;

/// <summary>Decoded settings for one local Windows profile. Only the desktop
/// layer reads or writes the protected file. Never log the plaintext values.</summary>
public sealed record SecurityPreferences(
    [property: JsonRequired] string Folder,
    string AutoSecret = "",
    [property: JsonRequired] int BackupDays = 0,
    DateTime? LastAuto = null,
    DateTime? LastManual = null,
    [property: JsonRequired] byte[]? Verifier = null,
    [property: JsonRequired] int IdleMinutes = 5,
    bool AllowHello = false,
    bool SinhalaPrompt = false)
{
    static readonly JsonSerializerOptions Format = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // Legacy settings predate Hello, but always include an explicit verifier
    // (null when unlocked). A missing field must never disable an existing lock.
    public static SecurityPreferences Decode(ReadOnlySpan<byte> clear)
    {
        var value = JsonSerializer.Deserialize<SecurityPreferences>(clear, Format)
            ?? throw new InvalidDataException("Missing local protection settings.");
        return value.Validate();
    }

    public SecurityPreferences Validate()
    {
        if (string.IsNullOrWhiteSpace(Folder) || !Path.IsPathFullyQualified(Folder) ||
            Folder.Contains('\0') || Verifier is { Length: not 48 } ||
            AllowHello && Verifier == null || !SessionTimeout.Minutes.Contains(IdleMinutes) ||
            BackupDays is < 0 or > 30 || AutoSecret == null ||
            BackupDays > 0 && (string.IsNullOrWhiteSpace(AutoSecret) || AutoSecret.Length < 12))
            throw new InvalidDataException("Invalid local protection settings.");
        return this;
    }

    public SecurityPreferences ChangeLock(bool confirmedCurrent, bool remove, byte[]? replacement, int minutes)
    {
        if (Verifier != null && !confirmedCurrent)
            throw new InvalidOperationException("Confirm the current app credential.");
        if (remove && (Verifier == null || replacement != null))
            throw new InvalidOperationException("Choose either removal or a replacement credential.");
        var next = remove ? null : replacement ?? Verifier ??
            throw new InvalidOperationException("Set a password or PIN.");
        return (this with { Verifier = next, IdleMinutes = minutes, AllowHello = !remove && AllowHello }).Validate();
    }

    public override string ToString() => nameof(SecurityPreferences);
}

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
