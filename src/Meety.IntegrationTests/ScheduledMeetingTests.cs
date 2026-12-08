using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meety.Server.Conferences;

namespace Meety.IntegrationTests;

/// <summary>Scheduled meetings through the browser API: planning, the page states, starting within
/// the period, and the boundaries of that period.</summary>
public sealed class ScheduledMeetingTests
{
    public const string Secret = "q8Vh0Zr3xT2mB9kLw4Yp6sN1cF7jD5aE0uR8iO3gH2M=";
    private const string OtherSecret = "Wm4sT8bN2xK6qP0vL3yH7cJ1rF5gD9aZ2eU6iO8kM4Q=";
    private const string Code = "let-me-start-1234";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static MeetyFactory Factory(string? secret = Secret, params (string Key, string Value)[] settings)
    {
        MeetyFactory factory = new();
        if (secret is not null)
        {
            factory.Overrides["Meety:Scheduling:SigningSecret"] = secret;
        }

        foreach ((string key, string value) in settings)
        {
            factory.Overrides[key] = value;
        }

        return factory;
    }

    private static async Task<HttpClient> NamedClientAsync(MeetyFactory factory, string name = "Alice")
    {
        HttpClient client = factory.CreateBrowserClient();
        (await client.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = name }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private static Task<HttpResponseMessage> PlanAsync(HttpClient client, DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset? opensAt = null, string? code = null) =>
        client.PostAsJsonAsync(new Uri("/api/scheduled-meetings", UriKind.Relative), new
        {
            creationCode = code,
            startsAt = Iso(startsAt),
            endsAt = Iso(endsAt),
            opensAt = opensAt is { } o ? Iso(o) : null,
        }, Ct);

    /// <summary>Plans a meeting starting in an hour; with <paramref name="opensAtStart"/> it cannot
    /// be opened early.</summary>
    private static async Task<(string Token, DateTimeOffset Start, DateTimeOffset End)> PlanInAnHourAsync(MeetyFactory factory, HttpClient client, bool opensAtStart = true)
    {
        DateTimeOffset start = Floor(factory.Time.GetUtcNow()).AddHours(1);
        DateTimeOffset end = start.AddHours(1);
        using HttpResponseMessage planned = await PlanAsync(client, start, end, opensAtStart ? start : null);
        Assert.Equal(HttpStatusCode.Created, planned.StatusCode);
        return ((await BodyAsync(planned)).GetProperty("key").GetString()!, start, end);
    }

    private static DateTimeOffset Floor(DateTimeOffset value) => DateTimeOffset.FromUnixTimeSeconds(value.ToUnixTimeSeconds());

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string key) =>
        client.GetAsync(new Uri($"/api/conferences/{key}", UriKind.Relative), Ct);

