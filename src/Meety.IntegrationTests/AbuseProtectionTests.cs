using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Meety.IntegrationTests;

public sealed class AbuseProtectionTests
{
    private const string Code = "let-me-start-1234";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MeetyFactory Factory(params (string Key, string Value)[] settings)
    {
        MeetyFactory factory = new();
        foreach ((string key, string value) in settings)
        {
            factory.Overrides[key] = value;
        }

        return factory;
    }

    private static async Task<HttpClient> NamedClientAsync(MeetyFactory factory)
    {
        HttpClient client = factory.CreateBrowserClient();
        (await client.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Alice" }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, string? code = null) => code is null
        ? client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct)
        : client.PostAsJsonAsync(new Uri("/api/conferences", UriKind.Relative), new { creationCode = code }, Ct);

    private static async Task<string?> TypeOfAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;
    }

    [Fact]
    public async Task Features_ReportWhetherACodeIsNeeded()
    {
        using MeetyFactory open = Factory();
        using MeetyFactory closed = Factory(("Meety:Abuse:CreationCode", Code));

        string openBody = await open.CreateBrowserClient().GetStringAsync(new Uri("/api/features", UriKind.Relative), Ct);
        string closedBody = await closed.CreateBrowserClient().GetStringAsync(new Uri("/api/features", UriKind.Relative), Ct);

        Assert.Contains("\"creationCodeRequired\":false", openBody, StringComparison.Ordinal);
        Assert.Contains("\"creationCodeRequired\":true", closedBody, StringComparison.Ordinal);
        Assert.DoesNotContain(Code, closedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreationCode_MissingWrongAndRight()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:CreationCode", Code));
        using HttpClient client = await NamedClientAsync(factory);

        using HttpResponseMessage missing = await CreateAsync(client);
        using HttpResponseMessage wrong = await CreateAsync(client, "not-the-code");
        using HttpResponseMessage right = await CreateAsync(client, $"  {Code} ");

        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal("urn:meety:creation-code-required", await TypeOfAsync(missing));
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal("urn:meety:creation-code-invalid", await TypeOfAsync(wrong));
        Assert.Equal(HttpStatusCode.Created, right.StatusCode);
        Assert.True(factory.Rooms.Calls >= 1); // only the right code reached LiveKit
    }

    [Fact]
    public async Task CreationCode_IsNotNeededToJoinWithALink()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:CreationCode", Code));
        using HttpClient host = await NamedClientAsync(factory);
        using HttpResponseMessage created = await CreateAsync(host, Code);
        using JsonDocument conference = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        string key = conference.RootElement.GetProperty("key").GetString()!;
        using HttpClient guest = await NamedClientAsync(factory);

        using HttpResponseMessage joined = await guest.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);

        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
    }

    [Fact]
    public async Task CreationCode_WrongAttemptsLockTheClientOut_EvenForTheRightCode()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:CreationCode", Code), ("Meety:Abuse:FailedCodesPerQuarterHour", "2"));
        using HttpClient client = await NamedClientAsync(factory);

        (await CreateAsync(client, "wrong-1")).Dispose();
        (await CreateAsync(client, "wrong-2")).Dispose();
        using HttpResponseMessage locked = await CreateAsync(client, Code);

        Assert.Equal((HttpStatusCode)429, locked.StatusCode);
        Assert.Equal("urn:meety:rate-limited", await TypeOfAsync(locked));
        Assert.Equal(0, factory.Rooms.Calls); // LiveKit was never asked
    }

    [Fact]
    public async Task CreationCode_IsNeverLogged()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:CreationCode", Code));
        using HttpClient client = await NamedClientAsync(factory);

        (await CreateAsync(client, "wrong-guess-value")).Dispose();
        (await CreateAsync(client, Code)).Dispose();

        string logs = string.Join('\n', factory.Logs.Records);
        Assert.Contains("Wrong creation code", logs, StringComparison.Ordinal);
        Assert.DoesNotContain(Code, logs, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong-guess-value", logs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_AboveTheRate_Returns429WithRetryAfter()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:CreatePerMinute", "2"));
        using HttpClient client = await NamedClientAsync(factory);

        (await CreateAsync(client)).Dispose();
        (await CreateAsync(client)).Dispose();
        using HttpResponseMessage third = await CreateAsync(client);

        Assert.Equal((HttpStatusCode)429, third.StatusCode);
        Assert.Equal("urn:meety:rate-limited", await TypeOfAsync(third));
        Assert.NotNull(third.Headers.RetryAfter);
        Assert.Equal("no-store", third.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Join_AboveTheRate_Returns429()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:JoinPerMinute", "2"));
        using HttpClient client = await NamedClientAsync(factory);
        using HttpResponseMessage created = await CreateAsync(client);
        using JsonDocument conference = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        string key = conference.RootElement.GetProperty("key").GetString()!;
        Uri join = new($"/api/conferences/{key}/join", UriKind.Relative);

        (await client.PostAsync(join, null, Ct)).Dispose();
        (await client.PostAsync(join, null, Ct)).Dispose();
        using HttpResponseMessage third = await client.PostAsync(join, null, Ct);

        Assert.Equal((HttpStatusCode)429, third.StatusCode);
    }

    [Fact]
    public async Task IdentityChanges_AboveTheRate_Return429_ReadsStayOpen()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:IdentityPerMinute", "2"));
        using HttpClient client = factory.CreateBrowserClient();
        Uri identity = new("/api/identity", UriKind.Relative);

        (await client.PutAsJsonAsync(identity, new { displayName = "A" }, Ct)).Dispose();
        (await client.PutAsJsonAsync(identity, new { displayName = "B" }, Ct)).Dispose();
        using HttpResponseMessage third = await client.PutAsJsonAsync(identity, new { displayName = "C" }, Ct);
        using HttpResponseMessage read = await client.GetAsync(identity, Ct);

        Assert.Equal((HttpStatusCode)429, third.StatusCode);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task Create_AtTheActiveMeetingCap_Returns503CapacityReached()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:MaxActiveRooms", "1"));
        using HttpClient client = await NamedClientAsync(factory);

        using HttpResponseMessage first = await CreateAsync(client);
        using HttpResponseMessage second = await CreateAsync(client);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
        Assert.Equal("urn:meety:capacity-reached", await TypeOfAsync(second));
    }

    [Fact]
    public async Task Create_SimultaneousStartsAtTheCap_NeverExceedIt()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:MaxActiveRooms", "1"));
        factory.Rooms.CountDelay = TimeSpan.FromMilliseconds(200);
        using HttpClient client = await NamedClientAsync(factory);

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => CreateAsync(client)));
        try
        {
            Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
            Assert.Equal(3, responses.Count(response => response.StatusCode == HttpStatusCode.ServiceUnavailable));
            Assert.Equal(1, factory.Rooms.Count);
        }
        finally
        {
            foreach (HttpResponseMessage response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Lookup_AboveTheRate_Returns429_WithoutAskingLiveKit()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:JoinPerMinute", "2"));
        using HttpClient client = factory.CreateBrowserClient();
        Uri lookup = new($"/api/conferences/{new string('a', 21)}A", UriKind.Relative);

        (await client.GetAsync(lookup, Ct)).Dispose();
        (await client.GetAsync(lookup, Ct)).Dispose();
        int callsBefore = factory.Rooms.Calls;
        using HttpResponseMessage third = await client.GetAsync(lookup, Ct);

        Assert.Equal((HttpStatusCode)429, third.StatusCode);
        Assert.Equal("urn:meety:rate-limited", await TypeOfAsync(third));
        Assert.Equal(callsBefore, factory.Rooms.Calls);
    }

    [Fact]
    public async Task Lookup_AndJoin_HaveSeparateBudgets()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:JoinPerMinute", "1"));
        using HttpClient client = await NamedClientAsync(factory);
        using HttpResponseMessage created = await CreateAsync(client);
        using JsonDocument conference = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        string key = conference.RootElement.GetProperty("key").GetString()!;

        using HttpResponseMessage lookup = await client.GetAsync(new Uri($"/api/conferences/{key}", UriKind.Relative), Ct);
        using HttpResponseMessage join = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);

        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        Assert.Equal(HttpStatusCode.OK, join.StatusCode);
    }

    [Fact]
    public async Task Create_WithMalformedJsonBody_Returns400()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        using StringContent body = new("{not json", System.Text.Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.PostAsync(new Uri("/api/conferences", UriKind.Relative), body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
