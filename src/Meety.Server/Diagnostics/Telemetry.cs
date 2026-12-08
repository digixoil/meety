using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Meety.Server.Diagnostics;

/// <summary>OpenTelemetry export: off unless the operator names an OTLP endpoint with the standard
/// variables (<c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, or one per signal), so nothing is sent anywhere by
/// default. Any OTLP receiver works: an OpenTelemetry Collector (and from there Prometheus, Grafana,
/// Jaeger, ...), or the Aspire dashboard in development. Export runs in the background with bounded
/// queues: an unreachable receiver loses telemetry, never delays or fails a request.
/// <para>What leaves the process is bounded on purpose: request spans and metrics carry route
/// templates (<c>/api/conferences/{key}</c>), never the request path or query, where invitation keys,
/// scheduled links and launch options travel, and request spans keep only an allow-list of
/// attributes (no user agent, no visitor address); logs are the catalog's messages (no names, keys
/// or tokens), and ASP.NET Core's own request logs, which hold paths, are not exported.</para></summary>
public static class Telemetry
{
    private const string DefaultExportTimeoutMilliseconds = "3000";

    private static readonly string[] SignalEndpoints =
    [
        "OTEL_EXPORTER_OTLP_ENDPOINT",
        "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT",
        "OTEL_EXPORTER_OTLP_METRICS_ENDPOINT",
        "OTEL_EXPORTER_OTLP_LOGS_ENDPOINT",
    ];

    /// <summary>True when an OTLP endpoint is set and <c>OTEL_SDK_DISABLED</c> is not true.</summary>
    public static bool IsExportConfigured(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return !string.Equals(configuration["OTEL_SDK_DISABLED"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
            && SignalEndpoints.Any(name => !string.IsNullOrWhiteSpace(configuration[name]));
    }

    public static void AddMeetyTelemetry(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton<MeetyMetrics>();

        // A visitor's trace context and baggage are never adopted: Meety starts its own traces, and
        // nothing a browser sends travels on to LiveKit or into exported spans.
        builder.Services.AddSingleton<DistributedContextPropagator>(new IgnoreIncomingTraceContext());

        // ASP.NET Core's own request logs print the raw path (invitation keys, scheduled links) and
        // repeat what the completion log (RequestLogging) says by route template: never below Warning,
        // whatever Logging:LogLevel says for Microsoft.AspNetCore, in the console and in exports.
        foreach (string category in (string[])["Microsoft.AspNetCore.Hosting.Diagnostics", "Microsoft.AspNetCore.Routing.EndpointMiddleware", "Microsoft.AspNetCore.Http.Result"])
        {
            builder.Logging.AddFilter(category, LogLevel.Warning);
        }

        // The health check service logs every unhealthy probe as an error, every few seconds while
        // LiveKit is away; LiveKitHealthCheck logs each change once instead. An operator's level wins.
        const string HealthChecks = "Microsoft.Extensions.Diagnostics.HealthChecks.DefaultHealthCheckService";
        if (builder.Configuration[$"Logging:LogLevel:{HealthChecks}"] is null)
        {
            builder.Logging.AddFilter(HealthChecks, LogLevel.Critical);
        }

        // Diagnostic profile: the server's decisions (Debug) are logged too, unless the operator set
        // Meety's own level.
        if (new Hosting.ObservabilityOptions { Profile = builder.Configuration["Meety:Observability:Profile"] ?? string.Empty }.IsDiagnostic
            && builder.Configuration["Logging:LogLevel:Meety"] is null)
        {
            builder.Logging.AddFilter("Meety", LogLevel.Debug);
        }

        if (!IsExportConfigured(builder.Configuration))
        {
            return;
        }

        // The instrumentation below reads incoming context through OpenTelemetry's own propagator:
        // it extracts nothing either. Outgoing calls are not affected (the runtime injects them).
        Sdk.SetDefaultTextMapPropagator(new OpenTelemetry.Context.Propagation.CompositeTextMapPropagator([]));

        // A receiver that does not answer delays the last flush at shutdown by this much (per
        // export); the SDK's 10 s default outlasts Docker's stop timeout. An operator's value wins.
        if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_TIMEOUT"]))
        {
            builder.Configuration.AddInMemoryCollection([new("OTEL_EXPORTER_OTLP_TIMEOUT", DefaultExportTimeoutMilliseconds)]);
        }

        string version = ComponentIdentity.Current.Version;
        builder.Logging.AddOpenTelemetry(logs =>
        {
            logs.IncludeFormattedMessage = true;
            logs.IncludeScopes = false;
        });

        // ASP.NET Core logs request paths (for example "Request starting ... /conference/<key>") at
        // Information: exported only from Warning up, whatever the console shows.
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft.AspNetCore", LogLevel.Warning);

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(
                    serviceName: builder.Configuration["OTEL_SERVICE_NAME"] is { Length: > 0 } name ? name : "meety",
                    serviceVersion: version,
                    // An instance id given in OTEL_RESOURCE_ATTRIBUTES wins: the Aspire dashboard links
                    // telemetry to its resource by it. Otherwise the host name (the container or pod).
                    autoGenerateServiceInstanceId: false,
                    serviceInstanceId: GivesInstanceId(builder.Configuration["OTEL_RESOURCE_ATTRIBUTES"]) ? null : Environment.MachineName)
                .AddAttributes(ResourceAttributes(builder.Environment.EnvironmentName)))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation(options =>
                {
                    options.RecordException = false;
                    // Probes (every few seconds from Docker, Kubernetes or Aspire) would drown the
                    // traces; the LiveKit check they trigger is left out with them.
                    options.Filter = context => !RequestLogging.IsProbe(context.Request.Path);
                })
                .AddSource("System.Net.Http", MeetyMetrics.ActivitySourceName)
                .AddProcessor(new RequestRedactor()))
            .WithMetrics(metrics => metrics
                .AddMeter(
                    "Microsoft.AspNetCore.Hosting",
                    "Microsoft.AspNetCore.Server.Kestrel",
                    "Microsoft.AspNetCore.Diagnostics",
                    "Microsoft.AspNetCore.RateLimiting",
                    "System.Net.Http",
                    "System.Runtime",
                    MeetyMetrics.MeterName))
            .UseOtlpExporter();
    }

