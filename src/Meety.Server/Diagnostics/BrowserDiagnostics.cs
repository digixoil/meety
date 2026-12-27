using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Meety.Server.Api;
using Meety.Server.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Server.Diagnostics;

/// <summary>A browser's report: what happened on its side of a meeting since the last one.
/// <c>Capability</c>: the value the join answer gave (<see cref="BrowserReportCapability"/>).</summary>
public sealed record BrowserReport(string? Capability, IReadOnlyList<BrowserEvent?>? Events);

/// <summary>One thing that happened in the browser. <c>AgeMs</c>: how long ago it ended, by the
/// browser's clock, so the browser's and the server's clocks need not agree.</summary>
public sealed record BrowserEvent(string? Name, double? AgeMs, double? DurationMs, string? Outcome, Dictionary<string, JsonElement>? Attributes);

/// <summary>Diagnostic profile: browsers in a meeting report what only they see (connecting to
/// LiveKit, reconnections, why the meeting ended for them, devices, connection quality, media
/// round trip and loss, page errors), and the server records each report with its own telemetry:
/// a span in the trace of the participant's join, a log line and metrics. Nothing reaches an
/// exporter from the browser itself, so any OTLP receiver (or none) works.
/// <para>Only the <see cref="Catalog"/> is accepted: known events, outcomes and attributes, each
/// value from a fixed set or a numeric range. Anything else is dropped, so a browser cannot put
/// names, addresses, device labels or free text into the telemetry, and cannot widen its
/// vocabulary. Reports are size-bounded (the API's body limit, <see cref="MaxEvents"/>) and
/// rate-limited per client address, and need the participation's capability: without a valid one
/// nothing is recorded (403, problem type <c>urn:meety:diagnostics-refused</c>).</para>
/// <para>Spans made from reports are reconstructions, not the browser's own tracing: they carry
/// <c>meety.telemetry.origin = browser</c> and <c>meety.correlated</c> (whether the join's trace
/// was found; without it, an evicted or another instance's participation, the report's request
/// is their trace).</para></summary>
public static class BrowserDiagnostics
{
    public const string Route = "/diagnostics/browser";
    public const int MaxEvents = 50;
    public const int ReportsPerMinute = 60;
    public const string RefusedType = "urn:meety:diagnostics-refused";

    /// <summary>Events older than this (a tab asleep for a long time) are recorded as this old.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    /// <summary>An event without its own duration still needs one: a span of zero length would be
    /// ended "now" by the runtime instead of when it happened.</summary>
    private static readonly TimeSpan Instant = TimeSpan.FromMilliseconds(1);

    private static readonly string[] Devices = ["microphone", "camera", "screen"];

    internal static readonly IReadOnlyDictionary<string, EventSpec> Catalog = new Dictionary<string, EventSpec>(StringComparer.Ordinal)
    {
        ["session.connect"] = new(["ok", "failed", "cancelled"], new() { ["failure"] = Attribute.OneOf("full", "ended", "failed") }),
        ["session.reconnecting"] = new([], new() { ["scope"] = Attribute.OneOf("signal", "full") }),
        ["session.reconnected"] = new([], new() { ["scope"] = Attribute.OneOf("signal", "full") }),
        ["session.disconnected"] = new([], new()
        {
            ["reason"] = Attribute.OneOf("left", "ended", "full", "removed", "duplicate", "connection_lost", "failed"),
        }),
        ["connection.quality"] = new([], new() { ["quality"] = Attribute.OneOf("excellent", "good", "poor", "lost", "unknown") }),
        ["media.stats"] = new([], new()
        {
            ["rttMs"] = Attribute.Between(0, 60_000),
            ["jitterMs"] = Attribute.Between(0, 60_000),
            ["sendLossPercent"] = Attribute.Between(0, 100),
            ["receiveLossPercent"] = Attribute.Between(0, 100),
            ["path"] = Attribute.OneOf("publish", "subscribe"),
            ["candidate"] = Attribute.OneOf("host", "srflx", "prflx", "relay", "unknown"),
            ["transport"] = Attribute.OneOf("udp", "tcp", "unknown"),
            ["relay"] = Attribute.OneOf("udp", "tcp", "tls", "none"),
            ["limitation"] = Attribute.OneOf("none", "cpu", "bandwidth", "other"),
        }),
        ["device.start"] = new(["ok", "denied", "not_found", "in_use", "failed", "stale", "cancelled"], new() { ["device"] = Attribute.OneOf(Devices) }),
        ["device.stop"] = new([], new() { ["device"] = Attribute.OneOf(Devices) }),
        ["device.lost"] = new([], new() { ["device"] = Attribute.OneOf(Devices) }),
        ["camera.switch"] = new(["ok", "restored", "failed", "stale"], new()),
        ["microphone.switch"] = new(["ok", "restored", "failed", "stale"], new()),
        ["camera.background"] = new(["paused", "resumed", "failed"], new()),
        ["audio.playback"] = new(["blocked", "started"], new()),
        ["participants.changed"] = new([], new() { ["participants"] = Attribute.Between(0, 10_000) }),
        ["page.error"] = new([], new()
        {
            ["errorType"] = Attribute.OneOf("error", "type_error", "range_error", "reference_error", "syntax_error", "dom_exception", "rejection", "other"),
        }),
    };

