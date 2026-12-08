using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Meety.AppHost;

/// <summary>The Vite dev server: the only address the browser opens.</summary>
internal static class Web
{
    public const int Port = 5173;

    /// <summary>127.0.0.1, not localhost: the server's origin check compares exact origins.</summary>
    public static readonly string Origin = $"http://127.0.0.1:{Port}";
}

/// <summary>The development credentials, read from the server's Development settings
/// (src/Meety.Server/appsettings.Development.json), the one place they live; the local-debug
/// Compose preset repeats them. The server gets them from here as well, so the server and LiveKit
/// always agree, whatever else overrides the server's settings.</summary>
internal sealed record DevelopmentCredentials(string ApiKey, string ApiSecret)
{
    public static DevelopmentCredentials Load(string appHostDirectory)
    {
        string path = Path.GetFullPath(Path.Combine(appHostDirectory, "..", "Meety.Server", "appsettings.Development.json"));
        IConfigurationRoot settings = new ConfigurationBuilder().AddJsonFile(path, optional: false).Build();
        string? key = settings["Meety:LiveKit:ApiKey"];
        string? secret = settings["Meety:LiveKit:ApiSecret"];
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException($"{path} has no Meety:LiveKit:ApiKey and ApiSecret.");
        }

        return new DevelopmentCredentials(key, secret);
    }
}

/// <summary>Room limits and timeouts, from the AppHost configuration section LiveKit:Room
/// (appsettings.json: the Compose defaults; launch profiles shorten them).</summary>
internal sealed record LiveKitRoomSettings(int EmptyTimeoutSeconds, int DepartureTimeoutSeconds, int MaxParticipants)
{
    public static LiveKitRoomSettings From(IConfigurationSection section) => new(
        Read(section, "EmptyTimeoutSeconds", 300),
        Read(section, "DepartureTimeoutSeconds", 60),
        Read(section, "MaxParticipants", 10));

    private static int Read(IConfigurationSection section, string name, int fallback)
    {
        string? value = section[name];
        if (value is null)
        {
            return fallback;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? number
            : throw new InvalidOperationException($"LiveKit:Room:{name} must be a whole number of 0 or more, not '{value}'.");
    }
}

/// <summary>LiveKit as in the Compose stack (deploy/compose/compose.yaml): same image, same ports,
/// same room rules; no TURN (the TURN checks use ci/turn-check.sh).</summary>
internal static class LiveKitDevelopment
{
    /// <summary>Keep equal to MEETY_LIVEKIT_IMAGE in deploy/compose (ci/gates.sh compares the pins).</summary>
    public const string Image = "livekit/livekit-server";
    public const string Tag = "v1.13.11";

    public const int HttpPort = 7880;
    public const int RtcTcpPort = 7881;
    public const int RtcUdpPort = 7882;

    public static readonly string PublicUrl = $"ws://127.0.0.1:{HttpPort}";
    public static readonly string ApiUrl = $"http://127.0.0.1:{HttpPort}";

    public static string[] MediaPortArgs() =>
    [
        "--publish", $"0.0.0.0:{RtcTcpPort}:{RtcTcpPort}/tcp",
        "--publish", $"0.0.0.0:{RtcUdpPort}:{RtcUdpPort}/udp",
    ];

    public static string Config(DevelopmentCredentials credentials, string mediaAddress, LiveKitRoomSettings rooms, string logLevel) => $"""
        port: {HttpPort}
        logging:
          level: {logLevel}
          pion_level: error
        keys:
          "{credentials.ApiKey}": "{credentials.ApiSecret}"
        rtc:
          tcp_port: {RtcTcpPort}
          udp_port: {RtcUdpPort}
          use_external_ip: false
          node_ip: "{mediaAddress}"
        room:
          auto_create: false
          empty_timeout: {rooms.EmptyTimeoutSeconds}
          departure_timeout: {rooms.DepartureTimeoutSeconds}
          max_participants: {rooms.MaxParticipants}
          enable_remote_unmute: false
        """;
}