    private static bool GivesInstanceId(string? resourceAttributes) =>
        resourceAttributes?.Split(',').Any(pair => pair.Split('=', 2)[0].Trim() == "service.instance.id") == true;

    /// <summary>Which build runs in which environment; OTEL_RESOURCE_ATTRIBUTES adds platform identity
    /// (for example k8s.pod.name) through the SDK's own detector.</summary>
    private static Dictionary<string, object> ResourceAttributes(string environment)
    {
        Dictionary<string, object> attributes = new(StringComparer.Ordinal) { ["deployment.environment.name"] = environment };
        if (ComponentIdentity.Current.Commit is { } commit)
        {
            attributes["vcs.ref.head.revision"] = commit;
        }

        return attributes;
    }

    /// <summary>Server spans keep only these attributes; everything else (the path and query, where
    /// keys, links and launch options travel, the user agent, the visitor's address) is removed before
    /// export, also when a newer instrumentation adds attributes. The name stays the route template.</summary>
    internal static readonly HashSet<string> ServerSpanAttributes = new(StringComparer.Ordinal)
    {
        "http.request.method", "http.request.method_original", "http.route", "http.response.status_code",
        "url.scheme", "server.address", "server.port", "network.protocol.version", "error.type",
        RequestOutcome.OutcomeTag, RequestOutcome.MeetingKindTag,
    };

    private sealed class RequestRedactor : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (data.Kind != ActivityKind.Server)
            {
                return; // client calls go to LiveKit only: their URL holds no key
            }

            List<string>? removed = null;
            foreach (KeyValuePair<string, object?> tag in data.TagObjects)
            {
                if (!ServerSpanAttributes.Contains(tag.Key))
                {
                    (removed ??= []).Add(tag.Key);
                }
            }

            foreach (string tag in removed ?? [])
            {
                data.SetTag(tag, null);
            }

            data.SetStatus(data.Status); // drops a description (exception text), keeps the status

            // Without a route (an unknown path), the name would be the path itself.
            if (data.GetTagItem("http.route") is null)
            {
                data.DisplayName = data.GetTagItem("http.request.method") as string ?? "HTTP";
            }
        }
    }

    /// <summary>Extracts nothing from incoming requests; injects nothing (outgoing calls use the
    /// process-wide propagator, not this one).</summary>
    private sealed class IgnoreIncomingTraceContext : DistributedContextPropagator
    {
        public override IReadOnlyCollection<string> Fields { get; } = [];

        public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter)
        {
        }

        public override void ExtractTraceIdAndState(object? carrier, PropagatorGetterCallback? getter, out string? traceId, out string? traceState)
        {
            traceId = null;
            traceState = null;
        }

        public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(object? carrier, PropagatorGetterCallback? getter) => null;
    }
}