    /// <summary>Outcomes that mean something went wrong: the span is marked as an error and the
    /// log line is a warning.</summary>
    private static readonly HashSet<string> FailedOutcomes = new(StringComparer.Ordinal) { "failed", "denied", "not_found", "in_use" };

    public static RouteGroupBuilder MapBrowserDiagnostics(this RouteGroupBuilder api)
    {
        api.MapPost(Route, ReceiveAsync).WithTags("Diagnostics").RequireRateLimiting(RateLimitPolicies.Diagnostics);
        return api;
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> ReceiveAsync(
        HttpContext context, BrowserReportCapability capabilities, SessionCorrelation correlation, MeetyMetrics metrics, TimeProvider time,
        ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        (BrowserReport? report, ProblemHttpResult? invalid) = await RequestBody.ReadRequiredAsync<BrowserReport>(context, cancellationToken).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        ILogger logger = loggers.CreateLogger(typeof(BrowserDiagnostics));
        if (capabilities.ParticipantOf(report!.Capability) is not { } participantId)
        {
            logger.BrowserReportRefused();
            return TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden, title: "Report not accepted",
                detail: "The report needs the capability of a current participation.", type: RefusedType);
        }

        DateTimeOffset received = time.GetUtcNow();
        ActivityContext? session = correlation.Participant(participantId);
        Activity? request = Activity.Current;
        foreach (BrowserEvent? reported in (report.Events ?? []).Take(MaxEvents))
        {
            if (reported is not null && Accept(reported) is { } accepted)
            {
                Record(accepted, received, session, request, metrics, logger);
            }
        }

        return TypedResults.NoContent();
    }

    /// <summary>The event as recorded, or null when its name is unknown. Unknown outcomes become
    /// <c>other</c>; unknown attributes and values out of range are dropped.</summary>
    internal static AcceptedEvent? Accept(BrowserEvent reported)
    {
        if (reported.Name is null || !Catalog.TryGetValue(reported.Name, out EventSpec? spec))
        {
            return null;
        }

        string outcome = spec.Outcomes.Count == 0 ? "observed" : reported.Outcome is { } given && spec.Outcomes.Contains(given) ? given : "other";
        SortedDictionary<string, object> attributes = new(StringComparer.Ordinal);
        foreach ((string key, JsonElement value) in reported.Attributes ?? [])
        {
            if (spec.Attributes.TryGetValue(key, out Attribute? attribute) && attribute.Accept(value) is { } accepted)
            {
                attributes[key] = accepted;
            }
        }

        return new AcceptedEvent(
            reported.Name,
            outcome,
            attributes,
            Clamp(reported.AgeMs, TimeSpan.Zero),
            Clamp(reported.DurationMs, Instant));
    }

    private static TimeSpan Clamp(double? milliseconds, TimeSpan floor) =>
        milliseconds is { } ms && double.IsFinite(ms) && ms > floor.TotalMilliseconds
            ? TimeSpan.FromMilliseconds(Math.Min(ms, MaxAge.TotalMilliseconds))
            : floor;

    private static void Record(AcceptedEvent accepted, DateTimeOffset received, ActivityContext? session, Activity? request, MeetyMetrics metrics, ILogger logger)
    {
        DateTimeOffset ended = received - accepted.Age;
        DateTimeOffset started = ended - accepted.Duration;
        bool failed = IsFailure(accepted);

        // Within the participant's join trace when known (Diagnostic profile), else within the report's request.
        // Media samples arrive every few seconds for the whole meeting: no span of their own (their
        // metrics and log say it all), but their log line still belongs to the join's trace.
        string name = "browser " + accepted.Name;
        using Activity? logContext = accepted.Name == "media.stats" && session is { } sampled ? LogContext(sampled) : null;
        using Activity? span = logContext is not null ? null : session is { } joined
            ? MeetyMetrics.Activities.StartActivity(name, ActivityKind.Internal, joined, links: request is null ? null : [new ActivityLink(request.Context)], startTime: started)
            : MeetyMetrics.Activities.StartActivity(name, ActivityKind.Internal, request?.Context ?? default, startTime: started);
        if (span is not null)
        {
            span.SetTag("meety.browser.event", accepted.Name).SetTag(RequestOutcome.OutcomeTag, accepted.Outcome)
                .SetTag(MeetyMetrics.OriginTag, "browser").SetTag("meety.correlated", session is not null);
            foreach ((string key, object value) in accepted.Attributes)
            {
                span.SetTag("meety.browser." + key, value);
            }

            if (failed)
            {
                span.SetStatus(ActivityStatusCode.Error);
            }

            span.SetEndTime(ended.UtcDateTime);
        }

        metrics.BrowserEvent(accepted.Name, accepted.Outcome);
        RecordMeasurements(accepted, metrics);
        if (logger.IsEnabled(LogLevelOf(accepted, failed)))
        {
            logger.BrowserReported(LogLevelOf(accepted, failed), accepted.Name, accepted.Outcome, Details(accepted), accepted.Age.TotalSeconds);
        }
    }

