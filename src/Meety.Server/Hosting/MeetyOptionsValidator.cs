using System.Net;
using Microsoft.Extensions.Options;

namespace Meety.Server.Hosting;

/// <summary>Startup validation: the application refuses to start with incomplete or unsafe settings.
/// Messages name the setting, never its value.</summary>
public sealed class MeetyOptionsValidator : IValidateOptions<MeetyOptions>
{
    public ValidateOptionsResult Validate(string? name, MeetyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> failures = [];

        RequireAbsoluteUrl(failures, "Meety:PublicBaseUrl", options.PublicBaseUrl, Uri.UriSchemeHttp, Uri.UriSchemeHttps);
        if (Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out Uri? publicBase)
            && (publicBase.AbsolutePath != "/" || !string.IsNullOrEmpty(publicBase.Query) || !string.IsNullOrEmpty(publicBase.Fragment)))
        {
            failures.Add("Meety:PublicBaseUrl must be an origin without path, query or fragment.");
        }

        RequireAbsoluteUrl(failures, "Meety:LiveKit:PublicUrl", options.LiveKit.PublicUrl, Uri.UriSchemeWs, Uri.UriSchemeWss);

        // Browsers grant camera and microphone only to secure origins; plain HTTP or WS is usable
        // only on this computer (loopback, localhost), so refuse it for any other public address.
        RequireSecureUnlessLocal(failures, "Meety:PublicBaseUrl", options.PublicBaseUrl, Uri.UriSchemeHttp);
        RequireSecureUnlessLocal(failures, "Meety:LiveKit:PublicUrl", options.LiveKit.PublicUrl, Uri.UriSchemeWs);
        RequireAbsoluteUrl(failures, "Meety:LiveKit:ApiUrl", options.LiveKit.ApiUrl, Uri.UriSchemeHttp, Uri.UriSchemeHttps);

        if (string.IsNullOrWhiteSpace(options.LiveKit.ApiKey))
        {
            failures.Add("Meety:LiveKit:ApiKey is required.");
        }

        if (string.IsNullOrWhiteSpace(options.LiveKit.ApiSecret))
        {
            failures.Add("Meety:LiveKit:ApiSecret is required.");
        }
        else if (options.LiveKit.ApiSecret.Length < LiveKitOptions.MinimumSecretLength)
        {
            failures.Add($"Meety:LiveKit:ApiSecret must be at least {LiveKitOptions.MinimumSecretLength} characters.");
        }

        for (int i = 0; i < options.Proxy.TrustedNetworks.Count; i++)
        {
            if (!IPNetwork.TryParse(options.Proxy.TrustedNetworks[i], out _))
            {
                failures.Add($"Meety:Proxy:TrustedNetworks:{i} is not a CIDR range (for example 172.16.0.0/12).");
            }
        }

        AbuseOptions abuse = options.Abuse;
        if (abuse.CreationCode.Length > 0 && abuse.CreationCode.Trim().Length < AbuseOptions.MinimumCreationCodeLength)
        {
            failures.Add($"Meety:Abuse:CreationCode must be empty or at least {AbuseOptions.MinimumCreationCodeLength} characters.");
        }

        if (abuse.MaxActiveRooms < 0)
        {
            failures.Add("Meety:Abuse:MaxActiveRooms must be 0 (no cap) or more.");
        }

        foreach ((string key, int value) in (ReadOnlySpan<(string, int)>)[
            ("CreatePerMinute", abuse.CreatePerMinute),
            ("JoinPerMinute", abuse.JoinPerMinute),
            ("IdentityPerMinute", abuse.IdentityPerMinute),
            ("FailedCodesPerQuarterHour", abuse.FailedCodesPerQuarterHour)])
        {
            if (value < 1)
            {
                failures.Add($"Meety:Abuse:{key} must be at least 1.");
            }
        }

        string testKey = Conferences.TestMeeting.Normalize(options.TestMeeting.Key);
        if (testKey.Length > 0
            && (!Conferences.InvitationKey.IsCanonical(testKey)
                || testKey.Distinct().Count() < TestMeetingOptions.MinimumDistinctCharacters))
        {
            failures.Add("Meety:TestMeeting:Key must be empty or a generated invitation key: 16 random bytes as base64url without padding (22 characters).");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void RequireSecureUnlessLocal(List<string> failures, string key, string value, string insecureScheme)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            && string.Equals(uri.Scheme, insecureScheme, StringComparison.OrdinalIgnoreCase)
            && !IsLocal(uri))
        {
            failures.Add($"{key} must use {(insecureScheme == Uri.UriSchemeHttp ? Uri.UriSchemeHttps : Uri.UriSchemeWss)} unless it points to this computer (localhost or a loopback address).");
        }
    }

    private static bool IsLocal(Uri uri) =>
        uri.IsLoopback
        || string.Equals(uri.IdnHost, "localhost", StringComparison.OrdinalIgnoreCase)
        || uri.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    private static void RequireAbsoluteUrl(List<string> failures, string key, string value, params string[] schemes)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add($"{key} is required.");
            return;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || !schemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            failures.Add($"{key} must be an absolute URL with scheme {string.Join(" or ", schemes)}.");
        }
    }
}
