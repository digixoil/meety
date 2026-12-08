namespace Meety.Server.Hosting;

/// <summary>Application settings bound from the <c>Meety</c> section (environment: <c>Meety__*</c>).</summary>
public sealed class MeetyOptions
{
    public const string SectionName = "Meety";

    /// <summary>Public origin of the web application, for example <c>https://meet.example.com</c>.
    /// Invitation links are built from it, never from the request Host header.</summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    public LiveKitOptions LiveKit { get; set; } = new();

    public ProxyOptions Proxy { get; set; } = new();

    public DataProtectionSettings DataProtection { get; set; } = new();

    public AbuseOptions Abuse { get; set; } = new();

    public TestMeetingOptions TestMeeting { get; set; } = new();

    public SchedulingOptions Scheduling { get; set; } = new();

    public IntegrationOptions Integration { get; set; } = new();

    public ObservabilityOptions Observability { get; set; } = new();
}

/// <summary>How much the server observes beyond its standard logs, metrics and traces. Where they
/// go is set apart, with the standard <c>OTEL_*</c> variables (see Diagnostics.Telemetry).</summary>
public sealed class ObservabilityOptions
{
    public const string Standard = "Standard";
    public const string Diagnostic = "Diagnostic";

    /// <summary><c>Standard</c> (default): what an operator needs, at negligible cost.
    /// <c>Diagnostic</c>, for development and troubleshooting: the server's decisions are logged at
    /// Debug, browsers in a meeting report what happens on their side (connection, reconnections,
    /// devices, media quality), and a participant's browser reports, LiveKit events and join request
    /// form one trace.</summary>
    public string Profile { get; set; } = Standard;

    /// <summary>Accept LiveKit's webhooks (room and participant events) at
    /// <c>/system/livekit/webhook</c>; LiveKit must be configured to send them, signed with
    /// Meety's API key. Off: the path answers 404.</summary>
    public bool LiveKitWebhooks { get; set; }