    /// <summary>An activity no listener sees (so never exported) that makes the join's trace the
    /// current one, for the log records written inside it.</summary>
    private static Activity LogContext(ActivityContext join)
    {
        Activity context = new("meety.browser.log");
        context.SetParentId(join.TraceId, join.SpanId, join.TraceFlags);
        return context.Start();
    }

    private static void RecordMeasurements(AcceptedEvent accepted, MeetyMetrics metrics)
    {
        switch (accepted.Name)
        {
            case "session.connect":
                metrics.BrowserConnected(accepted.Duration, accepted.Outcome);
                break;
            case "session.reconnected":
                metrics.BrowserReconnected(accepted.Duration, accepted.Text("scope") ?? "unknown");
                break;
            case "media.stats":
                if (accepted.Number("rttMs") is { } rtt)
                {
                    metrics.BrowserMediaRoundTrip(
                        TimeSpan.FromMilliseconds(rtt), accepted.Text("candidate") ?? "unknown", accepted.Text("transport") ?? "unknown", accepted.Text("path") ?? "unknown");
                }

                if (accepted.Number("jitterMs") is { } jitter)
                {
                    metrics.BrowserMediaJitter(TimeSpan.FromMilliseconds(jitter));
                }

                if (accepted.Number("sendLossPercent") is { } sendLoss)
                {
                    metrics.BrowserPacketLoss(sendLoss, sending: true);
                }

                if (accepted.Number("receiveLossPercent") is { } receiveLoss)
                {
                    metrics.BrowserPacketLoss(receiveLoss, sending: false);
                }

                break;
            default:
                break;
        }
    }

    private static bool IsFailure(AcceptedEvent accepted) =>
        FailedOutcomes.Contains(accepted.Outcome)
        || accepted.Name is "device.lost" or "page.error"
        || (accepted.Name == "session.disconnected" && accepted.Text("reason") is "connection_lost" or "failed")
        || (accepted.Name == "connection.quality" && accepted.Text("quality") == "lost");

    /// <summary>Media samples arrive every few seconds: Debug. Failures: Warning. The rest: Information.</summary>
    private static LogLevel LogLevelOf(AcceptedEvent accepted, bool failed) =>
        failed ? LogLevel.Warning : accepted.Name == "media.stats" ? LogLevel.Debug : LogLevel.Information;

    /// <summary>The accepted attributes as text; every value is from the catalog's sets or a number.</summary>
    private static string Details(AcceptedEvent accepted)
    {
        if (accepted.Attributes.Count == 0 && accepted.Duration <= Instant)
        {
            return string.Empty;
        }

        StringBuilder text = new(" (");
        foreach ((string key, object value) in accepted.Attributes)
        {
            text.Append(CultureInfo.InvariantCulture, $"{key} {value}, ");
        }

        if (accepted.Duration > Instant)
        {
            text.Append(CultureInfo.InvariantCulture, $"took {accepted.Duration.TotalMilliseconds:0} ms, ");
        }

        text.Length -= 2;
        return text.Append(')').ToString();
    }

    internal sealed record EventSpec(IReadOnlySet<string> Outcomes, Dictionary<string, Attribute> Attributes)
    {
        public EventSpec(string[] outcomes, Dictionary<string, Attribute> attributes)
            : this(new HashSet<string>(outcomes, StringComparer.Ordinal), attributes)
        {
        }
    }

    /// <summary>An attribute is either one of fixed words or a number in a range.</summary>
    internal sealed class Attribute
    {
        private HashSet<string>? _words;
        private (double Min, double Max)? _range;

        public static Attribute OneOf(params string[] words) => new() { _words = new HashSet<string>(words, StringComparer.Ordinal) };

        public static Attribute Between(double min, double max) => new() { _range = (min, max) };

        /// <summary>The value to record, or null when it is not acceptable.</summary>
        public object? Accept(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String when _words is not null && _words.Contains(value.GetString()!) => value.GetString(),
            JsonValueKind.Number when _range is { } range && value.TryGetDouble(out double number) && number >= range.Min && number <= range.Max
                => Math.Round(number, 1),
            _ => null,
        };
    }

    internal sealed record AcceptedEvent(string Name, string Outcome, SortedDictionary<string, object> Attributes, TimeSpan Age, TimeSpan Duration)
    {
        public string? Text(string key) => Attributes.TryGetValue(key, out object? value) ? value as string : null;

        public double? Number(string key) => Attributes.TryGetValue(key, out object? value) && value is double number ? number : null;
    }
}
