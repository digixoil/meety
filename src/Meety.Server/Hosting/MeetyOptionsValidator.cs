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
        if (Uri.TryCreate(options.LiveKit.PublicUrl, UriKind.Absolute, out Uri? signaling)
            && (!string.IsNullOrEmpty(signaling.Query) || !string.IsNullOrEmpty(signaling.Fragment)))
        {
            failures.Add("Meety:LiveKit:PublicUrl must not contain a query or fragment.");
        }

        // A page served over HTTPS cannot open an unencrypted WebSocket (mixed content).
        if (publicBase?.Scheme == Uri.UriSchemeHttps && signaling?.Scheme == Uri.UriSchemeWs)
        {
            failures.Add("Meety:LiveKit:PublicUrl must use wss when Meety:PublicBaseUrl uses https.");
        }

        // Browsers grant camera and microphone only to secure origins; plain HTTP or WS is usable
        // only on this computer (loopback, localhost), so refuse it for any other public address.
        RequireSecureUnlessLocal(failures, "Meety:PublicBaseUrl", options.PublicBaseUrl, Uri.UriSchemeHttp);
        RequireSecureUnlessLocal(failures, "Meety:LiveKit:PublicUrl", options.LiveKit.PublicUrl, Uri.UriSchemeWs);
        RequireAbsoluteUrl(failures, "Meety:LiveKit:ApiUrl", options.LiveKit.ApiUrl, Uri.UriSchemeHttp, Uri.UriSchemeHttps);
        // The room API and the readiness check both use /twirp/... on this origin; a path would be ignored.
        if (Uri.TryCreate(options.LiveKit.ApiUrl, UriKind.Absolute, out Uri? api)
            && (api.AbsolutePath != "/" || !string.IsNullOrEmpty(api.Query) || !string.IsNullOrEmpty(api.Fragment)))
        {
            failures.Add("Meety:LiveKit:ApiUrl must be an origin without path, query or fragment (for example http://livekit:7880).");
        }

        foreach ((string key, Uri? uri) in (ReadOnlySpan<(string, Uri?)>)[
            ("Meety:PublicBaseUrl", publicBase), ("Meety:LiveKit:PublicUrl", signaling), ("Meety:LiveKit:ApiUrl", api)])
        {
            if (uri is not null && !string.IsNullOrEmpty(uri.UserInfo))
            {
                failures.Add($"{key} must not contain a user name or password.");
            }
        }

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
        else if (string.Equals(options.LiveKit.ApiSecret, LiveKitOptions.DevelopmentSecret, StringComparison.Ordinal)
            && publicBase is not null && !IsLocal(publicBase))
        {
            // Published in the repository: anyone could sign tokens for this LiveKit server.
            failures.Add("Meety:LiveKit:ApiSecret is the published development secret; generate a new one for any address other than this computer.");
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

        SchedulingOptions scheduling = options.Scheduling;
        string signingSecret = scheduling.SigningSecret?.Trim() ?? string.Empty;
        if (signingSecret.Length > 0)
        {
            byte[]? decoded = Conferences.ScheduledMeetings.DecodeSecret(signingSecret);
            if (decoded is null || decoded.Length < SchedulingOptions.MinimumSecretBytes)
            {
                failures.Add($"Meety:Scheduling:SigningSecret must be empty or base64 of at least {SchedulingOptions.MinimumSecretBytes} random bytes (openssl rand -base64 32).");
            }
            else if (decoded.Distinct().Count() < SchedulingOptions.MinimumSecretBytes / 2)
            {
                failures.Add("Meety:Scheduling:SigningSecret looks like a pattern, not random bytes; generate one with openssl rand -base64 32.");
            }
        }

        if (scheduling.MaxDaysAhead is < 1 or > 3650)
        {
            failures.Add("Meety:Scheduling:MaxDaysAhead must be between 1 and 3650.");
        }

        if (scheduling.MaxHours is < 1 or > 168)
        {
            failures.Add("Meety:Scheduling:MaxHours must be between 1 and 168.");
        }

        string profile = options.Observability.Profile?.Trim() ?? string.Empty;
        if (!string.Equals(profile, ObservabilityOptions.Standard, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(profile, ObservabilityOptions.Diagnostic, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("Meety:Observability:Profile must be Standard or Diagnostic.");
        }

        if (options.Integration.LaunchMinutes is < 1 or > 1440)
        {
            failures.Add("Meety:Integration:LaunchMinutes must be between 1 and 1440.");
        }

        string liveKitSecret = options.LiveKit.ApiSecret ?? string.Empty;
        ValidateIntegrations(options, signingSecret, liveKitSecret, failures);

        if (signingSecret.Length > 0 && string.Equals(signingSecret, liveKitSecret, StringComparison.Ordinal))
        {
            failures.Add("Meety:Scheduling:SigningSecret must differ from Meety:LiveKit:ApiSecret.");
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

    private static void ValidateIntegrations(MeetyOptions options, string signingSecret, string liveKitSecret, List<string> failures)
    {
        IntegrationOptions integration = options.Integration;
        if (integration.MaxDurationMinutes is < 1 or > 10080)
        {
            failures.Add("Meety:Integration:MaxDurationMinutes must be between 1 and 10080 (7 days).");
        }

        if (integration.MaxConnections is < 0 or > 1000)
        {
            failures.Add("Meety:Integration:MaxConnections must be between 0 (LiveKit's limit) and 1000.");
        }

        if (integration.MaxConnectionsPerParticipant is < 1 or > 100)
        {
            failures.Add("Meety:Integration:MaxConnectionsPerParticipant must be between 1 and 100.");
        }

        HashSet<string> others = new(StringComparer.Ordinal) { signingSecret, liveKitSecret, options.Abuse.CreationCode.Trim() };
        others.Remove(string.Empty);
        for (int i = 0; i < integration.RoomSecrets.Count; i++)
        {
            string secret = integration.RoomSecrets[i]?.Trim() ?? string.Empty;
            if (secret.Length > 0 && (secret.Length < IntegrationOptions.MinimumKeyLength || others.Contains(secret)))
            {
                failures.Add($"Meety:Integration:RoomSecrets:{i} must be empty or at least {IntegrationOptions.MinimumKeyLength} random characters, different from the other secrets.");
            }
        }

        HashSet<string> ids = new(StringComparer.Ordinal);
        HashSet<string> keys = new(StringComparer.Ordinal);
        for (int i = 0; i < options.Integrations.Count; i++)
        {
            IntegrationClient client = options.Integrations[i];
            if (client.IsBlank())
            {
                continue;
            }

            string name = $"Meety:Integrations:{i}";
            string id = client.Id?.Trim() ?? string.Empty;
            if (id.Length is 0 or > IntegrationClient.MaximumIdLength || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                failures.Add($"{name}:Id must be 1 to {IntegrationClient.MaximumIdLength} letters, digits or '-'.");
            }
            else if (!ids.Add(id))
            {
                failures.Add($"{name}:Id repeats another integration's id.");
            }

            IReadOnlyList<string> effective = client.EffectiveKeys();
            if (effective.Count == 0)
            {
                failures.Add($"{name}:Keys needs at least one key.");
            }

            for (int k = 0; k < client.Keys.Count; k++)
            {
                string key = client.Keys[k]?.Trim() ?? string.Empty;
                if (key.Length == 0)
                {
                    continue;
                }

                if (key.Length is < IntegrationOptions.MinimumKeyLength or > IntegrationOptions.MaximumKeyLength
                    || key.Distinct().Count() < 8 || !IntegrationOptions.IsKeyText(key))
                {
                    failures.Add($"{name}:Keys:{k} must be empty or {IntegrationOptions.MinimumKeyLength} to {IntegrationOptions.MaximumKeyLength} random visible ASCII characters without spaces (openssl rand -base64 32).");
                }

                // Each secret has one purpose: a key must not double as another secret.
                if (others.Contains(key) || integration.EffectiveRoomSecrets().Contains(key, StringComparer.Ordinal))
                {
                    failures.Add($"{name}:Keys:{k} must differ from the other secrets (signing secret, LiveKit secret, creation code, room secrets).");
                }

                if (!keys.Add(key))
                {
                    failures.Add($"{name}:Keys:{k} repeats a key; every key belongs to one integration.");
                }
            }

            for (int o = 0; o < client.ReturnOrigins.Count; o++)
            {
                if (!string.IsNullOrWhiteSpace(client.ReturnOrigins[o]) && !IsOrigin(client.ReturnOrigins[o]))
                {
                    failures.Add($"{name}:ReturnOrigins:{o} must be an origin such as https://app.example.com (no path).");
                }
            }

            string url = client.NotificationUrl?.Trim() ?? string.Empty;
            if (url.Length > 0)
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? address) || address.Scheme is not ("https" or "http"))
                {
                    failures.Add($"{name}:NotificationUrl must be an absolute http or https address.");
                }

                string notificationSecret = client.NotificationSecret?.Trim() ?? string.Empty;
                if (notificationSecret.Length < IntegrationOptions.MinimumKeyLength || others.Contains(notificationSecret)
                    || effective.Contains(notificationSecret, StringComparer.Ordinal))
                {
                    failures.Add($"{name}:NotificationSecret must be at least {IntegrationOptions.MinimumKeyLength} random characters when notifications are on, different from the keys and the other secrets.");
                }

                // Notifications are built from LiveKit's webhooks, which only this setting accepts.
                if (!options.Observability.LiveKitWebhooks)
                {
                    failures.Add($"{name}:NotificationUrl needs Meety:Observability:LiveKitWebhooks (and LiveKit's webhooks sent to Meety).");
                }

                if (string.IsNullOrWhiteSpace(client.NotificationKeyId) || client.NotificationKeyId.Trim().Length > 32 || !client.NotificationKeyId.Trim().All(char.IsAsciiLetterOrDigit))
                {
                    failures.Add($"{name}:NotificationKeyId must be 1 to 32 letters or digits.");
                }
            }

            if (client.MaxConnections < 0 || (integration.MaxConnections > 0 && client.MaxConnections > integration.MaxConnections))
            {
                failures.Add($"{name}:MaxConnections must be between 0 and Meety:Integration:MaxConnections.");
            }

            if (client.MaxDurationMinutes < 0 || client.MaxDurationMinutes > integration.MaxDurationMinutes)
            {
                failures.Add($"{name}:MaxDurationMinutes must be between 0 and Meety:Integration:MaxDurationMinutes.");
            }
        }
    }

    private static bool IsOrigin(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out Uri? origin)
        && origin.Scheme is "https" or "http"
        && origin.AbsolutePath == "/" && string.IsNullOrEmpty(origin.Query) && string.IsNullOrEmpty(origin.Fragment)
        && string.IsNullOrEmpty(origin.UserInfo)
        && !value!.Trim().EndsWith('/');
}
