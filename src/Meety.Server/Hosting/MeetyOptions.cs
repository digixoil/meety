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

    /// <summary>Applications allowed to use the integration API, each with its own id and keys
    /// (<c>Meety:Integrations:0:Id</c>, …). The API is off while the list is empty.</summary>
    public IList<IntegrationClient> Integrations { get; } = [];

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

/// <summary>Meety-wide settings of the integration API (<c>/integration/v1</c>); the applications
/// themselves are <see cref="MeetyOptions.Integrations"/>.</summary>
public sealed class IntegrationOptions
{
    public const int MinimumKeyLength = 32;

    /// <summary>Longest key a request may present; longer configured keys could never match.</summary>
    public const int MaximumKeyLength = 512;

    /// <summary>The operator's longest meeting, in minutes (default 24 hours): every integration
    /// meeting ends at the latest then, also when an application asks for nothing.</summary>
    public int MaxDurationMinutes { get; set; } = 1440;

    /// <summary>Most connections an integration meeting may allow; 0 leaves LiveKit's limit.</summary>
    public int MaxConnections { get; set; }

    /// <summary>Most connections of one participant in one meeting, counted when an admission is
    /// issued (best effort: admissions not yet used and simultaneous requests can exceed it by a few).</summary>
    public int MaxConnectionsPerParticipant { get; set; } = 4;

    /// <summary>Secrets from which room names are derived. The first names new rooms; the others are
    /// still looked up, so a secret can be replaced while meetings run. Empty: derived from the
    /// LiveKit secret.</summary>
    public IList<string> RoomSecrets { get; } = [];

    /// <summary>How long an instant meeting's launch options (devices on, join at once) apply after
    /// the link is made; later the link opens the ordinary pre-join screen.</summary>
    public int LaunchMinutes { get; set; } = 15;

    /// <summary>A key travels in the Authorization header: visible ASCII only, no spaces.</summary>
    public static bool IsKeyText(string key) => key.All(c => c is > ' ' and <= '~');

    /// <summary>Serve the interactive API reference page (<c>/integration/reference</c>) while the API
    /// is on. Off by default; the OpenAPI document (<c>/integration/openapi/v1.json</c>) is served
    /// whenever the API is on.</summary>
    public bool ReferencePage { get; set; }

    /// <summary>The room secrets as used: trimmed, blank entries removed.</summary>
    public IReadOnlyList<string> EffectiveRoomSecrets() =>
        RoomSecrets.Select(secret => secret?.Trim() ?? string.Empty).Where(secret => secret.Length > 0).ToList();
}

/// <summary>One application that uses the integration API. Its <see cref="Id"/> scopes its meetings:
/// two applications never see, end or admit to each other's meetings.</summary>
public sealed class IntegrationClient
{
    public const int MaximumIdLength = 32;

    /// <summary>Stable name of the application (letters, digits, <c>-</c>); replacing a key keeps it.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Keys (<c>Authorization: Bearer</c>); a list, so a key can be replaced without a gap.</summary>
    public IList<string> Keys { get; } = [];

    /// <summary>Origins to which a meeting page may return after leaving (<c>https://app.example.com</c>).</summary>
    public IList<string> ReturnOrigins { get; } = [];

    /// <summary>Where notifications about this application's meetings go; empty: none.</summary>
    public string NotificationUrl { get; set; } = string.Empty;

    /// <summary>Secret that signs the notifications, with its id in the signature header.</summary>
    public string NotificationSecret { get; set; } = string.Empty;

    public string NotificationKeyId { get; set; } = "1";

    /// <summary>Most connections per meeting for this application; 0: the operator's limit.</summary>
    public int MaxConnections { get; set; }

    /// <summary>Longest meeting for this application, in minutes; 0: the operator's limit.</summary>
    public int MaxDurationMinutes { get; set; }

    /// <summary>The keys as used: trimmed, blank entries removed.</summary>
    public IReadOnlyList<string> EffectiveKeys() =>
        Keys.Select(key => key?.Trim() ?? string.Empty).Where(key => key.Length > 0).ToList();

    /// <summary>Nothing set: an entry that a deployment template passes with empty values, ignored
    /// like a blank key.</summary>
    public bool IsBlank() =>
        string.IsNullOrWhiteSpace(Id) && EffectiveKeys().Count == 0 && string.IsNullOrWhiteSpace(NotificationUrl)
        && ReturnOrigins.All(string.IsNullOrWhiteSpace);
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
