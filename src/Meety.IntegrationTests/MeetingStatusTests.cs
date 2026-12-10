using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Meety.Server.Conferences;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Meety.IntegrationTests;

/// <summary>Asking for a meeting's status through the integration API: "not running" and "not known"
/// are different answers, and asking neither changes a meeting nor gets in the way of one.</summary>
public sealed class MeetingStatusTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MeetyFactory Factory()
    {
        MeetyFactory factory = ScheduledMeetingTests.Factory();
        factory.Overrides["Meety:Integration:ApiKeys:0"] = IntegrationApiTests.Key;
        return factory;
    }

    private static HttpClient Caller(MeetyFactory factory)
    {
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", IntegrationApiTests.Key);
        return client;
    }

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, string key) =>
        client.GetAsync(new Uri($"/integration/v1/meetings/{key}", UriKind.Relative), Ct);

    private static async Task<JsonElement> AnswerAsync(HttpClient client, string key, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpResponseMessage response = await AskAsync(client, key);
        Assert.Equal(expected, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<string> StartAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PostAsync(new Uri("/integration/v1/meetings", UriKind.Relative), null, Ct);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("key").GetString()!;
    }

    private static async Task<string> PlanAsync(HttpClient client, DateTimeOffset start)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/integration/v1/scheduled-meetings", UriKind.Relative), new { startsAt = start, endsAt = start.AddHours(1), opensAt = start }, Ct);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("key").GetString()!;
    }

    [Fact]
    public async Task OrdinaryMeeting_RunningThenEnded_CreatesNothing()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = Caller(factory);
        string key = await StartAsync(client);

        JsonElement running = await AnswerAsync(client, key);
        factory.Rooms.Remove(RoomName.For(key));
        JsonElement ended = await AnswerAsync(client, key);

        Assert.Equal(["key", "running", "schedule"], running.EnumerateObject().Select(field => field.Name));
        Assert.Equal(key, running.GetProperty("key").GetString());
        Assert.True(running.GetProperty("running").GetBoolean());
        Assert.Equal(JsonValueKind.Null, running.GetProperty("schedule").ValueKind);
        Assert.False(ended.GetProperty("running").GetBoolean());
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task NeverStarted_IsNotRunning()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = Caller(factory);

        Assert.False((await AnswerAsync(client, InvitationKey.Create())).GetProperty("running").GetBoolean());
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task ScheduledMeeting_TellsWhereItStands()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = Caller(factory);
        DateTimeOffset start = DateTimeOffset.FromUnixTimeSeconds(factory.Time.GetUtcNow().ToUnixTimeSeconds()).AddHours(1);
        string key = await PlanAsync(client, start);

        async Task AssertStateAsync(bool running, string state)
        {
            JsonElement answer = await AnswerAsync(client, key);
            Assert.Equal(running, answer.GetProperty("running").GetBoolean());
            Assert.Equal(running, answer.GetProperty("schedule").GetProperty("running").GetBoolean());
            Assert.Equal(state, answer.GetProperty("schedule").GetProperty("state").GetString());
        }

        await AssertStateAsync(running: false, ScheduleStates.NotYetOpen);
        factory.Time.Set(start.AddMinutes(5));
        await AssertStateAsync(running: false, ScheduleStates.Open);
        Assert.Equal(0, factory.Rooms.Count); // asking did not start it

        using HttpClient browser = factory.CreateBrowserClient();
        (await browser.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Alice" }, Ct)).EnsureSuccessStatusCode();
        (await browser.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();
        await AssertStateAsync(running: true, ScheduleStates.Open);
        factory.Time.Set(start.AddHours(2));
        await AssertStateAsync(running: true, ScheduleStates.Overtime);
        factory.Rooms.Remove(factory.Rooms.Names.Single());
        await AssertStateAsync(running: false, ScheduleStates.Ended);
    }

    /// <summary>Typed, unlike the 404 of a server without this operation or without the API.</summary>
    [Fact]
    public async Task NotAMeetingKey_Is404WithType_WithoutAskingLiveKit()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = Caller(factory);
        string planned = await PlanAsync(client, factory.Time.GetUtcNow().AddHours(1));
        string changed = (planned[0] == 'A' ? 'B' : 'A') + planned[1..];

        foreach (string key in (string[])["x", new string('a', 22), changed, new string('A', 82)])
        {
            JsonElement problem = await AnswerAsync(client, key, HttpStatusCode.NotFound);
            Assert.Equal("urn:meety:conference-not-found", problem.GetProperty("type").GetString());
        }

        Assert.Equal(0, factory.Rooms.Calls);
    }

    [Fact]
    public async Task LiveKitAway_IsNotKnown_NeverNotRunning()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = Caller(factory);
        string key = await StartAsync(client);
        factory.Rooms.Unavailable = true;

        JsonElement problem = await AnswerAsync(client, key, HttpStatusCode.ServiceUnavailable);

        Assert.Equal("urn:meety:media-unavailable", problem.GetProperty("type").GetString());
        Assert.False(problem.TryGetProperty("running", out _));
    }

    [Fact]
    public async Task SlowLiveKit_IsNotKnown_WithinTheTimeLimit()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = Caller(factory);
        string key = await StartAsync(client);
        using MeetyFactory slow = Factory();
        slow.OperationBudget = TimeSpan.FromMilliseconds(200);
        slow.Rooms.CallDelay = TimeSpan.FromMinutes(1);
        using HttpClient slowClient = Caller(slow);

        JsonElement problem = await AnswerAsync(slowClient, key, HttpStatusCode.ServiceUnavailable);

        Assert.Equal("urn:meety:media-unavailable", problem.GetProperty("type").GetString());
    }

    [Fact]
    public async Task WithoutKey_Is401_AndAnswersAreNotStored()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = Caller(factory);
        string key = await StartAsync(client);
        using HttpResponseMessage answered = await AskAsync(client, key);
        client.DefaultRequestHeaders.Authorization = null;
        using HttpResponseMessage refused = await AskAsync(client, key);

        Assert.Equal("no-store", answered.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    /// <summary>Questions that LiveKit answers slowly use up only their own places: people still join
    /// and meetings still start. The next question is refused as busy, at once.</summary>
    [Fact]
    public async Task ManyQuestions_DoNotTakeThePlacesOfMeetings()
    {
        using MeetyFactory factory = Factory();
        factory.StatusPermits = 2;
        factory.UpstreamPermits = 1;
        using HttpClient client = Caller(factory);
        using HttpClient browser = factory.CreateBrowserClient();
        (await browser.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Alice" }, Ct)).EnsureSuccessStatusCode();
        string key = await StartAsync(client);

        using SemaphoreSlim entered = new(0);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Rooms.BeforeLookup = async () =>
        {
            entered.Release();
            await release.Task;
        };
        Task<HttpResponseMessage>[] held = [AskAsync(client, key), AskAsync(client, key)];
        Assert.True(await entered.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.True(await entered.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        factory.Rooms.BeforeLookup = null;

        using HttpResponseMessage busy = await AskAsync(client, key);
        using HttpResponseMessage joined = await browser.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        string another = await StartAsync(client);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
        Assert.Equal("urn:meety:server-busy", (await busy.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString());
        Assert.Equal("2", Assert.Single(busy.Headers.GetValues("Retry-After")));
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        Assert.True(InvitationKey.IsCanonical(another));

        release.SetResult();
        foreach (Task<HttpResponseMessage> question in held)
        {
            using HttpResponseMessage answer = await question;
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        }
    }
}
