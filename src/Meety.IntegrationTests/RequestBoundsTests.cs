using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Meety.IntegrationTests;

/// <summary>Bounded work and bounded request bodies: excess is refused fast, nothing is created.</summary>
public sealed class RequestBoundsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Uri Conferences = new("/api/conferences", UriKind.Relative);

    private static async Task<HttpClient> NamedClientAsync(MeetyFactory factory)
    {
        HttpClient client = factory.CreateBrowserClient();
        (await client.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Alice" }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<string?> TypeOfAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition not reached");
            await Task.Delay(10, Ct);
        }
    }

    [Fact]
    public async Task ConferenceRequests_BeyondTheBound_AreRefusedAsBusy_WithoutCallingLiveKit()
    {
        using MeetyFactory factory = new() { UpstreamPermits = 1 };
        factory.Rooms.HoldCount = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using HttpClient client = await NamedClientAsync(factory);

        Task<HttpResponseMessage> first = client.PostAsync(Conferences, null, Ct);
        await WaitUntilAsync(() => factory.Rooms.CountsWaiting == 1);
        int calls = factory.Rooms.Calls;
        using HttpResponseMessage lookup = await client.GetAsync(new Uri($"/api/conferences/{new string('a', 21)}A", UriKind.Relative), Ct);
        using HttpResponseMessage second = await client.PostAsync(Conferences, null, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, lookup.StatusCode);
        Assert.Equal("urn:meety:server-busy", await TypeOfAsync(lookup));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
        Assert.Equal("2", Assert.Single(second.Headers.GetValues("Retry-After")));
        Assert.Equal(calls, factory.Rooms.Calls);

        factory.Rooms.HoldCount.SetResult();
        using HttpResponseMessage created = await first;
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(1, factory.Rooms.Count);

        // The permit came back: the next request is served.
        using HttpResponseMessage again = await client.PostAsync(Conferences, null, Ct);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [Fact]
    public async Task HealthAndIdentity_AreNotCountedAgainstTheBound()
    {
        using MeetyFactory factory = new() { UpstreamPermits = 1 };
        factory.Rooms.HoldCount = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using HttpClient client = await NamedClientAsync(factory);

        Task<HttpResponseMessage> held = client.PostAsync(Conferences, null, Ct);
        await WaitUntilAsync(() => factory.Rooms.CountsWaiting == 1);
        using HttpResponseMessage live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);
        using HttpResponseMessage identity = await client.GetAsync(new Uri("/api/identity", UriKind.Relative), Ct);
        using HttpResponseMessage features = await client.GetAsync(new Uri("/api/features", UriKind.Relative), Ct);
        factory.Rooms.HoldCount.SetResult();
        (await held).Dispose();

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, identity.StatusCode);
        Assert.Equal(HttpStatusCode.OK, features.StatusCode);
    }

    [Fact]
    public async Task CapDisabled_TheBoundStillApplies()
    {
        using MeetyFactory factory = new() { UpstreamPermits = 1 };
        factory.Overrides["Meety:Abuse:MaxActiveRooms"] = "0";
        factory.Rooms.Participants = 0;
        using HttpClient client = await NamedClientAsync(factory);
        using HttpResponseMessage created = await client.PostAsync(Conferences, null, Ct);
        string key = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("key").GetString()!;

        // Without the cap nothing counts rooms; hold the lookup instead.
        factory.Rooms.Defect = null;
        factory.Rooms.HoldCount = null;
        using SemaphoreSlim entered = new(0);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Rooms.BeforeLookup = async () =>
        {
            entered.Release();
            await release.Task;
        };

        Task<HttpResponseMessage> join = client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        Assert.True(await entered.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        using HttpResponseMessage busy = await client.PostAsync(Conferences, null, Ct);
        release.SetResult();
        using HttpResponseMessage joined = await join;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
    }

    [Fact]
    public async Task SlowCreations_LeavePermitsForLookupsAndJoins()
    {
        // 6 permits; at most 2 starts wait for the turn while one holds it in a slow count.
        using MeetyFactory factory = new() { UpstreamPermits = 6, CreationWaiters = 2 };
        using HttpClient client = await NamedClientAsync(factory);
        using HttpResponseMessage running = await client.PostAsync(Conferences, null, Ct);
        string key = (await running.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("key").GetString()!;
        factory.Rooms.HoldCount = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<HttpResponseMessage> holder = client.PostAsync(Conferences, null, Ct);
        await WaitUntilAsync(() => factory.Rooms.CountsWaiting == 1);
        Task<HttpResponseMessage>[] waiting = [client.PostAsync(Conferences, null, Ct), client.PostAsync(Conferences, null, Ct)];
        await Task.Delay(200, Ct); // let both reach the gate
        HttpResponseMessage[] flood = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => client.PostAsync(Conferences, null, Ct)));

        // The flood is refused at once (not after the 10 s turn wait), and the meeting that runs
        // can still be looked up and joined.
        Assert.All(flood, response => Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode));
        using HttpResponseMessage lookup = await client.GetAsync(new Uri($"/api/conferences/{key}", UriKind.Relative), Ct);
        using HttpResponseMessage join = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        Assert.Equal(HttpStatusCode.OK, join.StatusCode);

        factory.Rooms.HoldCount.SetResult();
        using HttpResponseMessage held = await holder;
        HttpResponseMessage[] waited = await Task.WhenAll(waiting);
        Assert.Equal(HttpStatusCode.Created, held.StatusCode);
        Assert.All(waited, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Equal(4, factory.Rooms.Count);
        foreach (HttpResponseMessage response in flood.Concat(waited))
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task SlowLiveKit_AnswersWithinTheBudget_AndFreesTheTurn()
    {
        using MeetyFactory factory = new() { OperationBudget = TimeSpan.FromMilliseconds(500) };
        using HttpClient client = await NamedClientAsync(factory);
        factory.Rooms.HoldCount = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        using HttpResponseMessage slow = await client.PostAsync(Conferences, null, Ct);
        clock.Stop();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, slow.StatusCode);
        Assert.Equal("urn:meety:media-unavailable", await TypeOfAsync(slow));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
        Assert.Contains(factory.Logs.Records, record => record.Contains("time budget ran out", StringComparison.Ordinal));

        // The turn was released: the next start is served at once.
        factory.Rooms.HoldCount = null;
        using HttpResponseMessage next = await client.PostAsync(Conferences, null, Ct);
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
    }

    [Fact]
    public async Task ScheduledFirstJoin_WithSlowCalls_StaysWithinTheBudget()
    {
        using MeetyFactory factory = new() { OperationBudget = TimeSpan.FromMilliseconds(600) };
        factory.Overrides["Meety:Scheduling:SigningSecret"] = ScheduledMeetingTests.Secret;
        using HttpClient client = await NamedClientAsync(factory);
        DateTimeOffset now = factory.Time.GetUtcNow();
        using HttpResponseMessage planned = await client.PostAsJsonAsync(
            new Uri("/api/scheduled-meetings", UriKind.Relative),
            new { startsAt = now.AddMinutes(-5).ToString("O"), endsAt = now.AddHours(1).ToString("O") }, Ct);
        Assert.Equal(HttpStatusCode.Created, planned.StatusCode);
        string key = (await planned.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("key").GetString()!;

        // Five calls on the first join (occupancy, exists, count, create, occupancy) at 200 ms each.
        factory.Rooms.CallDelay = TimeSpan.FromMilliseconds(200);
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        using HttpResponseMessage join = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        clock.Stop();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, join.StatusCode);
        Assert.Equal("urn:meety:media-unavailable", await TypeOfAsync(join));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");

        // Without the delay the next join is served (starting the room, or finding the one the cut-off
        // creation made).
        factory.Rooms.CallDelay = TimeSpan.Zero;
        using HttpResponseMessage again = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Single(factory.Rooms.Names);
    }

    [Fact]
    public async Task OversizedBody_Returns413_AndCreatesNothing()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        string padding = new('x', 20 * 1024);
        using StringContent body = new($$"""{"creationCode":"{{padding}}"}""", Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.PostAsync(Conferences, body, Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task BodyWithoutDeclaredLength_IsRead()
    {
        using MeetyFactory factory = new();
        factory.Overrides["Meety:Abuse:CreationCode"] = "let-me-start-1234";
        using HttpClient client = await NamedClientAsync(factory);
        using StreamContent body = new(new MemoryStream(Encoding.UTF8.GetBytes("""{"creationCode":"let-me-start-1234"}""")));
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using HttpRequestMessage request = new(HttpMethod.Post, Conferences) { Content = body };
        request.Headers.TransferEncodingChunked = true;

        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task JsonNullOrEmptyObject_MeansNoCode(string json)
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        using StringContent body = new(json, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.PostAsync(Conferences, body, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task UnexpectedDefect_Returns500ProblemDetails_WithoutTheKeyInLogs()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        using HttpResponseMessage created = await client.PostAsync(Conferences, null, Ct);
        string key = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("key").GetString()!;
        factory.Rooms.Defect = new InvalidOperationException("simulated defect");

        using HttpResponseMessage response = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("simulated defect", body, StringComparison.Ordinal);
        Assert.DoesNotContain(key, body, StringComparison.Ordinal);
        Assert.DoesNotContain(key, string.Join('\n', factory.Logs.Records), StringComparison.Ordinal);
    }
}
