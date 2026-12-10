using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Meety.IntegrationTests;

/// <summary>Logs never contain display names, invitation keys, tokens, cookies or secrets.</summary>
public sealed class LogSafetyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FullFlowIncludingFailures_LogsNoSensitiveValues()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();
        const string name = "Unmistakable Visitor Name";

        using HttpResponseMessage put = await client.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = name }, Ct);
        string cookie = put.Headers.GetValues("Set-Cookie").Single().Split(';')[0].Split('=', 2)[1];
        using HttpResponseMessage created = await client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct);
        using JsonDocument conference = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        string key = conference.RootElement.GetProperty("key").GetString()!;
        using HttpResponseMessage joined = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        using JsonDocument join = JsonDocument.Parse(await joined.Content.ReadAsStringAsync(Ct));
        string token = join.RootElement.GetProperty("accessToken").GetString()!;

        // Failure paths log too: rejected origin, tampered cookie, LiveKit down.
        using HttpClient foreign = factory.CreateBrowserClient("https://evil.example");
        (await foreign.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct)).Dispose();
        using HttpRequestMessage tampered = new(HttpMethod.Get, "/api/identity");
        tampered.Headers.Add("Cookie", "meety.identity=tampered-" + key);
        (await client.SendAsync(tampered, Ct)).Dispose();
        factory.Rooms.Unavailable = true;
        (await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct)).Dispose();

        string all = string.Join('\n', factory.Logs.Records);
        Assert.NotEmpty(factory.Logs.Records);
        Assert.Contains("Join token issued", all, StringComparison.Ordinal);
        foreach (string secret in (string[])[name, key, token, token.Split('.')[2], cookie, MeetyFactory.LiveKitApiSecret])
        {
            Assert.DoesNotContain(secret, all, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ScheduledAndIntegrationFlows_LogNoLinksKeysOrSecrets()
    {
        using MeetyFactory factory = ScheduledMeetingTests.Factory();
        factory.Overrides["Meety:Integration:ApiKeys:0"] = IntegrationApiTests.Key;
        using HttpClient browser = factory.CreateBrowserClient();
        (await browser.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Alice" }, Ct)).Dispose();
        using HttpClient caller = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        caller.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", IntegrationApiTests.Key);
        DateTimeOffset now = factory.Time.GetUtcNow();
        string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

        using HttpResponseMessage planned = await browser.PostAsJsonAsync(new Uri("/api/scheduled-meetings", UriKind.Relative), new { startsAt = Iso(now.AddMinutes(1)), endsAt = Iso(now.AddHours(1)), opensAt = Iso(now) }, Ct);
        string token = JsonDocument.Parse(await planned.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("key").GetString()!;
        (await browser.GetAsync(new Uri($"/api/conferences/{token}", UriKind.Relative), Ct)).Dispose();
        (await browser.PostAsync(new Uri($"/api/conferences/{token}/join", UriKind.Relative), null, Ct)).Dispose();
        using HttpResponseMessage scheduled = await caller.PostAsJsonAsync(new Uri("/integration/v1/scheduled-meetings", UriKind.Relative), new { startsAt = Iso(now.AddHours(2)), endsAt = Iso(now.AddHours(3)) }, Ct);
        string apiToken = JsonDocument.Parse(await scheduled.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("key").GetString()!;
        using HttpResponseMessage instant = await caller.PostAsync(new Uri("/integration/v1/meetings", UriKind.Relative), null, Ct);
        string instantKey = JsonDocument.Parse(await instant.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("key").GetString()!;
        (await browser.PostAsync(new Uri($"/api/conferences/{apiToken}/join", UriKind.Relative), null, Ct)).Dispose(); // refused: not open
        foreach (string asked in (string[])[instantKey, apiToken, token[..20]])
        {
            (await caller.GetAsync(new Uri($"/integration/v1/meetings/{asked}", UriKind.Relative), Ct)).Dispose();
        }
        using HttpResponseMessage launched = await caller.PostAsJsonAsync(new Uri("/integration/v1/meetings", UriKind.Relative), new { camera = true, joinDirectly = true }, Ct);
        Uri launchUrl = new(JsonDocument.Parse(await launched.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("url").GetString()!);
        string launch = Uri.UnescapeDataString(launchUrl.Query["?launch=".Length..]);
        (await browser.GetAsync(new Uri(launchUrl.PathAndQuery.Replace("/conference/", "/api/conferences/", StringComparison.Ordinal), UriKind.Relative), Ct)).Dispose();
        caller.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "wrong-" + IntegrationApiTests.Key);
        (await caller.PostAsync(new Uri("/integration/v1/meetings", UriKind.Relative), null, Ct)).Dispose();

        string all = string.Join('\n', factory.Logs.Records);
        Assert.Contains("Scheduled meeting started", all, StringComparison.Ordinal);
        Assert.Contains("Integration request with a missing or wrong API key", all, StringComparison.Ordinal);
        foreach (string secret in (string[])[token, apiToken, instantKey, launch, launch[..20], IntegrationApiTests.Key, ScheduledMeetingTests.Secret, token[..20]])
        {
            Assert.DoesNotContain(secret, all, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RealRoomClient_Unreachable_LogsNoCredentials()
    {
        // The real client against an address nobody listens on: transport exceptions are logged.
        using MeetyFactory factory = new() { RealRoomClient = true };
        factory.Overrides["Meety:LiveKit:ApiUrl"] = "http://127.0.0.1:9";
        using HttpClient client = factory.CreateBrowserClient();
        (await client.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Alice" }, Ct)).EnsureSuccessStatusCode();

        using HttpResponseMessage created = await client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct);

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, created.StatusCode);
        string all = string.Join('\n', factory.Logs.Records);
        Assert.Contains("LiveKit ListRooms unreachable", all, StringComparison.Ordinal);
        Assert.DoesNotContain(MeetyFactory.LiveKitApiSecret, all, StringComparison.Ordinal);
        Assert.DoesNotContain("Bearer", all, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJ", all, StringComparison.Ordinal);
    }

    [Fact]
    public void ConsoleFormatters_DoNotWriteScopes()
    {
        // ASP.NET Core request scopes carry the request path, which contains invitation keys.
        using MeetyFactory factory = new();
        _ = factory.Services;

        Assert.False(factory.Services.GetRequiredService<IOptionsMonitor<JsonConsoleFormatterOptions>>().CurrentValue.IncludeScopes);
        Assert.False(factory.Services.GetRequiredService<IOptionsMonitor<SimpleConsoleFormatterOptions>>().CurrentValue.IncludeScopes);
    }
}
