using System.Text.Json;
using System.Text.Json.Serialization;
using Meety.Server.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Meety.Server.Identity;

/// <summary>The visitor's saved display name, kept in a Data Protection-protected cookie.</summary>
public sealed record VisitorProfile(
    [property: JsonPropertyName("v")] int Version,
    [property: JsonPropertyName("n")] string DisplayName);

/// <summary>Reads and writes the identity cookie. A cookie that cannot be decrypted (tampered,
/// foreign, or protected with a lost key ring) counts as "no name".</summary>
public sealed class VisitorIdentity(IDataProtectionProvider protectionProvider, IOptions<MeetyOptions> options, ILogger<VisitorIdentity> logger)
{
    public const string CookieName = "meety.identity";
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(365);
    private const int CurrentVersion = 1;

    private readonly IDataProtector _protector = protectionProvider.CreateProtector("Meety.Identity.v1");

    /// <summary>Returns the saved display name, or null when none is saved or the cookie is unreadable.</summary>
    public string? GetDisplayName(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Request.Cookies.TryGetValue(CookieName, out string? protectedValue) || string.IsNullOrEmpty(protectedValue))
        {
            return null;
        }

        try
        {
            VisitorProfile? profile = JsonSerializer.Deserialize<VisitorProfile>(_protector.Unprotect(protectedValue));
            if (profile is { Version: CurrentVersion } && DisplayName.TryNormalize(profile.DisplayName, out string name, out _))
            {
                return name;
            }
        }
        catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or JsonException or FormatException)
        {
            // Fall through: treated as no saved name.
        }

        logger.IdentityCookieRejected();
        return null;
    }

    /// <summary>Saves an already normalized display name.</summary>
    public void SetDisplayName(HttpContext context, string normalizedName)
    {
        ArgumentNullException.ThrowIfNull(context);
        string value = _protector.Protect(JsonSerializer.Serialize(new VisitorProfile(CurrentVersion, normalizedName)));
        context.Response.Cookies.Append(CookieName, value, CookieOptions(context));
    }

    public void Clear(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.Cookies.Delete(CookieName, CookieOptions(context));
    }

    private CookieOptions CookieOptions(HttpContext context) => new()
    {
        HttpOnly = true,
        // Secure follows the public origin, not the request scheme behind a TLS-terminating proxy.
        Secure = options.Value.PublicBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || context.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        MaxAge = Lifetime,
        IsEssential = true,
    };
}