    private static Task<HttpResponseMessage> JoinAsync(HttpClient client, string key) =>
        client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.Clone();
    }

    private static async Task<string> StateAsync(HttpClient client, string key)
    {
        using HttpResponseMessage response = await GetAsync(client, key);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("schedule").GetProperty("state").GetString()!;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(type, (await BodyAsync(response)).GetProperty("type").GetString());
    }

    private static string ScheduledRoom(MeetyFactory factory) => Assert.Single(factory.Rooms.Names, name => name.StartsWith("s_", StringComparison.Ordinal));

    [Fact]
    public async Task Features_TellWhetherSchedulingIsAvailable()
    {
        foreach ((string? secret, bool expected) in new (string?, bool)[] { (null, false), (Secret, true) })
        {
            using MeetyFactory factory = Factory(secret);
            using HttpClient client = factory.CreateBrowserClient();
            JsonElement features = await client.GetFromJsonAsync<JsonElement>(new Uri("/api/features", UriKind.Relative), Ct);
            Assert.Equal(expected, features.GetProperty("schedulingAvailable").GetBoolean());
        }
    }

    [Fact]
    public async Task SchedulingOff_PlanningAndScheduledLinksAre404()
    {
        string token;
        using (MeetyFactory on = Factory())
        using (HttpClient planner = on.CreateBrowserClient())
        {
            (token, _, _) = await PlanInAnHourAsync(on, planner);
        }

        using MeetyFactory factory = Factory(secret: null);
        using HttpClient client = await NamedClientAsync(factory);
        using HttpResponseMessage plan = await PlanAsync(client, DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow.AddHours(2));
        using HttpResponseMessage lookup = await GetAsync(client, token);
        using HttpResponseMessage join = await JoinAsync(client, token);

        Assert.Equal(HttpStatusCode.NotFound, plan.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, join.StatusCode);
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task Plan_WithoutCodeOnAnOpenServer_ReturnsALink_AndCreatesNothing()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = factory.CreateBrowserClient(); // no display name needed to plan
        DateTimeOffset start = Floor(factory.Time.GetUtcNow()).AddDays(2);

        using HttpResponseMessage planned = await PlanAsync(client, start, start.AddHours(1));

        Assert.Equal(HttpStatusCode.Created, planned.StatusCode);
        JsonElement body = await BodyAsync(planned);
        string key = body.GetProperty("key").GetString()!;
        Assert.Equal(ScheduledMeetings.TextLength, key.Length);
        Assert.Equal($"{MeetyFactory.PublicOrigin}/conference/{key}", body.GetProperty("url").GetString());
        JsonElement schedule = body.GetProperty("schedule");
        Assert.Equal(start, schedule.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(start.AddMinutes(-15), schedule.GetProperty("opensAt").GetDateTimeOffset());
        Assert.Equal(ScheduleStates.NotYetOpen, schedule.GetProperty("state").GetString());
        Assert.False(schedule.GetProperty("running").GetBoolean());
        Assert.Equal(0, factory.Rooms.Calls);
    }

    [Fact]
    public async Task Plan_WithCreationCode_FollowsTheStartRule()
    {
        using MeetyFactory factory = Factory(Secret, ("Meety:Abuse:CreationCode", Code), ("Meety:Abuse:FailedCodesPerQuarterHour", "1"));
        using HttpClient client = factory.CreateBrowserClient();
        DateTimeOffset start = factory.Time.GetUtcNow().AddHours(3);

        using HttpResponseMessage missing = await PlanAsync(client, start, start.AddHours(1));
        using HttpResponseMessage right = await PlanAsync(client, start, start.AddHours(1), code: Code);
        using HttpResponseMessage wrong = await PlanAsync(client, start, start.AddHours(1), code: "wrong-code-0000");
        using HttpResponseMessage lockedOut = await PlanAsync(client, start, start.AddHours(1), code: Code);

        await AssertProblemAsync(missing, HttpStatusCode.Forbidden, "urn:meety:creation-code-required");
        Assert.Equal(HttpStatusCode.Created, right.StatusCode);
        await AssertProblemAsync(wrong, HttpStatusCode.Forbidden, "urn:meety:creation-code-invalid");
        Assert.Equal(HttpStatusCode.TooManyRequests, lockedOut.StatusCode); // same lockout as starting
    }

    [Theory]
    [InlineData("2026-12-14T09:00:00", "2026-12-14T10:00:00Z", "startsAt")] // no offset
    [InlineData("14.12.2026 09:00", "2026-12-14T10:00:00Z", "startsAt")]
    [InlineData("2026-12-14T09:00:00Z", null, "endsAt")]
    public async Task Plan_UnreadableTimes_Answer400NamingTheField(string? startsAt, string? endsAt, string field)
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/api/scheduled-meetings", UriKind.Relative), new { startsAt, endsAt }, Ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "urn:meety:invalid-schedule");
        Assert.Equal(field, (await BodyAsync(response)).GetProperty("field").GetString());
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00Z", "0001-01-01T01:00:00Z")]
    [InlineData("0001-01-01T00:00:00Z", "9999-12-31T23:59:59Z")]
    [InlineData("9999-12-31T22:00:00Z", "9999-12-31T23:59:59Z")]
    public async Task Plan_ExtremeTimes_Answer400(string startsAt, string endsAt)
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/api/scheduled-meetings", UriKind.Relative), new { startsAt, endsAt }, Ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "urn:meety:invalid-schedule");
        Assert.Equal("endsAt", (await BodyAsync(response)).GetProperty("field").GetString());
    }

    [Fact]
    public async Task Plan_EndBeforeStart_OrNoBody_Answers400()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = factory.CreateBrowserClient();
        DateTimeOffset start = factory.Time.GetUtcNow().AddHours(3);

        using HttpResponseMessage reversed = await PlanAsync(client, start, start.AddHours(-1));
        using HttpResponseMessage empty = await client.PostAsync(new Uri("/api/scheduled-meetings", UriKind.Relative), null, Ct);
        using HttpResponseMessage nullBody = await client.PostAsync(new Uri("/api/scheduled-meetings", UriKind.Relative), new StringContent("null", System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal("endsAt", (await BodyAsync(reversed)).GetProperty("field").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nullBody.StatusCode);
    }

    [Fact]
    public async Task Plan_FromAnotherOrigin_IsRejected()
    {
        using MeetyFactory factory = Factory();
        using HttpClient foreign = factory.CreateBrowserClient("https://evil.example");

        using HttpResponseMessage response = await PlanAsync(foreign, DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow.AddHours(2));

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "urn:meety:wrong-origin");
    }

    [Fact]
    public async Task BeforeOpening_PageShowsTheTimes_JoinRefused_NothingCreated()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        (string token, DateTimeOffset start, _) = await PlanInAnHourAsync(factory, client);

        using HttpResponseMessage lookup = await GetAsync(client, token);
        using HttpResponseMessage join = await JoinAsync(client, token);

        JsonElement schedule = (await BodyAsync(lookup)).GetProperty("schedule");
        Assert.Equal(ScheduleStates.NotYetOpen, schedule.GetProperty("state").GetString());
        Assert.Equal(start, schedule.GetProperty("opensAt").GetDateTimeOffset());
        await AssertProblemAsync(join, HttpStatusCode.Conflict, ScheduleProblemTypes.NotOpen);
        Assert.Equal(start, (await BodyAsync(join)).GetProperty("schedule").GetProperty("opensAt").GetDateTimeOffset());
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task WithinThePeriod_JoinStartsTheRoom_OthersJoinIt_LookupCreatesNothing()
    {
        using MeetyFactory factory = Factory();
        using HttpClient alice = await NamedClientAsync(factory);
        using HttpClient bob = await NamedClientAsync(factory, "Bob");
        (string token, _, _) = await PlanInAnHourAsync(factory, alice, opensAtStart: false);
        factory.Time.Advance(TimeSpan.FromMinutes(50)); // 10 minutes early, within the 15-minute opening

        Assert.Equal(ScheduleStates.Early, await StateAsync(alice, token));
        Assert.Equal(0, factory.Rooms.Count);
        using HttpResponseMessage first = await JoinAsync(alice, token);
        using HttpResponseMessage second = await JoinAsync(bob, token);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        string room = ScheduledRoom(factory);
        Assert.Equal(1, factory.Rooms.Count);
        using JsonDocument jwt = TestJwt.Payload((await BodyAsync(second)).GetProperty("accessToken").GetString()!);
        Assert.Equal(room, jwt.RootElement.GetProperty("video").GetProperty("room").GetString());
        using HttpResponseMessage running = await GetAsync(alice, token);
        Assert.True((await BodyAsync(running)).GetProperty("schedule").GetProperty("running").GetBoolean());
    }

    [Fact]
    public async Task AfterTheEnd_RunningRoomStaysJoinable_ThenItCannotBeStartedAgain()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        (string token, DateTimeOffset start, DateTimeOffset end) = await PlanInAnHourAsync(factory, client);
        factory.Time.Set(start.AddMinutes(30));
        (await JoinAsync(client, token)).EnsureSuccessStatusCode();
        string room = ScheduledRoom(factory);

        factory.Time.Set(end.AddMinutes(20));
        Assert.Equal(ScheduleStates.Overtime, await StateAsync(client, token));
        using HttpResponseMessage rejoin = await JoinAsync(client, token);
        Assert.Equal(HttpStatusCode.OK, rejoin.StatusCode);

        factory.Rooms.Remove(room); // everyone left; LiveKit closed it
        Assert.Equal(ScheduleStates.Ended, await StateAsync(client, token));
        using HttpResponseMessage late = await JoinAsync(client, token);
        await AssertProblemAsync(late, HttpStatusCode.Conflict, ScheduleProblemTypes.Ended);
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task WithinThePeriod_AClosedRoomStartsAgain_UnderTheSameName()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        (string token, DateTimeOffset start, _) = await PlanInAnHourAsync(factory, client);
        factory.Time.Set(start.AddMinutes(5));
        (await JoinAsync(client, token)).EnsureSuccessStatusCode();
        string room = ScheduledRoom(factory);
        factory.Rooms.Remove(room);

        Assert.Equal(ScheduleStates.Open, await StateAsync(client, token));
        (await JoinAsync(client, token)).EnsureSuccessStatusCode();

        Assert.Equal(room, ScheduledRoom(factory));
    }

    [Fact]
    public async Task EndPassingWhileWaitingForTheCreationTurn_CreatesNothing()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        (string token, _, DateTimeOffset end) = await PlanInAnHourAsync(factory, client);
        factory.Time.Set(end.AddSeconds(-1));
        int lookups = 0;
        factory.Rooms.BeforeLookup = () =>
        {
            // The second lookup is the coordinator's, inside its turn: the end has passed by then.
            if (Interlocked.Increment(ref lookups) == 2)
            {
                factory.Time.Set(end);
            }

            return Task.CompletedTask;
        };

        using HttpResponseMessage join = await JoinAsync(client, token);

        await AssertProblemAsync(join, HttpStatusCode.Conflict, ScheduleProblemTypes.Ended);
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task SimultaneousJoins_InThePeriod_StartOneRoom()
    {
        using MeetyFactory factory = Factory();
        using HttpClient planner = await NamedClientAsync(factory);
        (string token, DateTimeOffset start, _) = await PlanInAnHourAsync(factory, planner);
        factory.Time.Set(start);
        HttpClient[] clients = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => NamedClientAsync(factory, $"P{i}")));

        HttpResponseMessage[] joins = await Task.WhenAll(clients.Select(c => JoinAsync(c, token)));

        Assert.All(joins, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1, factory.Rooms.Count);
        foreach (HttpResponseMessage response in joins)
        {
            response.Dispose();
        }

        foreach (HttpClient c in clients)
        {
            c.Dispose();
        }
    }

    [Fact]
    public async Task CapReached_ScheduledStartIsRefused()
    {
        using MeetyFactory factory = Factory(Secret, ("Meety:Abuse:MaxActiveRooms", "1"));
        using HttpClient client = await NamedClientAsync(factory);
        (string token, DateTimeOffset start, _) = await PlanInAnHourAsync(factory, client);
        await factory.Rooms.CreateRoomAsync("r_other", Ct);
        factory.Time.Set(start);

        using HttpResponseMessage join = await JoinAsync(client, token);

        await AssertProblemAsync(join, HttpStatusCode.ServiceUnavailable, "urn:meety:capacity-reached");
    }

    [Fact]
    public async Task InvitationKeyPath_CannotReachAScheduledRoom()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);
        (string token, DateTimeOffset start, _) = await PlanInAnHourAsync(factory, client);
        factory.Time.Set(start);
        (await JoinAsync(client, token)).EnsureSuccessStatusCode();

        // The meeting id is readable from the link; as an invitation key it names an "r_" room.
        byte[] raw = System.Buffers.Text.Base64Url.DecodeFromChars(token);
        string idAsKey = Meety.Server.Media.LiveKitAccessTokens.Base64Url(raw.AsSpan(1, 16).ToArray());
        using HttpResponseMessage lookup = await GetAsync(client, idAsKey);
        using HttpResponseMessage join = await JoinAsync(client, idAsKey);
        string flipped = token[..10] + (token[10] == 'A' ? 'B' : 'A') + token[11..];
        using HttpResponseMessage tampered = await GetAsync(client, flipped);

        Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, join.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, tampered.StatusCode);
        Assert.Equal(1, factory.Rooms.Count);
    }

    [Fact]
    public async Task SecretReplaced_OldLinksAre404_RestartWithTheSameSecretKeepsThem()
    {
        string token;
        using (MeetyFactory first = Factory())
        using (HttpClient planner = first.CreateBrowserClient())
        {
            (token, _, _) = await PlanInAnHourAsync(first, planner);
        }

        using MeetyFactory replaced = Factory(OtherSecret);
        using HttpClient a = replaced.CreateBrowserClient();
        using HttpResponseMessage dead = await GetAsync(a, token);
        using MeetyFactory restarted = Factory();
        using HttpClient b = restarted.CreateBrowserClient();
        using HttpResponseMessage alive = await GetAsync(b, token);

        Assert.Equal(HttpStatusCode.NotFound, dead.StatusCode);
        Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
    }

    [Fact]
    public async Task OrdinaryMeetings_AreUnchanged_WithSchedulingOn()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = await NamedClientAsync(factory);

        using HttpResponseMessage created = await client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct);
        JsonElement body = await BodyAsync(created);
        string key = body.GetProperty("key").GetString()!;
        using HttpResponseMessage join = await JoinAsync(client, key);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(22, key.Length);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("schedule").ValueKind);
        Assert.Equal(HttpStatusCode.OK, join.StatusCode);
        Assert.Equal(RoomName.For(key), Assert.Single(factory.Rooms.Names));
    }
}
