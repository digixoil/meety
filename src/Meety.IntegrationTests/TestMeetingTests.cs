using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meety.Server.Conferences;

namespace Meety.IntegrationTests;

public sealed class TestMeetingTests
{
    private const string Key = "kVppDbvqgLLKU7y93I2hMQ";
    private const string Code = "let-me-start-1234";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Room => RoomName.For(Key);

    private static MeetyFactory Factory(params (string Key, string Value)[] settings)
    {
        MeetyFactory factory = new();
        factory.Overrides["Meety:TestMeeting:Key"] = Key;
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

    private static Task<HttpResponseMessage> JoinAsync(HttpClient client, string key = Key) =>
        client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.Clone();
    }

    [Fact]
    public async Task Lookup_IsAlwaysFound_MarkedAsTest_AndCreatesNothing()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri($"/api/conferences/{Key}", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = await BodyAsync(response);
        Assert.Equal($"{MeetyFactory.PublicOrigin}/conference/{Key}", body.GetProperty("url").GetString());
        Assert.True(body.GetProperty("testMeeting").GetBoolean());
        Assert.Equal(0, factory.Rooms.Calls); // a link preview starts no meeting
    }

    [Fact]
    public async Task OtherMeetings_AreNotMarkedAsTest()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        using HttpResponseMessage created = await client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct);
        string key = (await BodyAsync(created)).GetProperty("key").GetString()!;

        using HttpResponseMessage lookup = await client.GetAsync(new Uri($"/api/conferences/{key}", UriKind.Relative), Ct);

        Assert.False((await BodyAsync(created)).GetProperty("testMeeting").GetBoolean());
        Assert.False((await BodyAsync(lookup)).GetProperty("testMeeting").GetBoolean());
    }

    [Fact]
    public async Task Join_StartsTheMeeting_AndStartsItAgainAfterItEnded()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);

        using HttpResponseMessage first = await JoinAsync(client);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(factory.Rooms.Contains(Room));

        factory.Rooms.Remove(Room); // everyone left; LiveKit closed the room
        using HttpResponseMessage again = await JoinAsync(client);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True(factory.Rooms.Contains(Room));
        Assert.Equal(1, factory.Rooms.Count);
    }

    [Fact]
    public async Task Join_NeedsNoCreationCode_ButStillNeedsAName()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:CreationCode", Code));
        using HttpClient anonymous = factory.CreateBrowserClient();
        using HttpClient named = await NamedClientAsync(factory);

        using HttpResponseMessage nameless = await JoinAsync(anonymous);
        using HttpResponseMessage joined = await JoinAsync(named);

        Assert.Equal(HttpStatusCode.BadRequest, nameless.StatusCode);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
    }

    [Fact]
    public async Task Join_WhileRunning_JoinsTheSameMeeting_AndRespectsItsLimit()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:MaxActiveRooms", "1"));
        using HttpClient client = await NamedClientAsync(factory);
        (await JoinAsync(client)).Dispose();

        using HttpResponseMessage second = await JoinAsync(client); // the running meeting does not count against the cap
        factory.Rooms.MaxParticipants = 2;
        factory.Rooms.Participants = 2;
        using HttpResponseMessage full = await JoinAsync(client);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Equal(1, factory.Rooms.Count);
    }

    [Fact]
    public async Task Join_AtTheActiveMeetingCap_IsRefused()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:MaxActiveRooms", "1"));
        using HttpClient client = await NamedClientAsync(factory);
        (await client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct)).Dispose();

        using HttpResponseMessage refused = await JoinAsync(client);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal("urn:meety:capacity-reached", (await BodyAsync(refused)).GetProperty("type").GetString());
        Assert.False(factory.Rooms.Contains(Room));
    }

    [Fact]
    public async Task Join_Simultaneous_StartOneMeeting()
    {
        using MeetyFactory factory = Factory(("Meety:Abuse:MaxActiveRooms", "2"));
        factory.Rooms.CountDelay = TimeSpan.FromMilliseconds(100);
        using HttpClient client = await NamedClientAsync(factory);

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => JoinAsync(client)));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Equal(1, factory.Rooms.Count);
            Assert.Single(factory.Logs.Records, record => record.Contains("Test meeting started", StringComparison.Ordinal));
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
    public async Task Join_MediaServerDown_Returns503()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        factory.Rooms.Unavailable = true;

        using HttpResponseMessage response = await JoinAsync(client);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("urn:meety:media-unavailable", (await BodyAsync(response)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task OtherKeys_AreNotStartedByJoining()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        const string other = "kVppDbvqgLLKU7y93I2hMg"; // differs in the last character only

        using HttpResponseMessage lookup = await client.GetAsync(new Uri($"/api/conferences/{other}", UriKind.Relative), Ct);
        using HttpResponseMessage join = await JoinAsync(client, other);

        Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, join.StatusCode);
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task WithoutTheSetting_TheKeyIsAnOrdinaryUnknownMeeting()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);

        using HttpResponseMessage lookup = await client.GetAsync(new Uri($"/api/conferences/{Key}", UriKind.Relative), Ct);
        using HttpResponseMessage join = await JoinAsync(client);

        Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, join.StatusCode);
        Assert.DoesNotContain(factory.Logs.Records, record => record.Contains("Test meeting", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Startup_WarnsThatTheTestMeetingIsOn_WithoutTheKey()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        (await JoinAsync(client)).Dispose();

        string logs = string.Join('\n', factory.Logs.Records);
        Assert.Contains("Test meeting enabled", logs, StringComparison.Ordinal);
        Assert.Contains("Test meeting started", logs, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, logs, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_InvalidKey_FailsWithTheSettingNameOnly()
    {
        using MeetyFactory factory = new();
        factory.Overrides["Meety:TestMeeting:Key"] = "my-test-meeting";

        Exception error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        string message = string.Join(" | ", Unwrap(error).Select(each => each.Message));
        Assert.Contains("Meety:TestMeeting:Key", message, StringComparison.Ordinal);
        Assert.DoesNotContain("my-test-meeting", message, StringComparison.Ordinal);
    }

    private static IEnumerable<Exception> Unwrap(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            yield return current;
        }
    }
}
