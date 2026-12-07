using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Meety.Server.Conferences;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Meety.IntegrationTests;

/// <summary>The integration API: key check, its two operations, and the protections it shares with
/// the browser API.</summary>
public sealed class IntegrationApiTests
{
    public const string Key = "Zk3vQ9pL2mX7wR4tY8nB1cF6hJ0sD5gA";
    private const string OtherKey = "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MeetyFactory Factory(bool scheduling = true, params string[] keys)
    {
        MeetyFactory factory = scheduling ? ScheduledMeetingTests.Factory() : ScheduledMeetingTests.Factory(secret: null);
        for (int i = 0; i < keys.Length; i++)
        {
            factory.Overrides[$"Meety:Integration:ApiKeys:{i}"] = keys[i];
        }

        return factory;
    }

    /// <summary>A server-side caller: no Origin, no cookies.</summary>
    private static HttpClient Caller(MeetyFactory factory, string? key = Key)
    {
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        if (key is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return client;
    }

    private static Task<HttpResponseMessage> StartAsync(HttpClient client) =>
        client.PostAsync(new Uri("/integration/v1/meetings", UriKind.Relative), null, Ct);

    private static Task<HttpResponseMessage> ScheduleAsync(HttpClient client, DateTimeOffset start) =>
        client.PostAsJsonAsync(new Uri("/integration/v1/scheduled-meetings", UriKind.Relative), new
        {
            startsAt = start.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            endsAt = start.AddHours(1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
        }, Ct);

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.Clone();
    }

    [Fact]
    public async Task NoKeys_EveryIntegrationPathIs404ProblemDetails()
    {
        using MeetyFactory factory = Factory(true);
        using HttpClient client = Caller(factory);

        using HttpResponseMessage start = await StartAsync(client);
        using HttpResponseMessage schedule = await ScheduleAsync(client, DateTimeOffset.UtcNow.AddHours(1));
        using HttpResponseMessage other = await client.GetAsync(new Uri("/integration/anything", UriKind.Relative), Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[start, schedule, other])
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }

        Assert.Equal(0, factory.Rooms.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-key-wrong-key-wrong-key-00")]
    public async Task MissingOrWrongKey_Is401WithChallenge(string? key)
    {
        using MeetyFactory factory = Factory(true, Key);
        using HttpClient client = Caller(factory, key);

        using HttpResponseMessage response = await StartAsync(client);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task RepeatedWrongKeys_AreLimited_TheRightKeyStillWorks()
    {
        using MeetyFactory factory = Factory(true, Key);
        factory.Overrides["Meety:Abuse:FailedCodesPerQuarterHour"] = "2";
        using HttpClient wrong = Caller(factory, "wrong-key-wrong-key-wrong-key-00");
        using HttpClient right = Caller(factory);

        HttpStatusCode[] statuses = new HttpStatusCode[3];
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage response = await StartAsync(wrong);
            statuses[i] = response.StatusCode;
        }

        using HttpResponseMessage ok = await StartAsync(right);

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests], statuses);
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Fact]
    public async Task InstantMeeting_IsAnOrdinaryRunningMeeting_JoinableByLink()
    {
        using MeetyFactory factory = Factory(true, Key, OtherKey);
        using HttpClient client = Caller(factory, OtherKey);

        using HttpResponseMessage response = await StartAsync(client);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        JsonElement body = await BodyAsync(response);
        string key = body.GetProperty("key").GetString()!;
        Assert.True(InvitationKey.IsCanonical(key));
        Assert.Equal($"{MeetyFactory.PublicOrigin}/conference/{key}", body.GetProperty("url").GetString());
        Assert.Equal(RoomName.For(key), Assert.Single(factory.Rooms.Names));

        using HttpClient browser = factory.CreateBrowserClient();
        (await browser.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Alice" }, Ct)).EnsureSuccessStatusCode();
        using HttpResponseMessage join = await browser.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        Assert.Equal(HttpStatusCode.OK, join.StatusCode);
    }

    [Fact]
    public async Task InstantMeeting_CapAndMediaErrors_AsForTheStartPage()
    {
        using MeetyFactory factory = Factory(true, Key);
        factory.Overrides["Meety:Abuse:MaxActiveRooms"] = "1";
        using HttpClient client = Caller(factory);

        using HttpResponseMessage first = await StartAsync(client);
        using HttpResponseMessage full = await StartAsync(client);
        factory.Rooms.Unavailable = true;
        using HttpResponseMessage down = await StartAsync(client);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal("urn:meety:capacity-reached", (await BodyAsync(full)).GetProperty("type").GetString());
        Assert.Equal("urn:meety:media-unavailable", (await BodyAsync(down)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task ScheduledMeeting_ReturnsALinkTheBrowserFlowAccepts_AndCreatesNothing()
    {
        using MeetyFactory factory = Factory(true, Key);
        using HttpClient client = Caller(factory);
        DateTimeOffset start = DateTimeOffset.FromUnixTimeSeconds(factory.Time.GetUtcNow().ToUnixTimeSeconds()).AddDays(1);

        using HttpResponseMessage response = await ScheduleAsync(client, start);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement body = await BodyAsync(response);
        string token = body.GetProperty("key").GetString()!;
        Assert.Equal(start, body.GetProperty("schedule").GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(0, factory.Rooms.Calls);
        using HttpClient browser = factory.CreateBrowserClient();
        using HttpResponseMessage lookup = await browser.GetAsync(new Uri($"/api/conferences/{token}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
    }

    [Fact]
    public async Task ScheduledMeeting_WithoutSigningSecret_Is404_WhileInstantWorks()
    {
        using MeetyFactory factory = Factory(false, Key);
        using HttpClient client = Caller(factory);

        using HttpResponseMessage schedule = await ScheduleAsync(client, DateTimeOffset.UtcNow.AddHours(1));
        using HttpResponseMessage start = await StartAsync(client);

        Assert.Equal(HttpStatusCode.NotFound, schedule.StatusCode);
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
    }

    [Fact]
    public async Task ScheduledMeeting_InvalidTimes_Are400()
    {
        using MeetyFactory factory = Factory(true, Key);
        using HttpClient client = Caller(factory);

        using HttpResponseMessage response = await ScheduleAsync(client, DateTimeOffset.UtcNow.AddDays(400));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("endsAt", (await BodyAsync(response)).GetProperty("field").GetString());
    }

    [Fact]
    public async Task RequestRules_AreShared_ExceptSameOrigin()
    {
        using MeetyFactory factory = Factory(true, Key);
        using HttpClient client = Caller(factory);
        client.DefaultRequestHeaders.Add("Origin", "https://evil.example");

        using HttpResponseMessage crossOrigin = await StartAsync(client);
        using HttpResponseMessage text = await client.PostAsync(new Uri("/integration/v1/scheduled-meetings", UriKind.Relative), new StringContent("startsAt=x", Encoding.UTF8, "text/plain"), Ct);
        using HttpResponseMessage large = await client.PostAsync(new Uri("/integration/v1/scheduled-meetings", UriKind.Relative), new StringContent(new string(' ', 17 * 1024), Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.Created, crossOrigin.StatusCode); // servers have no origin rule
        Assert.False(crossOrigin.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, text.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
    }

    [Fact]
    public async Task KeyRemoved_AfterRestart_ThatKeyIs401_ItsLinksKeepWorking()
    {
        string token;
        using (MeetyFactory before = Factory(true, Key, OtherKey))
        using (HttpClient caller = Caller(before, OtherKey))
        {
            using HttpResponseMessage scheduled = await ScheduleAsync(caller, DateTimeOffset.UtcNow.AddHours(2));
            token = (await BodyAsync(scheduled)).GetProperty("key").GetString()!;
        }

        using MeetyFactory after = Factory(true, Key);
        using HttpClient removed = Caller(after, OtherKey);
        using HttpClient kept = Caller(after);
        using HttpResponseMessage refused = await StartAsync(removed);
        using HttpResponseMessage accepted = await StartAsync(kept);
        using HttpClient browser = after.CreateBrowserClient();
        using HttpResponseMessage lookup = await browser.GetAsync(new Uri($"/api/conferences/{token}", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
    }

    [Fact]
    public async Task BrowserApi_KeepsItsSameOriginRule_AndIgnoresApiKeys()
    {
        using MeetyFactory factory = Factory(true, Key);
        using HttpClient client = Caller(factory);
        client.DefaultRequestHeaders.Add("Origin", "https://evil.example");

        using HttpResponseMessage response = await client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
