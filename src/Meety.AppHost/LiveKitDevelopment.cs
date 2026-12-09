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

    /// <summary>LiveKit's Prometheus port inside the container network; not published on the host.</summary>
    public const int MetricsPort = 6789;

    /// <summary>OpenTelemetry Collector (contrib: it has the Prometheus receiver) that scrapes
    /// LiveKit's metrics and sends them to the dashboard over OTLP.</summary>
    public const string CollectorImage = "otel/opentelemetry-collector-contrib";
    public const string CollectorTag = "0.166.0";

    /// <summary>Scrape LiveKit every 10 s, export to the endpoint and key Aspire gives the container.
    /// The metrics carry the collector's own identity (OTEL_SERVICE_NAME, and the instance id in
    /// OTEL_RESOURCE_ATTRIBUTES): the dashboard links telemetry to a resource by name and instance
    /// id, and the scrape's own (job "livekit", instance "livekit:6789") match no resource, so they
    /// showed as a separate telemetry source named livekit.</summary>
    public static readonly string CollectorConfig = $$"""
        receivers:
          prometheus:
            config:
              scrape_configs:
                - job_name: livekit
                  scrape_interval: 10s
                  static_configs:
                    - targets: ["livekit:{{MetricsPort}}"]
        processors:
          resource_detection:
            detectors: [env]
            override: true
          resource:
            attributes:
              - key: service.name
                value: ${env:OTEL_SERVICE_NAME}
                action: upsert
        exporters:
          otlp_grpc:
            endpoint: ${env:OTEL_EXPORTER_OTLP_ENDPOINT}
            tls:
              insecure: true
            headers:
              x-otlp-api-key: ${env:MEETY_OTLP_API_KEY}
        service:
          pipelines:
            metrics:
              receivers: [prometheus]
              processors: [resource_detection, resource]
              exporters: [otlp_grpc]
          telemetry:
            logs:
              level: warn
        """;

    /// <summary>Where LiveKit posts its room and participant events: the server's receiver
    /// (Meety:Observability:LiveKitWebhooks), reached from the container through Aspire.</summary>
    public const string WebhookPath = "/system/livekit/webhook";

    public static ReferenceExpression Config(
        DevelopmentCredentials credentials, string mediaAddress, LiveKitRoomSettings rooms, string logLevel, EndpointReference? server)
    {
        ReferenceExpressionBuilder config = new();
        config.Append($"""
        port: {HttpPort.ToString(CultureInfo.InvariantCulture)}
        prometheus_port: {MetricsPort.ToString(CultureInfo.InvariantCulture)}
        logging:
          level: {logLevel}
          pion_level: error
        keys:
          "{credentials.ApiKey}": "{credentials.ApiSecret}"
        rtc:
          tcp_port: {RtcTcpPort.ToString(CultureInfo.InvariantCulture)}
          udp_port: {RtcUdpPort.ToString(CultureInfo.InvariantCulture)}
          use_external_ip: false
          node_ip: "{mediaAddress}"
        room:
          auto_create: false
          empty_timeout: {rooms.EmptyTimeoutSeconds.ToString(CultureInfo.InvariantCulture)}
          departure_timeout: {rooms.DepartureTimeoutSeconds.ToString(CultureInfo.InvariantCulture)}
          max_participants: {rooms.MaxParticipants.ToString(CultureInfo.InvariantCulture)}
          enable_remote_unmute: false

        """);
        if (server is not null)
        {
            config.Append($"""
                webhook:
                  api_key: "{credentials.ApiKey}"
                  urls:
                    - "{server}{WebhookPath}"

                """);
        }

        return config.Build();
    }
}

/// <summary>Aspire reaches services on the host from containers through its container tunnel, an
/// image it builds with Docker buildx (part of Docker Desktop; on Linux the docker-buildx-plugin
/// package). Without it, a container referring to a host endpoint fails to start, so LiveKit's
/// webhooks and metrics are wired only when buildx answers.</summary>
internal static class ContainerTunnel
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    public static bool IsAvailable(out string? problem)
    {
        System.Diagnostics.ProcessStartInfo start = new("docker", "buildx version")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        try
        {
            using System.Diagnostics.Process process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("docker did not start");
            if (!process.WaitForExit(CheckTimeout))
            {
                process.Kill(entireProcessTree: true);
                problem = "Docker did not answer whether buildx is installed.";
                return false;
            }

            problem = process.ExitCode == 0 ? null : "Docker buildx is not installed (Aspire builds its container tunnel with it). Install it and start again.";
            return problem is null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            problem = "the docker command was not found.";
            return false;
        }
    }
}
