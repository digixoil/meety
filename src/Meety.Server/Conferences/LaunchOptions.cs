using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Meety.Server.Conferences;

/// <summary>How a meeting link opens for whoever follows it: camera and microphone switched on in
/// advance, and joining without the pre-join screen. Only an integration caller can ask for them.</summary>
public sealed record LaunchOptions(bool Camera, bool Microphone, bool JoinDirectly)
{
    public bool Any => Camera || Microphone || JoinDirectly;
}

/// <summary>Signs launch options into a link's <c>launch</c> parameter and reads them back.
/// <para>The options turn devices on without a click, so they must not come from whoever writes a
/// URL: they are protected with the server's Data Protection keys (the display-name cookie's key
/// ring), bound to one meeting key. A token that is damaged, forged, made for another meeting, or
/// made with keys this server no longer has is ignored: the link then opens as any other.</para></summary>
public sealed class LaunchLinks(IDataProtectionProvider protectionProvider)
{
    /// <summary>The query parameter that carries the options.</summary>
    public const string Parameter = "launch";

    /// <summary>Longer values are not looked at (a real one has about 110 characters).</summary>
    public const int MaxTokenLength = 256;

    private const byte CameraBit = 1, MicrophoneBit = 2, JoinDirectlyBit = 4;

    private readonly IDataProtector _protector = protectionProvider.CreateProtector("Meety.Launch.v1");

    /// <summary>The link with the options, or the plain link when none is asked for.</summary>
    public string Url(string invitationUrl, string key, LaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Any)
        {
            return invitationUrl;
        }

        byte flags = (byte)((options.Camera ? CameraBit : 0) | (options.Microphone ? MicrophoneBit : 0) | (options.JoinDirectly ? JoinDirectlyBit : 0));
        return $"{invitationUrl}?{Parameter}={Base64Url.EncodeToString(_protector.CreateProtector(key).Protect([flags]))}";
    }

    /// <summary>The options in <paramref name="token"/> when it was made by this server for
    /// <paramref name="key"/>; otherwise null.</summary>
    public LaunchOptions? TryRead(string key, string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength)
        {
            return null;
        }

        try
        {
            byte[] payload = _protector.CreateProtector(key).Unprotect(Base64Url.DecodeFromChars(token));
            return payload is [var flags] && flags is > 0 and <= (CameraBit | MicrophoneBit | JoinDirectlyBit)
                ? new LaunchOptions((flags & CameraBit) != 0, (flags & MicrophoneBit) != 0, (flags & JoinDirectlyBit) != 0)
                : null;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
