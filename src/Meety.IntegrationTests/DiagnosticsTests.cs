using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Meety.IntegrationTests;

/// <summary>What the server observes beyond requests: why each request ended, readiness changes,
/// LiveKit's room and participant events, and (Diagnostic profile) the browsers' reports, all in
/// the participant's join trace and none of it holding names, keys or free text.</summary>
[Collection(TelemetryRunsAlone.Name)]
public sealed class DiagnosticsTests
{
    private const string UnreachableEndpoint = "http://127.0.0.1:9";
    private const string Name = "Unmistakable Visitor Name";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RequestOutcome_SaysWhy_OnSpanLogAndMetric()
    {
        Telemetry telemetry = new();
        using MeetyFactory factory = telemetry.Attach(new MeetyFactory());
        factory.Overrides["Meety:Abuse:JoinPerMinute"] = "2";
        using HttpClient browser = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(browser);
        factory.Rooms.Participants = 3;
        factory.Rooms.MaxParticipants = 3;

        (await JoinAsync(browser, key)).Dispose(); // full
        (await JoinAsync(browser, InvitationKey.Create())).Dispose(); // not running
        (await JoinAsync(browser, key)).Dispose(); // over the per-minute budget
        telemetry.Flush(factory);
        await factory.DisposeAsync();

        Assert.Contains(telemetry.Spans, span => IsJoin(span) && Equals(span.GetTagItem("meety.outcome"), "conference_full") && Equals(span.GetTagItem("meety.meeting.kind"), "instant"));
        Assert.Contains(telemetry.Spans, span => IsJoin(span) && Equals(span.GetTagItem("meety.outcome"), "conference_not_found"));
        Assert.Contains(telemetry.Spans, span => IsJoin(span) && Equals(span.GetTagItem("meety.outcome"), "rate_limited"));
        Assert.Contains(factory.Logs.Records, record => record.StartsWith($"{RequestLogging.Category}|1005|POST /api/conferences/{{key}}/join answered 409 conference_full", StringComparison.Ordinal));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1105|Request refused by the join rate limit", StringComparison.Ordinal));
        Assert.Contains(telemetry.Metrics, metric => metric.Name == "meety.api.request.outcomes" && HasTag(metric, "meety.outcome", "conference_full"));
    }

