using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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
        List<MetricSnapshot> metrics = [];
        List<LogRecord> logs = [];
        using MeetyFactory factory = ScheduledMeetingTests.Factory();
        factory.Overrides["Meety:Integration:ApiKeys:0"] = IntegrationApiTests.Key;
        factory.Overrides["OTEL_EXPORTER_OTLP_ENDPOINT"] = UnreachableEndpoint;
        // As in Development: ASP.NET Core logs each request with its path at this level.
        factory.Overrides["Logging:LogLevel:Microsoft.AspNetCore"] = "Information";
        factory.ExtraServices = services =>
        {
            services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans));
            services.ConfigureOpenTelemetryMeterProvider(meters => meters.AddInMemoryExporter(metrics));
            services.AddLogging(logging => logging.AddOpenTelemetry(options => options.AddInMemoryExporter(logs)));
        };

        Sensitive sensitive = await RunEveryFlowAsync(factory);

        // Metrics are collected on demand; stopping the host then waits for requests still
        // finishing (a server span ends after its response) and flushes spans and logs, so nothing
        // is added while the lists are read.
        factory.Services.GetRequiredService<MeterProvider>().ForceFlush();
        await factory.DisposeAsync();

        string exported = Describe(spans, metrics, logs);

        // Useful: route templates, Meety's own metrics and spans, the log catalog.
        Assert.Contains(spans, span => span.Kind == ActivityKind.Server && Equals(span.GetTagItem("http.route"), "/api/conferences/{key}/join"));
        Assert.Contains(spans, span => span.OperationName == "meety.room.create" && Equals(span.GetTagItem("meety.outcome"), "created"));
        Assert.Contains(metrics, metric => metric.Name == "http.server.request.duration");
        Assert.Contains(metrics, metric => metric.Name == "meety.room.creations");
        Assert.Contains(metrics, metric => metric.Name == "dotnet.process.memory.working_set");
        Assert.Contains("Conference created", exported, StringComparison.Ordinal);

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

        using HttpClient wrongKey = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        wrongKey.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "Wrong" + IntegrationApiTests.Key);
        (await wrongKey.PostAsync(new Uri("/integration/v1/meetings", UriKind.Relative), null, Ct)).Dispose();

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
