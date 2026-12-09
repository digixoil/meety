using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Meety.Server.Diagnostics;

/// <summary>Diagnostic profile: the right to report for one participation. The join answer carries
/// it; a browser report without a valid one is refused, so nobody can attribute events to a
/// participation (or feed the browser metrics) without having joined it.
/// <para>An opaque value from ASP.NET Core Data Protection (encrypted and authenticated with the
/// app's key ring, so it stays valid across restarts and on every instance sharing the ring)
/// holding the participant id and an expiry. It proves the right to report, not that the
/// measurements are true: browser telemetry stays client-reported. Never logged or exported.</para></summary>
public sealed class BrowserReportCapability(IDataProtectionProvider protection, TimeProvider time)
{
    /// <summary>Longer than any meeting (scheduled meetings last at most a day).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(26);

    private const char Separator = '|';

    private readonly IDataProtector _protector = protection.CreateProtector("Meety.Diagnostics.BrowserReports.v1");

    public string Issue(string participantId)
    {
        long expires = (time.GetUtcNow() + Lifetime).ToUnixTimeSeconds();
        return _protector.Protect(string.Create(CultureInfo.InvariantCulture, $"{participantId}{Separator}{expires}"));
    }

    /// <summary>The participant the capability was issued for, or null when it is missing, forged,
    /// altered, from another key ring or expired.</summary>
    public string? ParticipantOf(string? capability)
    {
        if (string.IsNullOrEmpty(capability) || capability.Length > 1024)
        {
            return null;
        }

        string payload;
        try
        {
            payload = _protector.Unprotect(capability);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return null;
        }

        int separator = payload.LastIndexOf(Separator);
        if (separator <= 0
            || !long.TryParse(payload.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long expires)
            || time.GetUtcNow().ToUnixTimeSeconds() >= expires)
        {
            return null;
        }

        return payload[..separator];
    }
}
