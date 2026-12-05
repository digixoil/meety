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
