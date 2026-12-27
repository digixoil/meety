using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meety.Server.Integrations;
using Meety.Server.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.IntegrationTests;

/// <summary>Meetings of integrations: creation by reference with occurrences, conflicts and late
/// requests, policies, status, listing, ending, isolation between integrations, unreadable
/// metadata and a rotated room secret.</summary>
public sealed class IntegrationMeetingTests
{
    private const string OtherKey = "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MeetyFactory Factory()
    {
        MeetyFactory factory = new();
        IntegrationApiTests.Enable(factory);
        return factory;
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, object? body = null) => body is null
        ? client.PostAsync(new Uri("/integration/v1/meetings", UriKind.Relative), null, Ct)
        : client.PostAsJsonAsync(new Uri("/integration/v1/meetings", UriKind.Relative), body, Ct);

    private static Task<HttpResponseMessage> StatusAsync(HttpClient client, string id) =>
        client.GetAsync(new Uri($"/integration/v1/meetings/{id}", UriKind.Relative), Ct);

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.Clone();
    }

    private static string Name(MeetyFactory factory, string reference, string integration = "app") =>
        factory.Services.GetRequiredService<MeetingNames>().For(integration, reference);

    [Fact]
    public async Task EmptyRequest_CreatesAnOpenMeeting_NamedByMeety_WithTheServersLimits()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);

        using HttpResponseMessage response = await CreateAsync(client);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        JsonElement body = await BodyAsync(response);
        string id = body.GetProperty("id").GetString()!;
        Assert.StartsWith("m_", id, StringComparison.Ordinal);
        Assert.StartsWith("o_", body.GetProperty("occurrence").GetString(), StringComparison.Ordinal);
        Assert.Equal("open", body.GetProperty("access").GetString());
        Assert.Equal(TimeSpan.FromMinutes(1440), body.GetProperty("endsBy").GetDateTimeOffset() - body.GetProperty("createdAt").GetDateTimeOffset());

        LiveKitRoomSpec spec = Assert.Single(factory.IntegrationRooms.Specs);
        Assert.Equal(Name(factory, id), spec.Name);
        Assert.True(MeetingNames.IsMeetingRoom(spec.Name));
        Assert.Equal((0, 0, 0), (spec.EmptyTimeoutSeconds, spec.DepartureTimeoutSeconds, spec.MaxParticipants));
        Assert.DoesNotContain(id, spec.Metadata, StringComparison.Ordinal); // sealed: participants receive it
        Assert.DoesNotContain("app", spec.Metadata, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SameReference_SameSettings_FindsTheRunningMeeting_OtherSettingsConflict()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        object request = new { reference = "call:42", access = "restricted", startTimeoutSeconds = 120, departureTimeoutSeconds = 15, maxConnections = 8, maxDurationMinutes = 250 };

        using HttpResponseMessage first = await CreateAsync(client, request);
        using HttpResponseMessage again = await CreateAsync(client, request);
        using HttpResponseMessage other = await CreateAsync(client, new { reference = "call:42", access = "open" });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal("/integration/v1/meetings/call%3A42", first.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        JsonElement created = await BodyAsync(first);
        JsonElement found = await BodyAsync(again);
        Assert.Equal("call:42", found.GetProperty("id").GetString());
        Assert.Equal(created.GetProperty("occurrence").GetString(), found.GetProperty("occurrence").GetString());
        Assert.Equal("restricted", found.GetProperty("access").GetString());
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal("urn:meety:reference-conflict", (await BodyAsync(other)).GetProperty("type").GetString());

        LiveKitRoomSpec spec = Assert.Single(factory.IntegrationRooms.Specs);
        Assert.Equal((120, 15, 8), (spec.EmptyTimeoutSeconds, spec.DepartureTimeoutSeconds, spec.MaxParticipants));
    }

    [Fact]
    public async Task AfterTheEnd_TheSameReference_IsANewOccurrence()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);

        string first = (await BodyAsync(await CreateAsync(client, new { reference = "r1" }))).GetProperty("occurrence").GetString()!;
        factory.IntegrationRooms.Vanish(Name(factory, "r1"));
        string second = (await BodyAsync(await CreateAsync(client, new { reference = "r1" }))).GetProperty("occurrence").GetString()!;

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task CreateBefore_InThePast_Is410_AndCreatesNothing()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);

        using HttpResponseMessage late = await CreateAsync(client, new { reference = "late", createBefore = factory.Time.GetUtcNow().AddSeconds(-1) });
        using HttpResponseMessage inTime = await CreateAsync(client, new { reference = "soon", createBefore = factory.Time.GetUtcNow().AddSeconds(30) });

        Assert.Equal(HttpStatusCode.Gone, late.StatusCode);
        Assert.Equal("urn:meety:too-late", (await BodyAsync(late)).GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.Created, inTime.StatusCode);
        Assert.Equal(1, factory.IntegrationRooms.Count);
    }

    [Theory]
    [InlineData("""{"reference":""}""", "reference")]
    [InlineData("""{"reference":"has space"}""", "reference")]
    [InlineData("""{"reference":"."}""", "reference")]
    [InlineData("""{"reference":".."}""", "reference")]
    [InlineData("""{"access":"public"}""", "access")]
    [InlineData("""{"startTimeoutSeconds":0}""", "startTimeoutSeconds")]
    [InlineData("""{"departureTimeoutSeconds":86401}""", "departureTimeoutSeconds")]
    [InlineData("""{"maxConnections":0}""", "maxConnections")]
    [InlineData("""{"maxConnections":11}""", "maxConnections")]
    [InlineData("""{"maxDurationMinutes":1441}""", "maxDurationMinutes")]
    public async Task InvalidField_Is400NamingIt_AndCreatesNothing(string json, string field)
    {
        using MeetyFactory factory = Factory();
        factory.Overrides["Meety:Integration:MaxConnections"] = "10";
        using HttpClient client = IntegrationApiTests.Caller(factory);

        using HttpResponseMessage response = await client.PostAsync(
            new Uri("/integration/v1/meetings", UriKind.Relative), new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement body = await BodyAsync(response);
        Assert.Equal("urn:meety:invalid-meeting", body.GetProperty("type").GetString());
        Assert.Equal(field, body.GetProperty("field").GetString());
        Assert.Equal(0, factory.IntegrationRooms.Count);
    }

    [Fact]
    public async Task IntegrationLimits_Apply_WithoutAsking()
    {
        using MeetyFactory factory = Factory();
        factory.Overrides["Meety:Integration:MaxConnections"] = "10";
        factory.Overrides["Meety:Integrations:0:MaxConnections"] = "6";
        factory.Overrides["Meety:Integrations:0:MaxDurationMinutes"] = "90";
        using HttpClient client = IntegrationApiTests.Caller(factory);

        JsonElement body = await BodyAsync(await CreateAsync(client));

        Assert.Equal(6, Assert.Single(factory.IntegrationRooms.Specs).MaxParticipants);
        Assert.Equal(TimeSpan.FromMinutes(90), body.GetProperty("endsBy").GetDateTimeOffset() - body.GetProperty("createdAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Status_RunningWithConnections_ThenAbsent()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        string occurrence = (await BodyAsync(await CreateAsync(client, new { reference = "call:7", access = "restricted" }))).GetProperty("occurrence").GetString()!;
        factory.IntegrationRooms.Join(Name(factory, "call:7"), "p_AAAAAAAAAAAAAAAAAAAAAA.c_BBBBBBBBBBBBBBBB");
        factory.IntegrationRooms.Join(Name(factory, "call:7"), "not-a-connection-of-meety");

        JsonElement running = await BodyAsync(await StatusAsync(client, "call:7"));
        factory.IntegrationRooms.Vanish(Name(factory, "call:7"));
        using HttpResponseMessage gone = await StatusAsync(client, "call:7");

        Assert.Equal("running", running.GetProperty("state").GetString());
        Assert.Equal(occurrence, running.GetProperty("occurrence").GetString());
        Assert.Equal("known", running.GetProperty("policies").GetString());
        Assert.Equal("restricted", running.GetProperty("access").GetString());
        JsonElement connection = Assert.Single(running.GetProperty("connections").EnumerateArray());
        Assert.Equal("p_AAAAAAAAAAAAAAAAAAAAAA", connection.GetProperty("participant").GetString());
        Assert.Equal("c_BBBBBBBBBBBBBBBB", connection.GetProperty("connection").GetString());
        Assert.Equal(HttpStatusCode.OK, gone.StatusCode);
        JsonElement absent = await BodyAsync(gone);
        Assert.Equal("absent", absent.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, absent.GetProperty("occurrence").ValueKind);
    }

    [Fact]
    public async Task LiveKitDown_Is503_NeverAbsent()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        factory.IntegrationRooms.Unavailable = true;

        using HttpResponseMessage status = await StatusAsync(client, "call:1");
        using HttpResponseMessage list = await client.GetAsync(new Uri("/integration/v1/meetings", UriKind.Relative), Ct);
        using HttpResponseMessage end = await client.DeleteAsync(new Uri("/integration/v1/meetings/call:1", UriKind.Relative), Ct);
        using HttpResponseMessage create = await CreateAsync(client);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[status, list, end, create])
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("urn:meety:media-unavailable", (await BodyAsync(response)).GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task TwoIntegrations_SameReference_TwoMeetings_NeitherSeesTheOther()
    {
        using MeetyFactory factory = Factory();
        IntegrationApiTests.Enable(factory, "other", OtherKey, index: 1);
        using HttpClient app = IntegrationApiTests.Caller(factory);
        using HttpClient other = IntegrationApiTests.Caller(factory, OtherKey);

        await CreateAsync(app, new { reference = "shared" });
        JsonElement statusForOther = await BodyAsync(await StatusAsync(other, "shared"));
        (await other.DeleteAsync(new Uri("/integration/v1/meetings/shared", UriKind.Relative), Ct)).Dispose();
        JsonElement listForOther = await BodyAsync(await other.GetAsync(new Uri("/integration/v1/meetings", UriKind.Relative), Ct));
        await CreateAsync(other, new { reference = "shared" });
        JsonElement listForApp = await BodyAsync(await app.GetAsync(new Uri("/integration/v1/meetings", UriKind.Relative), Ct));

        Assert.Equal("absent", statusForOther.GetProperty("state").GetString());
        Assert.Empty(listForOther.GetProperty("meetings").EnumerateArray());
        Assert.Equal(2, factory.IntegrationRooms.Count);
        Assert.Empty(factory.IntegrationRooms.Deleted);
        Assert.Equal("shared", Assert.Single(listForApp.GetProperty("meetings").EnumerateArray()).GetProperty("id").GetString());
        Assert.NotEqual(Name(factory, "shared"), Name(factory, "shared", "other"));
    }

    [Fact]
    public async Task End_WithItsOccurrence_OrWithout_WithAnotherOccurrence_Nothing()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        string occurrence = (await BodyAsync(await CreateAsync(client, new { reference = "call:9" }))).GetProperty("occurrence").GetString()!;

        using HttpResponseMessage stale = await client.DeleteAsync(new Uri("/integration/v1/meetings/call:9?occurrence=o_older", UriKind.Relative), Ct);
        bool keptAfterStale = factory.IntegrationRooms.Count == 1;
        using HttpResponseMessage exact = await client.DeleteAsync(new Uri($"/integration/v1/meetings/call:9?occurrence={occurrence}", UriKind.Relative), Ct);
        using HttpResponseMessage again = await client.DeleteAsync(new Uri("/integration/v1/meetings/call:9", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NoContent, stale.StatusCode);
        Assert.True(keptAfterStale);
        Assert.Equal(HttpStatusCode.NoContent, exact.StatusCode);
        Assert.Equal(0, factory.IntegrationRooms.Count);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    [Fact]
    public async Task UnreadableMetadata_IsRunning_NotListed_CreationConflicts_EndingWorks()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        factory.IntegrationRooms.Add(new LiveKitRoomSpec(Name(factory, "call:5"), "sealed-by-a-lost-key-ring", 0, 0, 0));

        JsonElement status = await BodyAsync(await StatusAsync(client, "call:5"));
        JsonElement list = await BodyAsync(await client.GetAsync(new Uri("/integration/v1/meetings", UriKind.Relative), Ct));
        using HttpResponseMessage create = await CreateAsync(client, new { reference = "call:5" });
        using HttpResponseMessage end = await client.DeleteAsync(new Uri("/integration/v1/meetings/call:5", UriKind.Relative), Ct);

        Assert.Equal("running", status.GetProperty("state").GetString());
        Assert.Equal("unknown", status.GetProperty("policies").GetString());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("access").ValueKind);
        Assert.Empty(list.GetProperty("meetings").EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, end.StatusCode);
        Assert.Equal(0, factory.IntegrationRooms.Count);
    }

    [Fact]
    public async Task List_LeavesOutRoomsOfOtherForms_AndOtherIntegrations()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        await CreateAsync(client, new { reference = "mine" });
        factory.IntegrationRooms.Add(new LiveKitRoomSpec("r_someOrdinaryMeeting", string.Empty, 0, 0, 0));
        factory.IntegrationRooms.Add(new LiveKitRoomSpec(Name(factory, "theirs", "another"), "x", 0, 0, 0));

        JsonElement list = await BodyAsync(await client.GetAsync(new Uri("/integration/v1/meetings", UriKind.Relative), Ct));

        JsonElement only = Assert.Single(list.GetProperty("meetings").EnumerateArray());
        Assert.Equal("mine", only.GetProperty("id").GetString());
        Assert.Equal(0, only.GetProperty("connections").GetInt32());
    }

    [Fact]
    public async Task ACreationThatRacesAnother_WithTheSameSettings_FindsIt_WithOthers_Conflicts()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        MeetingSeal seal = factory.Services.GetRequiredService<MeetingSeal>();
        MeetingPolicies wanted = new(MeetingAccess.Open, 0, 0, 0, 0);
        factory.IntegrationRooms.BeforeCreate = spec =>
        {
            factory.IntegrationRooms.BeforeCreate = null;
            MeetingPolicies policies = spec.Name == Name(factory, "same") ? wanted : wanted with { Access = MeetingAccess.Restricted };
            string reference = spec.Name == Name(factory, "same") ? "same" : "different";
            factory.IntegrationRooms.Add(spec with { Metadata = seal.Seal(new MeetingRecord("app", reference, policies, factory.Time.GetUtcNow().AddHours(1))) });
        };

        using HttpResponseMessage same = await CreateAsync(client, new { reference = "same" });
        factory.IntegrationRooms.BeforeCreate = spec =>
        {
            factory.IntegrationRooms.BeforeCreate = null;
            factory.IntegrationRooms.Add(spec with { Metadata = seal.Seal(new MeetingRecord("app", "different", wanted with { Access = MeetingAccess.Restricted }, factory.Time.GetUtcNow().AddHours(1))) });
        };
        using HttpResponseMessage different = await CreateAsync(client, new { reference = "different" });

        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, different.StatusCode);
    }

    [Fact]
    public async Task RotatedRoomSecret_RunningMeetingsAreStillFound()
    {
        const string oldSecret = "Old-room-secret-0123456789-abcdefghij";
        const string newSecret = "New-room-secret-0123456789-abcdefghij";
        using MeetyFactory before = Factory();
        before.Overrides["Meety:Integration:RoomSecrets:0"] = oldSecret;
        using HttpClient beforeClient = IntegrationApiTests.Caller(before);
        (await CreateAsync(beforeClient, new { reference = "long" })).Dispose();
        LiveKitRoomSpec running = Assert.Single(before.IntegrationRooms.Specs);

        using MeetyFactory after = Factory();
        after.Overrides["Meety:Integration:RoomSecrets:0"] = newSecret;
        after.Overrides["Meety:Integration:RoomSecrets:1"] = oldSecret;
        using HttpClient afterClient = IntegrationApiTests.Caller(after);
        // The same key ring as before: Data Protection keys survive a restart in production.
        after.IntegrationRooms.Add(running with { Metadata = ResealFor(before, after, running.Metadata) });

        JsonElement status = await BodyAsync(await StatusAsync(afterClient, "long"));
        using HttpResponseMessage again = await CreateAsync(afterClient, new { reference = "long" });

        Assert.Equal("running", status.GetProperty("state").GetString());
        Assert.Equal("known", status.GetProperty("policies").GetString());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, after.IntegrationRooms.Count);
    }

    /// <summary>Two test hosts have two key rings: carry the record over as the same ring would.</summary>
    private static string ResealFor(MeetyFactory from, MeetyFactory to, string metadata)
    {
        Assert.True(from.Services.GetRequiredService<MeetingSeal>().TryOpen(metadata, out MeetingRecord record));
        return to.Services.GetRequiredService<MeetingSeal>().Seal(record);
    }

    [Fact]
    public async Task Sweep_EndsMeetingsAtTheirLatestEnd_UnreadableOnesAfterTheMaximum_AndNothingElse()
    {
        using MeetyFactory factory = Factory();
        factory.Overrides["Meety:Integration:MaxDurationMinutes"] = "120";
        using HttpClient client = IntegrationApiTests.Caller(factory);
        (await CreateAsync(client, new { reference = "short", maxDurationMinutes = 10 })).Dispose();
        (await CreateAsync(client, new { reference = "long" })).Dispose();
        factory.IntegrationRooms.Add(new LiveKitRoomSpec(Name(factory, "lost"), "sealed-by-a-lost-key-ring", 0, 0, 0), factory.Time.GetUtcNow().AddMinutes(-115));
        factory.IntegrationRooms.Add(new LiveKitRoomSpec("r_someone-elses-room", "", 0, 0, 0), factory.Time.GetUtcNow().AddDays(-3));
        IntegrationMeetingSweep sweep = factory.Services.GetRequiredService<IntegrationMeetingSweep>();

        Assert.Equal(0, (await sweep.SweepOnceAsync(Ct)).Ended);
        factory.Time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(2, (await sweep.SweepOnceAsync(Ct)).Ended);

        Assert.Equal([Name(factory, "lost"), Name(factory, "short")], factory.IntegrationRooms.Deleted.Order(StringComparer.Ordinal));
        Assert.Equal("running", (await BodyAsync(await StatusAsync(client, "long"))).GetProperty("state").GetString());
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1600|Ended an integration meeting at its latest end (endsBy)", StringComparison.Ordinal));

        factory.IntegrationRooms.Unavailable = true;
        Assert.Equal(SweepResult.NotListed, await sweep.SweepOnceAsync(Ct));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1601|", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sweep_OneRoomFailing_StillEndsTheOthers_AndEndsItOnceLiveKitRecovers()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        foreach (string reference in new[] { "one", "two", "three" })
        {
            (await CreateAsync(client, new { reference, maxDurationMinutes = 10 })).Dispose();
        }

        string failing = Name(factory, "two");
        factory.IntegrationRooms.FailsToDelete = room => room == failing;
        IntegrationMeetingSweep sweep = factory.Services.GetRequiredService<IntegrationMeetingSweep>();
        factory.Time.Advance(TimeSpan.FromMinutes(12));

        SweepResult first = await sweep.SweepOnceAsync(Ct);
        Assert.Equal((true, 3, 2, 1, 120L), (first.Listed, first.Attempted, first.Ended, first.Failed, (long)first.OldestOverdue.TotalSeconds));
        Assert.Equal(new[] { Name(factory, "one"), Name(factory, "three") }.Order(StringComparer.Ordinal), factory.IntegrationRooms.Deleted.Order(StringComparer.Ordinal));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1606|", StringComparison.Ordinal));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1608|Integration meetings past their end: 3 found, 2 ended, 1 failed, the most overdue by 120 s", StringComparison.Ordinal));

        factory.IntegrationRooms.FailsToDelete = null;
        SweepResult again = await sweep.SweepOnceAsync(Ct);
        Assert.Equal((1, 1, 0), (again.Attempted, again.Ended, again.Failed));
        Assert.Equal(0, factory.IntegrationRooms.Count);
    }

    [Fact]
    public async Task Sweep_FailingForEveryRoom_StopsAfterAFewInARow()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        for (int index = 0; index < 5; index++)
        {
            (await CreateAsync(client, new { reference = $"m{index}", maxDurationMinutes = 10 })).Dispose();
        }

        factory.IntegrationRooms.FailsToDelete = _ => true;
        factory.Time.Advance(TimeSpan.FromMinutes(11));

        SweepResult result = await factory.Services.GetRequiredService<IntegrationMeetingSweep>().SweepOnceAsync(Ct);

        Assert.Equal((IntegrationMeetingSweep.FailuresInARow, 0, IntegrationMeetingSweep.FailuresInARow), (result.Attempted, result.Ended, result.Failed));
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1607|", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sweep_ReadsEachRoomAgain_AReplacedOccurrenceWithALaterEndStays()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        (await CreateAsync(client, new { reference = "again", maxDurationMinutes = 10 })).Dispose();
        factory.Time.Advance(TimeSpan.FromMinutes(11));
        // Between the listing and the deletion the meeting ended and was created again.
        factory.IntegrationRooms.BeforeRead = _ =>
        {
            factory.IntegrationRooms.BeforeRead = null;
            factory.IntegrationRooms.Vanish(Name(factory, "again"));
            CreateAsync(client, new { reference = "again", maxDurationMinutes = 10 }).GetAwaiter().GetResult().Dispose();
        };

        SweepResult result = await factory.Services.GetRequiredService<IntegrationMeetingSweep>().SweepOnceAsync(Ct);

        Assert.Equal((1, 0, 0), (result.Attempted, result.Ended, result.Failed));
        Assert.Empty(factory.IntegrationRooms.Deleted);
        Assert.Equal("running", (await BodyAsync(await StatusAsync(client, "again"))).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Sweep_Cancelled_StopsWithoutDeletingMore()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        (await CreateAsync(client, new { reference = "a", maxDurationMinutes = 10 })).Dispose();
        (await CreateAsync(client, new { reference = "b", maxDurationMinutes = 10 })).Dispose();
        factory.Time.Advance(TimeSpan.FromMinutes(11));
        using CancellationTokenSource stopping = new();
        factory.IntegrationRooms.BeforeRead = _ => stopping.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            factory.Services.GetRequiredService<IntegrationMeetingSweep>().SweepOnceAsync(stopping.Token));

        Assert.Empty(factory.IntegrationRooms.Deleted);
    }
}