    [Fact]
    public async Task Readiness_ChangesAreLoggedOnce()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        (await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct)).Dispose();
        factory.LiveKitStatus = HttpStatusCode.Unauthorized;
        for (int i = 0; i < 3; i++)
        {
            factory.Time.Advance(LiveKitHealthCheck.CacheFor);
            (await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct)).Dispose();
        }

        factory.LiveKitStatus = HttpStatusCode.OK;
        factory.Time.Advance(LiveKitHealthCheck.CacheFor);
        (await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct)).Dispose();

        string[] changes = [.. factory.Logs.Records.Where(record => record.Contains("|1404|", StringComparison.Ordinal) || record.Contains("|1405|", StringComparison.Ordinal))];
        Assert.Equal(3, changes.Length);
        Assert.Contains("LiveKit not ready: LiveKit rejected the credentials", changes[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task StandardProfile_TakesNoBrowserReports()
    {
        using MeetyFactory factory = new();
        using HttpClient browser = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(browser);

        using HttpResponseMessage joined = await JoinAsync(browser, key);
        using HttpResponseMessage reported = await ReportAsync(browser, "any", [new { name = "session.connect", outcome = "ok" }]);

        JsonElement join = await JsonAsync(joined);
        Assert.True(!join.TryGetProperty("diagnostics", out JsonElement capability) || capability.ValueKind == JsonValueKind.Null);
        Assert.Equal(HttpStatusCode.NotFound, reported.StatusCode);
    }

    [Fact]
    public async Task DiagnosticProfile_BrowserReportsJoinTheJoinTrace_AndHoldNothingFree()
    {
        Telemetry telemetry = new();
        using MeetyFactory factory = telemetry.Attach(new MeetyFactory());
        factory.Overrides["Meety:Observability:Profile"] = "Diagnostic";
        using HttpClient browser = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(browser);
        using HttpResponseMessage joined = await JoinAsync(browser, key);
        JsonElement join = await JsonAsync(joined);
        string participant = join.GetProperty("participantId").GetString()!;
        string capability = join.GetProperty("diagnostics").GetString()!;

        using HttpResponseMessage reported = await ReportAsync(browser, capability,
        [
            new { name = "session.connect", outcome = "ok", ageMs = 4000, durationMs = 350 },
            new { name = "media.stats", ageMs = 100, attributes = new Dictionary<string, object> { ["path"] = "publish", ["rttMs"] = 42.5, ["candidate"] = "relay", ["transport"] = "udp", ["sendLossPercent"] = 1.5 } },
            new { name = "device.start", outcome = "denied", attributes = new Dictionary<string, object> { ["device"] = Name } },
            new { name = "session.disconnected", attributes = new Dictionary<string, object> { ["reason"] = "connection_lost", ["note"] = Name } },
            new { name = Name, outcome = Name },
        ]);
        telemetry.Flush(factory);
        await factory.DisposeAsync();

        Assert.Equal(HttpStatusCode.NoContent, reported.StatusCode);
        Assert.DoesNotContain(participant, capability, StringComparison.Ordinal);
        Activity joinSpan = Assert.Single(telemetry.Spans, IsJoin);
        Activity connect = Assert.Single(telemetry.Spans, span => span.DisplayName == "browser session.connect");
        Assert.Equal(joinSpan.TraceId, connect.TraceId);
        Assert.Equal("browser", connect.GetTagItem(MeetyMetrics.OriginTag));
        Assert.Equal(true, connect.GetTagItem("meety.correlated"));
        Assert.Equal(joinSpan.SpanId, connect.ParentSpanId);
        Assert.InRange(connect.Duration, TimeSpan.FromMilliseconds(349), TimeSpan.FromMilliseconds(351));
        // Media samples: no span of their own, but their log line is in the join's trace.
        Assert.DoesNotContain(telemetry.Spans, span => span.DisplayName == "browser media.stats");
        LogRecord stats = Assert.Single(telemetry.Logs, log => log.FormattedMessage?.StartsWith("Browser media.stats", StringComparison.Ordinal) == true);
        Assert.Equal(joinSpan.TraceId, stats.TraceId);
        Assert.Contains("candidate relay", stats.FormattedMessage, StringComparison.Ordinal);
        Activity denied = Assert.Single(telemetry.Spans, span => span.DisplayName == "browser device.start");
        Assert.Equal(ActivityStatusCode.Error, denied.Status);
        Assert.Null(denied.GetTagItem("meety.browser.device"));
        Assert.Equal(3, telemetry.Spans.Count(span => span.DisplayName.StartsWith("browser ", StringComparison.Ordinal)));
        Assert.Contains(telemetry.Metrics, metric => metric.Name == "meety.browser.media.round_trip" && HasTag(metric, "meety.ice.candidate", "relay") && HasTag(metric, "meety.media.path", "publish"));
        Assert.Contains(telemetry.Metrics, metric => metric.Name == "meety.browser.connect.duration");
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1500|Browser session.disconnected observed (reason connection_lost)", StringComparison.Ordinal));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1313|Join (instant meeting)", StringComparison.Ordinal));

        string exported = telemetry.Describe() + string.Join('\n', factory.Logs.Records);
        Assert.DoesNotContain(Name, exported, StringComparison.Ordinal);
        Assert.DoesNotContain(participant, exported, StringComparison.Ordinal);
        Assert.DoesNotContain(capability, exported, StringComparison.Ordinal);
        Assert.DoesNotContain(key, exported, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiagnosticProfile_ReportWithoutValidCapability_IsRefused_AndRecordsNothing()
    {
        Telemetry telemetry = new();
        using MeetyFactory factory = telemetry.Attach(new MeetyFactory());
        factory.Overrides["Meety:Observability:Profile"] = "Diagnostic";
        using HttpClient browser = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(browser);
        using HttpResponseMessage joined = await JoinAsync(browser, key);
        JsonElement join = await JsonAsync(joined);
        string participant = join.GetProperty("participantId").GetString()!;
        string capability = join.GetProperty("diagnostics").GetString()!;
        object[] events = [new { name = "session.disconnected", attributes = new Dictionary<string, object> { ["reason"] = "connection_lost" } }];

        // The participant id alone (what a report named before), a forged and an expired capability.
        using HttpResponseMessage byId = await ReportAsync(browser, participant, events);
        using HttpResponseMessage forged = await ReportAsync(browser, capability[..^4] + "AAAA", events);
        factory.Time.Advance(BrowserReportCapability.Lifetime);
        using HttpResponseMessage expired = await ReportAsync(browser, capability, events);
        telemetry.Flush(factory);
        await factory.DisposeAsync();

        foreach (HttpResponseMessage refused in (HttpResponseMessage[])[byId, forged, expired])
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains(BrowserDiagnostics.RefusedType, await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(telemetry.Spans, span => span.DisplayName.StartsWith("browser ", StringComparison.Ordinal));
        Assert.DoesNotContain(factory.Logs.Records, record => record.Contains("|1500|", StringComparison.Ordinal));
        Assert.Equal(3, factory.Logs.Records.Count(record => record.Contains("|1501|Browser report refused", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task LiveKitWebhooks_Off_PathAnswers404()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await PostWebhookAsync(client, """{"event":"room_started"}""", MeetyFactory.LiveKitApiSecret);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task LiveKitWebhooks_SignedEvents_TellTheParticipationsStory()
    {
        Telemetry telemetry = new();
        using MeetyFactory factory = telemetry.Attach(new MeetyFactory());
        factory.Overrides["Meety:Observability:Profile"] = "Diagnostic";
        factory.Overrides["Meety:Observability:LiveKitWebhooks"] = "true";
        using HttpClient browser = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(browser);
        using HttpResponseMessage joined = await JoinAsync(browser, key);
        string participant = (await JsonAsync(joined)).GetProperty("participantId").GetString()!;
        string room = RoomName.For(key);
        long now = factory.Time.GetUtcNow().ToUnixTimeSeconds();
        using HttpClient livekit = factory.CreateClient();

        using HttpResponseMessage joinedEvent = await PostWebhookAsync(livekit, $$"""
            {"event":"participant_joined","room":{"sid":"RM_1","name":"{{room}}","numParticipants":1,"turnPassword":"turn-secret-value"},
             "participant":{"sid":"PA_1","identity":"{{participant}}","name":"{{Name}}","joinedAt":"{{now - 90}}"},"id":"EV_1","createdAt":"{{now - 90}}"}
            """, MeetyFactory.LiveKitApiSecret);
        // LiveKit retries a delivery whose answer it missed: the same event id again.
        using HttpResponseMessage repeated = await PostWebhookAsync(livekit, $$"""
            {"event":"participant_joined","room":{"name":"{{room}}"},"participant":{"identity":"{{participant}}","joinedAt":"{{now - 90}}"},"id":"EV_1","createdAt":"{{now - 90}}"}
            """, MeetyFactory.LiveKitApiSecret);
        using HttpResponseMessage leftEvent = await PostWebhookAsync(livekit, $$"""
            {"event":"participant_left","room":{"name":"{{room}}"},
             "participant":{"identity":"{{participant}}","name":"{{Name}}","joinedAt":"{{now - 90}}","disconnectReason":"CLIENT_INITIATED"},"id":"EV_2","createdAt":"{{now}}"}
            """, MeetyFactory.LiveKitApiSecret);
        // Another participant whose join time LiveKit did not send: unknown, not a 0 s stay.
        using HttpResponseMessage leftUnknown = await PostWebhookAsync(livekit, $$"""
            {"event":"participant_left","room":{"name":"{{room}}"},"participant":{"identity":"other","disconnectReason":"DUPLICATE_IDENTITY"},"id":"EV_3","createdAt":"{{now}}"}
            """, MeetyFactory.LiveKitApiSecret);
        using HttpResponseMessage unexpiring = await PostWebhookAsync(livekit, """{"event":"room_finished"}""", MeetyFactory.LiveKitApiSecret, withExpiry: false);
        using HttpResponseMessage oversized = await PostWebhookAsync(livekit, $$"""{"event":"room_finished","pad":"{{new string('x', LiveKitWebhook.MaxBodyBytes)}}"}""", MeetyFactory.LiveKitApiSecret);
        using HttpResponseMessage finished = await PostWebhookAsync(livekit, $$"""
            {"event":"room_finished","room":{"name":"{{room}}","creationTime":"{{now - 300}}"},"createdAt":"{{now}}"}
            """, MeetyFactory.LiveKitApiSecret);
        using HttpResponseMessage forged = await PostWebhookAsync(livekit, """{"event":"room_finished"}""", "another-secret-0123456789-0123456789-01");
        telemetry.Flush(factory);
        await factory.DisposeAsync();

        Assert.Equal(HttpStatusCode.OK, joinedEvent.StatusCode);
        Assert.Equal(HttpStatusCode.OK, leftEvent.StatusCode);
        Assert.Equal(HttpStatusCode.OK, finished.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(HttpStatusCode.OK, leftUnknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unexpiring.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);

        Activity joinSpan = Assert.Single(telemetry.Spans, IsJoin);
        Activity left = Assert.Single(telemetry.Spans, span => span.DisplayName == "livekit participant_left" && Equals(span.GetTagItem("meety.correlated"), true));
        Assert.Equal(joinSpan.TraceId, left.TraceId);
        Assert.Equal("client_initiated", left.GetTagItem("meety.disconnect.reason"));
        Assert.Equal("livekit_webhook", left.GetTagItem(MeetyMetrics.OriginTag));
        // At LiveKit's event time, not at the delivery; the join event once despite the retry.
        Activity joinedSpan = Assert.Single(telemetry.Spans, span => span.DisplayName == "livekit participant_joined");
        Assert.Equal(factory.Time.GetUtcNow().AddSeconds(-90).ToUnixTimeSeconds(), new DateTimeOffset(joinedSpan.StartTimeUtc).ToUnixTimeSeconds());
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1413|LiveKit sent the participant_joined event again", StringComparison.Ordinal));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1414|Participant left: duplicate_identity (instant meeting; LiveKit sent no join time)", StringComparison.Ordinal));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1412|LiveKit webhook refused: no expiry", StringComparison.Ordinal));
        Assert.Equal(1, telemetry.Metrics.Last(metric => metric.Name == "meety.participant.duration").MetricPoints.Sum(point => point.GetHistogramCount()));
        Activity roomCreation = Assert.Single(telemetry.Spans, span => span.OperationName == "meety.room.create");
        Assert.Equal(roomCreation.TraceId, Assert.Single(telemetry.Spans, span => span.DisplayName == "livekit room_finished").TraceId);
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1409|Participant left after 90 s: client_initiated (instant meeting)", StringComparison.Ordinal));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1407|LiveKit closed a room after 300 s (instant meeting)", StringComparison.Ordinal));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1412|LiveKit webhook refused: wrong signature", StringComparison.Ordinal));
        Assert.Contains(telemetry.Metrics, metric => metric.Name == "meety.participant.duration" && HasTag(metric, "meety.disconnect.reason", "client_initiated"));
        Assert.Contains(telemetry.Metrics, metric => metric.Name == "meety.livekit.events" && HasTag(metric, "meety.livekit.event", "room_finished"));

        string exported = telemetry.Describe() + string.Join('\n', factory.Logs.Records);
        foreach (string value in (string[])[Name, participant, room, key, "turn-secret-value"])
        {
            Assert.DoesNotContain(value, exported, StringComparison.Ordinal);
        }
    }

    private static bool IsJoin(Activity span) =>
        span.Kind == ActivityKind.Server && Equals(span.GetTagItem("http.route"), "/api/conferences/{key}/join");

    private static async Task<HttpClient> NamedClientAsync(MeetyFactory factory)
    {
        HttpClient client = factory.CreateBrowserClient();
        using HttpResponseMessage response = await client.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = Name }, Ct);
        response.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<string> CreatedKeyAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct);
        return (await JsonAsync(response)).GetProperty("key").GetString()!;
    }

    private static Task<HttpResponseMessage> JoinAsync(HttpClient client, string key) =>
        client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);

    private static Task<HttpResponseMessage> ReportAsync(HttpClient client, string capability, object[] events) =>
        client.PostAsJsonAsync(new Uri("/api/diagnostics/browser", UriKind.Relative), new { capability, events }, Ct);

    /// <summary>As LiveKit signs it: HS256 with the API secret, issued by the key, the body's SHA-256 as a claim.</summary>
    internal static async Task<HttpResponseMessage> PostWebhookAsync(HttpClient client, string body, string secret, bool withExpiry = true)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string header = Base64Url("""{"alg":"HS256","typ":"JWT"}"""u8);
        Dictionary<string, object> claims = new()
        {
            ["iss"] = "test-key",
            ["nbf"] = now,
            ["sha256"] = Convert.ToBase64String(SHA256.HashData(bytes)),
        };
        if (withExpiry)
        {
            claims["exp"] = now + 300;
        }

        string payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        string signature = Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes($"{header}.{payload}")));
        using HttpRequestMessage request = new(HttpMethod.Post, LiveKitWebhook.Path) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/webhook+json");
        request.Headers.TryAddWithoutValidation("Authorization", $"{header}.{payload}.{signature}");
        return await client.SendAsync(request, Ct);
    }

    private static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}: {response.StatusCode}");
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.Clone();
    }

    private static bool HasTag(MetricSnapshot metric, string key, object value) =>
        metric.MetricPoints.Any(point =>
        {
            foreach (KeyValuePair<string, object?> tag in point.Tags)
            {
                if (tag.Key == key && Equals(tag.Value, value))
                {
                    return true;
                }
            }

            return false;
        });

    /// <summary>In-memory exporters for the three signals.</summary>
    private sealed class Telemetry
    {
        private readonly List<MetricSnapshot> exportedMetrics = [];

        public List<Activity> Spans { get; } = [];

        /// <summary>Metrics as collected by <see cref="Flush"/>, before the host stops: the
        /// provider's export at shutdown can land after the host is disposed.</summary>
        public List<MetricSnapshot> Metrics { get; private set; } = [];

        public List<LogRecord> Logs { get; } = [];

        public MeetyFactory Attach(MeetyFactory factory)
        {
            factory.Overrides["OTEL_EXPORTER_OTLP_ENDPOINT"] = UnreachableEndpoint;
            factory.ExtraServices = services =>
            {
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(Spans));
                services.ConfigureOpenTelemetryMeterProvider(meters => meters.AddInMemoryExporter(exportedMetrics, TelemetryTests.OnDemandOnly));
                services.AddLogging(logging => logging.AddOpenTelemetry(options => options.AddInMemoryExporter(Logs)));
            };
            return factory;
        }

        public void Flush(MeetyFactory factory)
        {
            factory.Services.GetRequiredService<MeterProvider>().ForceFlush();
            Metrics = [.. exportedMetrics];
        }

        public string Describe()
        {
            StringBuilder text = new();
            foreach (Activity span in Spans)
            {
                text.Append(span.DisplayName).AppendLine();
                foreach (KeyValuePair<string, object?> tag in span.TagObjects)
                {
                    text.Append(tag.Key).Append('=').Append(tag.Value).AppendLine();
                }
            }

            foreach (MetricSnapshot metric in Metrics)
            {
                foreach (MetricPoint point in metric.MetricPoints)
                {
                    foreach (KeyValuePair<string, object?> tag in point.Tags)
                    {
                        text.Append(metric.Name).Append(' ').Append(tag.Key).Append('=').Append(tag.Value).AppendLine();
                    }
                }
            }

            foreach (LogRecord log in Logs)
            {
                text.Append(log.FormattedMessage).AppendLine();
                foreach (KeyValuePair<string, object?> attribute in log.Attributes ?? [])
                {
                    text.Append(attribute.Key).Append('=').Append(attribute.Value).AppendLine();
                }
            }

            return text.ToString();
        }
    }
}
