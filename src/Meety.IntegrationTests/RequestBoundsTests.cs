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