    public bool IsDiagnostic => string.Equals(Profile?.Trim(), Diagnostic, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Scheduled meetings: signed links that may start their meeting during a planned period.
/// Off unless the signing secret is set.</summary>
public sealed class SchedulingOptions
{
    /// <summary>Fewest bytes the decoded secret must have.</summary>
    public const int MinimumSecretBytes = 32;

    /// <summary>Base64 of at least 32 random bytes (<c>openssl rand -base64 32</c>), used only to
    /// sign scheduled-meeting links. Changing or losing it makes every link issued before stop
    /// working. Empty: no scheduled meetings.</summary>
    public string SigningSecret { get; set; } = string.Empty;

    /// <summary>Latest planned end, in days from now, when a link is made.</summary>
    public int MaxDaysAhead { get; set; } = 90;

    /// <summary>Longest planned meeting, in hours.</summary>
    public int MaxHours { get; set; } = 12;
}

/// <summary>The optional API for other applications (<c>/integration/v1</c>). Off unless at least
/// one key is set.</summary>
public sealed class IntegrationOptions
{
    public const int MinimumKeyLength = 32;

    /// <summary>How long an instant meeting's launch options (devices on, join at once) apply after
    /// the link is made; later the link opens the ordinary pre-join screen.</summary>
    public int LaunchMinutes { get; set; } = 15;

    /// <summary>Longest key a request may present; longer configured keys could never match.</summary>
    public const int MaximumKeyLength = 512;

    /// <summary>A key travels in the Authorization header: visible ASCII only, no spaces.</summary>
    public static bool IsKeyText(string key) => key.All(c => c is > ' ' and <= '~');

    /// <summary>Shared keys; any of them gives full access to the API. A list, so a key can be
    /// replaced without a gap. Blank entries are ignored.</summary>
    public IList<string> ApiKeys { get; } = [];

    /// <summary>Serve the interactive API reference page (<c>/integration/reference</c>) while the API
    /// is on. Off by default; the OpenAPI document (<c>/integration/openapi/v1.json</c>) is served
    /// whenever the API is on.</summary>
    public bool ReferencePage { get; set; }

    /// <summary>The keys as used: trimmed, blank entries removed.</summary>
    public IReadOnlyList<string> EffectiveKeys() =>
        ApiKeys.Select(key => key?.Trim() ?? string.Empty).Where(key => key.Length > 0).ToList();
}

/// <summary>A meeting with a fixed link for testing: its link keeps working after the meeting
/// ends, and joining it never needs the creation code. Off by default.</summary>
public sealed class TestMeetingOptions
{
    /// <summary>Fewest different characters a key may have: random keys have about 18, so fewer
    /// points to a typed pattern rather than a generated key.</summary>
    public const int MinimumDistinctCharacters = 8;

    /// <summary>The test meeting's invitation key: 16 random bytes as unpadded base64url
    /// (22 characters), for example from <c>openssl rand 16 | basenc --base64url | tr -d =</c>.
    /// Its link is <c>{PublicBaseUrl}/conference/{Key}</c>. Empty: no test meeting.</summary>
    public string Key { get; set; } = string.Empty;
}

/// <summary>Protection against anonymous resource use: rate limits per client address, an optional
/// code for starting meetings (joining with a link never needs it), and a cap on active meetings.</summary>
public sealed class AbuseOptions
{
    public const int MinimumCreationCodeLength = 8;

    /// <summary>When set, starting a meeting requires this code. Empty: anyone may start meetings.</summary>
    public string CreationCode { get; set; } = string.Empty;

    /// <summary>Most meetings that may exist at the same time; 0 disables the cap.</summary>
    public int MaxActiveRooms { get; set; } = 100;

    /// <summary>Meetings one client address may start per minute.</summary>
    public int CreatePerMinute { get; set; } = 10;

    /// <summary>Join requests (token issuance) per client address per minute.</summary>
    public int JoinPerMinute { get; set; } = 60;

    /// <summary>Display-name changes per client address per minute.</summary>
    public int IdentityPerMinute { get; set; } = 30;

    /// <summary>Wrong creation codes per client address per 15 minutes before further attempts are refused.</summary>
    public int FailedCodesPerQuarterHour { get; set; } = 5;
}

/// <summary>Connection to the LiveKit server that belongs to this Meety stack.</summary>
public sealed class LiveKitOptions
{
    /// <summary>Minimum API secret length; LiveKit rejects shorter secrets outside development mode.</summary>
    public const int MinimumSecretLength = 32;

    /// <summary>The secret of the local presets and development settings; refused for any public
    /// address other than this computer, since it is published.</summary>
    public const string DevelopmentSecret = "meety-dev-secret-not-for-production-use-0001";

    /// <summary>WebSocket URL browsers use for signaling, for example <c>wss://rtc.example.com</c>.</summary>
    public string PublicUrl { get; set; } = string.Empty;

    /// <summary>Private HTTP URL the server uses for the room API and health checks,
    /// for example <c>http://livekit:7880</c>.</summary>
    public string ApiUrl { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    public string ApiSecret { get; set; } = string.Empty;
}

/// <summary>Reverse proxies whose X-Forwarded-* headers are trusted.</summary>
public sealed class ProxyOptions
{
    /// <summary>CIDR ranges of trusted proxies, for example <c>172.16.0.0/12</c>: every proxy between
    /// visitors and the app (an edge proxy and an ingress controller are two). Empty: trust none.</summary>
    public IList<string> TrustedNetworks { get; } = [];
}

/// <summary>Persistence of the ASP.NET Core Data Protection key ring (protects the name cookie).</summary>
public sealed class DataProtectionSettings
{
    /// <summary>Directory for the key ring, on a persistent volume in containers.
    /// Empty: the framework default (keys are lost when the container is recreated).</summary>
    public string KeysPath { get; set; } = string.Empty;
}
