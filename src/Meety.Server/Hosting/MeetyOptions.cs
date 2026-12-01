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
}

/// <summary>Connection to the LiveKit server that belongs to this Meety stack.</summary>
public sealed class LiveKitOptions
{
    /// <summary>Minimum API secret length; LiveKit rejects shorter secrets outside development mode.</summary>
    public const int MinimumSecretLength = 32;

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
    /// <summary>CIDR ranges of trusted proxies, for example <c>172.16.0.0/12</c>. Empty: trust none.</summary>
    public IList<string> TrustedNetworks { get; } = [];
}

/// <summary>Persistence of the ASP.NET Core Data Protection key ring (protects the name cookie).</summary>
public sealed class DataProtectionSettings
{
    /// <summary>Directory for the key ring, on a persistent volume in containers.
    /// Empty: the framework default (keys are lost when the container is recreated).</summary>
    public string KeysPath { get; set; } = string.Empty;
}
