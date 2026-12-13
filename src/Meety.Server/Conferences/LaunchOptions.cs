using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using Meety.Server.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

/// <summary>How a meeting link opens for whoever follows it: camera and microphone switched on in
/// advance, joining without the pre-join screen, and closing the page after leaving. Only an
/// integration caller can ask for them. <c>ExpiresAt</c>: until when the link applies them (later it
/// opens as any other link).</summary>
public sealed record LaunchOptions(bool Camera, bool Microphone, bool JoinDirectly, bool CloseOnLeave = false, DateTimeOffset? ExpiresAt = null)
{
    /// <summary>Whether any option is set (a method, so it is not part of the JSON answer).</summary>
    public bool AnySet() => Camera || Microphone || JoinDirectly || CloseOnLeave;
}

/// <summary>Signs launch options into a link's <c>launch</c> parameter and reads them back.
/// <para>The options turn devices on without a click, so they must not come from whoever writes a
/// URL: they are protected with the server's Data Protection keys (the display-name cookie's key
/// ring), bound to one meeting key. A token that is damaged, forged, made for another meeting, or
/// made with keys this server no longer has is ignored: the link then opens as any other.</para>
/// <para>They are meant for a link opened at once (an answered call): they expire after
/// <c>Meety:Integration:LaunchMinutes</c>, so a link forwarded or found later opens the ordinary
/// pre-join screen. The expiry is inside the protected payload and read with the server's clock.</para></summary>
public sealed class LaunchLinks(IDataProtectionProvider protectionProvider, TimeProvider time, IOptions<MeetyOptions> options)
{
    /// <summary>The query parameter that carries the options.</summary>
    public const string Parameter = "launch";

    /// <summary>Longer values are not looked at (a real one has about 110 characters).</summary>
    public const int MaxTokenLength = 256;

    private const byte CameraBit = 1, MicrophoneBit = 2, JoinDirectlyBit = 4, CloseOnLeaveBit = 8;
    private const byte AllBits = CameraBit | MicrophoneBit | JoinDirectlyBit | CloseOnLeaveBit;

    private readonly IDataProtector _protector = protectionProvider.CreateProtector("Meety.Launch.v1");

    /// <summary>The link with the options and their expiry, or the plain link (and null) when none
    /// is asked for.</summary>
    public (string Url, LaunchOptions? Launch) Sign(string invitationUrl, string key, LaunchOptions requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        if (!requested.AnySet())
        {
            return (invitationUrl, null);
        }

        DateTimeOffset expiresAt = DateTimeOffset.FromUnixTimeSeconds(
            time.GetUtcNow().AddMinutes(options.Value.Integration.LaunchMinutes).ToUnixTimeSeconds());
        byte[] payload = new byte[5];
        payload[0] = (byte)((requested.Camera ? CameraBit : 0) | (requested.Microphone ? MicrophoneBit : 0)
            | (requested.JoinDirectly ? JoinDirectlyBit : 0) | (requested.CloseOnLeave ? CloseOnLeaveBit : 0));
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(1), (uint)expiresAt.ToUnixTimeSeconds());
        string token = Base64Url.EncodeToString(_protector.CreateProtector(key).Protect(payload));
        return ($"{invitationUrl}?{Parameter}={token}", requested with { ExpiresAt = expiresAt });
    }

    /// <summary>The options in <paramref name="token"/> when it was made by this server for
    /// <paramref name="key"/> and has not expired; otherwise null.</summary>
    public LaunchOptions? TryRead(string key, string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength)
        {
            return null;
        }

        try
        {
            byte[] payload = _protector.CreateProtector(key).Unprotect(Base64Url.DecodeFromChars(token));
            if (payload.Length != 5 || payload[0] is 0 or > AllBits)
            {
                return null;
            }

            byte flags = payload[0];
            DateTimeOffset expiresAt = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(1)));
            return time.GetUtcNow() < expiresAt
                ? new LaunchOptions(
                    (flags & CameraBit) != 0, (flags & MicrophoneBit) != 0, (flags & JoinDirectlyBit) != 0, (flags & CloseOnLeaveBit) != 0, expiresAt)
                : null;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
