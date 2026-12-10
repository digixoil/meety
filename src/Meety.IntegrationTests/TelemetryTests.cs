using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Meety.Server.Diagnostics;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Meety.IntegrationTests;

/// <summary>Telemetry export: off without an endpoint; with one, what an exporter receives is
/// useful and holds no names, keys, links, launch options, tokens, cookies or secrets.</summary>
[Collection(TelemetryRunsAlone.Name)]
public sealed class TelemetryTests
{
    /// <summary>Nothing listens there: the OTLP exporter fails in the background.</summary>
    private const string UnreachableEndpoint = "http://127.0.0.1:9";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NoEndpoint_NoTelemetryPipeline()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/api/features", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(factory.Services.GetService<TracerProvider>());
        Assert.Null(factory.Services.GetService<MeterProvider>());
    }

    [Fact]
    public async Task SdkDisabled_WinsOverAnEndpoint()
    {
        using MeetyFactory factory = new();
        factory.Overrides["OTEL_EXPORTER_OTLP_ENDPOINT"] = UnreachableEndpoint;
        factory.Overrides["OTEL_SDK_DISABLED"] = "true";
        using HttpClient client = factory.CreateBrowserClient();

        (await client.GetAsync(new Uri("/api/features", UriKind.Relative), Ct)).Dispose();

        Assert.Null(factory.Services.GetService<TracerProvider>());
    }

    [Fact]
    public async Task ExportedTelemetry_IsUseful_AndHoldsNothingSensitive()
    {
        List<Activity> spans = [];
        List<MetricSnapshot> exportedMetrics = [];
        List<LogRecord> logs = [];
        using MeetyFactory factory = ScheduledMeetingTests.Factory();
        factory.Overrides["Meety:Integration:ApiKeys:0"] = IntegrationApiTests.Key;
        factory.Overrides["OTEL_EXPORTER_OTLP_ENDPOINT"] = UnreachableEndpoint;
        // As in Development: ASP.NET Core logs each request with its path at this level.
        factory.Overrides["Logging:LogLevel:Microsoft.AspNetCore"] = "Information";
        factory.ExtraServices = services =>
        {
            services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans));
            services.ConfigureOpenTelemetryMeterProvider(meters => meters.AddInMemoryExporter(exportedMetrics, OnDemandOnly));
            services.AddLogging(logging => logging.AddOpenTelemetry(options => options.AddInMemoryExporter(logs)));
        };

        Sensitive sensitive = await RunEveryFlowAsync(factory);
        Dictionary<string, object> resource = factory.Services.GetRequiredService<TracerProvider>().GetResource().Attributes
            .ToDictionary(attribute => attribute.Key, attribute => attribute.Value);

        // Metrics are read as collected now, on demand: the meter provider exports once more when it
        // shuts down, and that export can land after the host is disposed, while the list is read.
        // Stopping the host waits for requests still finishing (a server span ends after its
        // response) and flushes spans and logs, so nothing is added to those afterwards.
        factory.Services.GetRequiredService<MeterProvider>().ForceFlush();
        List<MetricSnapshot> metrics = [.. exportedMetrics];
        await factory.DisposeAsync();

        string exported = Describe(spans, metrics, logs);

        // Useful: route templates, Meety's own metrics and spans, the log catalog.
        Assert.Contains(spans, span => span.Kind == ActivityKind.Server && Equals(span.GetTagItem("http.route"), "/api/conferences/{key}/join"));
        Assert.Contains(spans, span => span.OperationName == "meety.room.create" && Equals(span.GetTagItem("meety.outcome"), "created"));
        Assert.Contains(metrics, metric => metric.Name == "http.server.request.duration");
        Assert.Contains(metrics, metric => metric.Name == "meety.room.creations");
        Assert.Contains(metrics, metric => metric.Name == "dotnet.process.memory.working_set");
        Assert.Contains("Conference created", exported, StringComparison.Ordinal);
        Assert.Contains("POST /api/conferences/{key}/join answered 200", exported, StringComparison.Ordinal);
        Assert.Contains(metrics, metric => metric.Name == "meety.conference.joins" && HasTag(metric, "meety.meeting.kind", "instant"));
        Assert.Contains(metrics, metric => metric.Name == "meety.scheduled_meetings.planned" && HasTag(metric, "meety.source", "integration"));
        Assert.True(resource.ContainsKey("deployment.environment.name"), "resource without the environment");

        // Probes stay out of traces and request logs (they still count in the HTTP metrics).
        Assert.DoesNotContain(spans, span => span.Kind == ActivityKind.Server && span.GetTagItem("http.route") is string route && route.StartsWith("/health", StringComparison.Ordinal));
        Assert.DoesNotContain("/health", string.Join('\n', logs.Select(log => log.FormattedMessage)), StringComparison.Ordinal);

        // Request spans keep only the allowed attributes (no user agent, no address).
        Assert.All(
            spans.Where(span => span.Kind == ActivityKind.Server).SelectMany(span => span.TagObjects),
            tag => Assert.Contains(tag.Key, Telemetry.ServerSpanAttributes));

        // A visitor's trace context is not adopted, and its baggage goes nowhere.
        Assert.DoesNotContain(spans, span => span.TraceId.ToHexString() == Sensitive.ForeignTraceId);

        foreach ((string what, string value) in sensitive.All)
        {
            Assert.False(exported.Contains(value, StringComparison.Ordinal), $"exported telemetry contains the {what}");
        }
    }

    /// <summary>The Aspire dashboard links telemetry to its resource by service.instance.id, which it
    /// passes in OTEL_RESOURCE_ATTRIBUTES; a generated id would make the server's traces a separate,
    /// unlinked source.</summary>
    [Theory]
    [InlineData("service.instance.id=server-abc123,deployment.environment.name=Development", "server-abc123")]
    [InlineData(null, null)]
    public async Task ResourceIdentity_KeepsTheGivenInstanceId(string? resourceAttributes, string? expectedInstance)
    {
        using MeetyFactory factory = new();
        factory.Overrides["OTEL_EXPORTER_OTLP_ENDPOINT"] = UnreachableEndpoint;
        factory.Overrides["OTEL_SERVICE_NAME"] = "server";
        if (resourceAttributes is not null)
        {
            factory.Overrides["OTEL_RESOURCE_ATTRIBUTES"] = resourceAttributes;
        }

        using HttpClient client = factory.CreateBrowserClient();
        (await client.GetAsync(new Uri("/api/features", UriKind.Relative), Ct)).Dispose();
        Dictionary<string, object> resource = factory.Services.GetRequiredService<TracerProvider>().GetResource().Attributes
            .ToDictionary(attribute => attribute.Key, attribute => attribute.Value);

        Assert.Equal("server", resource["service.name"]);
        Assert.Equal(expectedInstance ?? Environment.MachineName, resource["service.instance.id"]);
    }

    [Fact]
    public async Task Logs_NameRoutesNotPaths_AtDevelopmentLevels()
    {
        using MeetyFactory factory = ScheduledMeetingTests.Factory();
        factory.Overrides["Meety:Integration:ApiKeys:0"] = IntegrationApiTests.Key;
        // appsettings.Development.json: ASP.NET Core would log each request with its path.
        factory.Overrides["Logging:LogLevel:Default"] = "Information";
        factory.Overrides["Logging:LogLevel:Microsoft.AspNetCore"] = "Information";

        Sensitive sensitive = await RunEveryFlowAsync(factory);
        await factory.DisposeAsync();
        string[] records = [.. factory.Logs.Records];

        // One completion line per request to the server's endpoints, by route template.
        Assert.Contains(records, record => record.StartsWith($"{RequestLogging.Category}|1005|POST /api/conferences/{{key}}/join answered 200 ok", StringComparison.Ordinal));
        Assert.Contains(records, record => record.StartsWith($"{RequestLogging.Category}|1005|POST /integration/v1/meetings answered 401 api_key_invalid", StringComparison.Ordinal));
        Assert.DoesNotContain(records, record => record.StartsWith("Microsoft.AspNetCore.Hosting.Diagnostics|", StringComparison.Ordinal));
        Assert.DoesNotContain(records, record => record.Contains("/health", StringComparison.Ordinal));

        string all = string.Join('\n', records);
        foreach ((string what, string value) in sensitive.All)
        {
            Assert.False(all.Contains(value, StringComparison.Ordinal), $"a log record contains the {what}");
        }
    }

    /// <summary>Ignoring a visitor's trace context must not stop Meety's own: the calls to LiveKit
    /// (real client, real sockets) carry Meety's trace, never the visitor's, and no baggage.</summary>
    [Fact]
    public async Task OutgoingCalls_CarryMeetysTrace_NotTheVisitors()
    {
        List<Activity> spans = [];
        using TcpListener livekit = new(IPAddress.Loopback, 0);
        livekit.Start();
        Task<string> received = ReadOneRequestAsync(livekit);
        using MeetyFactory factory = new() { RealRoomClient = true };
        factory.Overrides["Meety:LiveKit:ApiUrl"] = $"http://127.0.0.1:{((IPEndPoint)livekit.LocalEndpoint).Port}";
        factory.Overrides["Meety:Abuse:MaxActiveRooms"] = "0";
        factory.Overrides["OTEL_EXPORTER_OTLP_ENDPOINT"] = UnreachableEndpoint;
        factory.ExtraServices = services => services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans));
        using HttpClient browser = factory.CreateBrowserClient();
        (await browser.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Alice" }, Ct)).EnsureSuccessStatusCode();

        using HttpRequestMessage create = new(HttpMethod.Post, "/api/conferences");
        create.Headers.Add("traceparent", $"00-{Sensitive.ForeignTraceId}-0123456789abcdef-01");
        create.Headers.Add("baggage", $"visitor={Sensitive.ForeignBaggage}");
        (await browser.SendAsync(create, Ct)).Dispose();
        string request = await received.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await factory.DisposeAsync();

        string traceparent = request.Split("\r\n").Single(line => line.StartsWith("traceparent:", StringComparison.OrdinalIgnoreCase))["traceparent:".Length..].Trim();
        string traceId = traceparent.Split('-')[1];
        Assert.NotEqual(Sensitive.ForeignTraceId, traceId);
        Assert.Contains(spans, span => span.OperationName == "meety.room.create" && span.TraceId.ToHexString() == traceId);
        Assert.DoesNotContain(Sensitive.ForeignBaggage, request, StringComparison.Ordinal);
        Assert.DoesNotContain("baggage:", request, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The headers of the first request, answered with an empty JSON object.</summary>
    private static async Task<string> ReadOneRequestAsync(TcpListener listener)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync(Ct);
        NetworkStream stream = client.GetStream();
        byte[] buffer = new byte[16384];
        StringBuilder text = new();
        while (!text.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            int read = await stream.ReadAsync(buffer, Ct);
            if (read == 0)
            {
                break;
            }

            text.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8.ToArray(), Ct);
        return text.ToString();
    }

    private static bool HasTag(MetricSnapshot metric, string key, object value)
    {
        foreach (MetricPoint point in metric.MetricPoints)
        {
            foreach (KeyValuePair<string, object?> tag in point.Tags)
            {
                if (tag.Key == key && Equals(tag.Value, value))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Browser and integration flows that put every kind of sensitive value into a path, a
    /// query, a header, a cookie or a body.</summary>
    private static async Task<Sensitive> RunEveryFlowAsync(MeetyFactory factory)
    {
        const string name = "Unmistakable Visitor Name";
        using HttpClient browser = factory.CreateBrowserClient();
        browser.DefaultRequestHeaders.UserAgent.ParseAdd(Sensitive.UserAgent);
        using HttpResponseMessage identity = await browser.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = name }, Ct);
        string cookie = identity.Headers.GetValues("Set-Cookie").Single().Split(';')[0].Split('=', 2)[1];

        using HttpResponseMessage created = await browser.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct);
        string key = (await JsonAsync(created)).GetProperty("key").GetString()!;
        (await browser.GetAsync(new Uri($"/api/conferences/{key}", UriKind.Relative), Ct)).Dispose();
        (await browser.GetAsync(new Uri($"/conference/{key}", UriKind.Relative), Ct)).Dispose();
        (await browser.GetAsync(new Uri($"/api/conferences/{key}/unknown", UriKind.Relative), Ct)).Dispose();

        using HttpRequestMessage joinRequest = new(HttpMethod.Post, $"/api/conferences/{key}/join");
        joinRequest.Headers.Add("traceparent", $"00-{Sensitive.ForeignTraceId}-0123456789abcdef-01");
        joinRequest.Headers.Add("baggage", $"visitor={Sensitive.ForeignBaggage}");
        using HttpResponseMessage joined = await browser.SendAsync(joinRequest, Ct);
        string token = (await JsonAsync(joined)).GetProperty("accessToken").GetString()!;

        using HttpClient caller = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        caller.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", IntegrationApiTests.Key);
        using HttpResponseMessage started = await caller.PostAsJsonAsync(new Uri("/integration/v1/meetings", UriKind.Relative), new { camera = true, joinDirectly = true }, Ct);
        string startedUrl = (await JsonAsync(started)).GetProperty("url").GetString()!;
        string launch = Uri.UnescapeDataString(new Uri(startedUrl).Query["?launch=".Length..]);
        string startedKey = new Uri(startedUrl).AbsolutePath.Split('/')[^1];
        (await browser.GetAsync(new Uri($"/api/conferences/{startedKey}?launch={Uri.EscapeDataString(launch)}", UriKind.Relative), Ct)).Dispose();

        DateTimeOffset now = factory.Time.GetUtcNow();
        using HttpResponseMessage scheduled = await caller.PostAsJsonAsync(new Uri("/integration/v1/scheduled-meetings", UriKind.Relative), new
        {
            startsAt = now.AddMinutes(1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            endsAt = now.AddHours(1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
        }, Ct);
        string scheduledKey = (await JsonAsync(scheduled)).GetProperty("key").GetString()!;
        (await browser.GetAsync(new Uri($"/api/conferences/{scheduledKey}", UriKind.Relative), Ct)).Dispose();
        foreach (string asked in (string[])[startedKey, scheduledKey, scheduledKey[..40]])
        {
            (await caller.GetAsync(new Uri($"/integration/v1/meetings/{asked}", UriKind.Relative), Ct)).Dispose();
        }

        using HttpClient wrongKey = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        wrongKey.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "Wrong" + IntegrationApiTests.Key);
        (await wrongKey.PostAsync(new Uri("/integration/v1/meetings", UriKind.Relative), null, Ct)).Dispose();

        (await browser.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct)).Dispose();
        (await browser.GetAsync(new Uri("/health/live", UriKind.Relative), Ct)).Dispose();

        factory.Rooms.Unavailable = true;
        (await browser.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct)).Dispose();

        return new Sensitive(name, key, cookie, token, launch, startedKey, scheduledKey);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}: {response.StatusCode}");
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.Clone();
    }

    /// <summary>Everything an exporter would send, as text.</summary>
    /// <summary>Metrics are exported only when asked (<c>ForceFlush</c>) and at shutdown, never
    /// on a timer, so a test reads a complete collection.</summary>
    internal static void OnDemandOnly(MetricReaderOptions reader) =>
        reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = Timeout.Infinite;

    private static string Describe(List<Activity> spans, List<MetricSnapshot> metrics, List<LogRecord> logs)
    {
        StringBuilder text = new();
        foreach (Activity span in spans)
        {
            text.Append(span.DisplayName).Append(' ').Append(span.OperationName).Append(' ').Append(span.StatusDescription).AppendLine();
            foreach (KeyValuePair<string, object?> tag in span.TagObjects)
            {
                text.Append(tag.Key).Append('=').Append(tag.Value).AppendLine();
            }

            foreach (ActivityEvent spanEvent in span.Events)
            {
                text.Append(spanEvent.Name).AppendLine();
                foreach (KeyValuePair<string, object?> tag in spanEvent.Tags)
                {
                    text.Append(tag.Key).Append('=').Append(tag.Value).AppendLine();
                }
            }

            foreach (KeyValuePair<string, string?> item in span.Baggage)
            {
                text.Append(item.Key).Append('=').Append(item.Value).AppendLine();
            }
        }

        foreach (MetricSnapshot metric in metrics)
        {
            text.Append(metric.Name).AppendLine();
            foreach (MetricPoint point in metric.MetricPoints)
            {
                foreach (KeyValuePair<string, object?> tag in point.Tags)
                {
                    text.Append(tag.Key).Append('=').Append(tag.Value).AppendLine();
                }
            }
        }

        foreach (LogRecord log in logs)
        {
            text.Append(log.CategoryName).Append(' ').Append(log.FormattedMessage).Append(' ').Append(log.Body).Append(' ').Append(log.Exception).AppendLine();
            foreach (KeyValuePair<string, object?> attribute in log.Attributes ?? [])
            {
                text.Append(attribute.Key).Append('=').Append(attribute.Value).AppendLine();
            }
        }

        return text.ToString();
    }

    private sealed record Sensitive(string Name, string Key, string Cookie, string Token, string Launch, string StartedKey, string ScheduledKey)
    {
        public const string ForeignTraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
        public const string ForeignBaggage = "visitor-supplied-baggage-value";
        public const string UserAgent = "UnmistakableBrowser/42.0";

        public IEnumerable<(string What, string Value)> All =>
        [
            ("display name", Name), ("invitation key", Key), ("identity cookie", Cookie), ("access token", Token),
            ("token signature", Token.Split('.')[2]), ("launch options", Launch), ("integration meeting key", StartedKey),
            ("scheduled link", ScheduledKey), ("integration API key", IntegrationApiTests.Key), ("signing secret", ScheduledMeetingTests.Secret),
            ("LiveKit secret", MeetyFactory.LiveKitApiSecret), ("visitor's baggage", ForeignBaggage), ("user agent", UserAgent),
        ];
    }
}
