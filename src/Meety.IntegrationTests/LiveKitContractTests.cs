using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Meety.Server.Api;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Meety.IntegrationTests;

/// <summary>The LiveKit boundary against a real server of the pinned version: room API calls,
/// token acceptance, room expiry and non-recreation (no mocks).</summary>
public sealed class LiveKitContractTests(LiveKitServer server) : IClassFixture<LiveKitServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IOptions<MeetyOptions> Options(string? secret = null, string? apiUrl = null) =>
        Microsoft.Extensions.Options.Options.Create(new MeetyOptions
        {
            PublicBaseUrl = "https://meet.example.test",
            LiveKit = new LiveKitOptions
            {
                PublicUrl = "wss://rtc.example.test",
                ApiUrl = apiUrl ?? server.ApiUrl,
                ApiKey = server.ApiKey,
                ApiSecret = secret ?? server.ApiSecret,
            },
        });

    private LiveKitAccessTokens Tokens(string? secret = null) => new(Options(secret), TimeProvider.System);

    private LiveKitRoomClient Client(HttpClient http, string? secret = null, string? apiUrl = null) =>
        new(http, Tokens(secret), Options(secret, apiUrl), Metrics, NullLogger<LiveKitRoomClient>.Instance);

    private static readonly MeetyMetrics Metrics = new(
        new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>(), new UpstreamAdmission());

    private async Task<HttpStatusCode> ValidateAsync(HttpClient http, string token)
    {
        using HttpResponseMessage response = await http.GetAsync(new Uri($"{server.ApiUrl}/rtc/validate?access_token={token}"), Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task CreateRoom_ThenExists_WithServerConfiguredLimits()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        string key = InvitationKey.Create();

        await Client(http).CreateRoomAsync(key, Ct);

        Assert.True(await Client(http).RoomExistsAsync(key, Ct));
        using HttpRequestMessage list = new(HttpMethod.Post, $"{server.ApiUrl}/twirp/livekit.RoomService/ListRooms")
        {
            Content = new StringContent($$"""{"names":["{{key}}"]}""", Encoding.UTF8, "application/json"),
        };
        list.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Tokens().CreateAdminToken());
        using HttpResponseMessage response = await http.SendAsync(list, Ct);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        JsonElement room = body.RootElement.GetProperty("rooms")[0];
        Assert.Equal(LiveKitServer.MaxParticipants, room.GetProperty("max_participants").GetInt32());
        Assert.Equal(LiveKitServer.EmptyTimeoutSeconds, room.GetProperty("empty_timeout").GetInt32());
    }

    [Fact]
    public async Task CreateRoom_SameNameTwice_IsIdempotent()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        string key = InvitationKey.Create();

        await Client(http).CreateRoomAsync(key, Ct);
        await Client(http).CreateRoomAsync(key, Ct);

        Assert.True(await Client(http).RoomExistsAsync(key, Ct));
    }

    [Fact]
    public async Task Occupancy_OfANewRoom_IsEmptyWithTheServerLimit_AndNullWhenMissing()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        string key = InvitationKey.Create();
        await Client(http).CreateRoomAsync(key, Ct);

        RoomOccupancy? occupancy = await Client(http).GetOccupancyAsync(key, Ct);

        Assert.Equal(new RoomOccupancy(0, LiveKitServer.MaxParticipants), occupancy);
        Assert.False(occupancy!.IsFull);
        Assert.Null(await Client(http).GetOccupancyAsync(InvitationKey.Create(), Ct));
    }

    [Fact]
    public async Task HasParticipant_NobodyInside_OrNoSuchRoom_IsFalse()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        string key = InvitationKey.Create();
        await Client(http).CreateRoomAsync(key, Ct);

        // LiveKit answers this only for a token that names the room. With somebody inside: src/Meety.E2E.
        Assert.False(await Client(http).HasParticipantAsync(key, "p_nobody", Ct));
        Assert.False(await Client(http).HasParticipantAsync(InvitationKey.Create(), "p_nobody", Ct));
    }

    [Fact]
    public async Task CountRooms_IncludesACreatedRoom()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        int before = await Client(http).CountRoomsAsync(Ct);

        await Client(http).CreateRoomAsync(InvitationKey.Create(), Ct);

        Assert.True(await Client(http).CountRoomsAsync(Ct) >= before + 1);
    }

    [Fact]
    public async Task RoomExists_NeverCreated_IsFalse()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();

        Assert.False(await Client(http).RoomExistsAsync(InvitationKey.Create(), Ct));
    }

    [Fact]
    public async Task JoinToken_ExistingRoom_IsAccepted()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        string key = InvitationKey.Create();
        await Client(http).CreateRoomAsync(key, Ct);

        Assert.Equal(HttpStatusCode.OK, await ValidateAsync(http, Tokens().CreateJoinToken(key, Guid.NewGuid().ToString(), "Alice")));
    }

    [Fact]
    public async Task JoinToken_MissingRoom_IsRejectedAndCreatesNothing()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        string key = InvitationKey.Create();

        Assert.Equal(HttpStatusCode.NotFound, await ValidateAsync(http, Tokens().CreateJoinToken(key, Guid.NewGuid().ToString(), "Alice")));
        Assert.False(await Client(http).RoomExistsAsync(key, Ct));
    }

    [Fact]
    public async Task JoinToken_SignedWithAnotherSecret_IsRejected()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        string key = InvitationKey.Create();
        await Client(http).CreateRoomAsync(key, Ct);

        string forged = Tokens("another-secret-0123456789-0123456789-01").CreateJoinToken(key, Guid.NewGuid().ToString(), "Mallory");

        Assert.Equal(HttpStatusCode.Unauthorized, await ValidateAsync(http, forged));
    }

    [Fact]
    public async Task Room_NeverJoined_ExpiresAndOldTokenDoesNotRecreateIt()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        string key = InvitationKey.Create();
        await Client(http).CreateRoomAsync(key, Ct);
        string token = Tokens().CreateJoinToken(key, Guid.NewGuid().ToString(), "Alice");

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(LiveKitServer.EmptyTimeoutSeconds + 30);
        while (await Client(http).RoomExistsAsync(key, Ct))
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "room did not expire in time");
            await Task.Delay(500, Ct);
        }

        Assert.Equal(HttpStatusCode.NotFound, await ValidateAsync(http, token));
        Assert.False(await Client(http).RoomExistsAsync(key, Ct));
    }

    [Fact]
    public async Task ScheduledRoom_ClosesAndStartsAgainUnderItsName_OldTokenDoesNotRecreateIt()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        string room = new ScheduledMeeting(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16),
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1)).RoomName;
        await Client(http).CreateRoomAsync(room, Ct);
        string token = Tokens().CreateJoinToken(room, Guid.NewGuid().ToString(), "Alice");
        Assert.Equal(HttpStatusCode.OK, await ValidateAsync(http, token));

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(LiveKitServer.EmptyTimeoutSeconds + 30);
        while (await Client(http).RoomExistsAsync(room, Ct))
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "room did not expire in time");
            await Task.Delay(500, Ct);
        }

        // A media token issued before the room closed cannot bring it back (auto_create is off).
        Assert.Equal(HttpStatusCode.NotFound, await ValidateAsync(http, token));
        Assert.False(await Client(http).RoomExistsAsync(room, Ct));

        // Within its period Meety starts it again under the same name; the old token then works again
        // for its remaining join window, as for any room of that name.
        await Client(http).CreateRoomAsync(room, Ct);
        Assert.True(await Client(http).RoomExistsAsync(room, Ct));
    }

    [Fact]
    public async Task RoomClient_WrongSecret_ThrowsUnavailable()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();

        await Assert.ThrowsAsync<LiveKitUnavailableException>(() =>
            Client(http, secret: "wrong-secret-0123456789-0123456789-0123").RoomExistsAsync(InvitationKey.Create(), Ct));
    }

    [Fact]
    public async Task IntegrationRoom_CreatedWithItsSettings_RepeatKeepsTheFirst_ThenListedAndDeleted()
    {
        server.SkipIfUnavailable();
        using HttpClient http = new();
        LiveKitRoomClient rooms = Client(http);
        string name = "i_" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

        LiveKitRoom created = await rooms.CreateAsync(new LiveKitRoomSpec(name, "first", 30, 20, 4), Ct);
        Assert.Equal(name, created.Name);
        Assert.StartsWith("RM_", created.Sid, StringComparison.Ordinal);
        Assert.Equal("first", created.Metadata);
        Assert.Equal(4, created.MaxParticipants);

        // A creation for a running room changes nothing and answers with that room.
        LiveKitRoom again = await rooms.CreateAsync(new LiveKitRoomSpec(name, "second", 60, 60, 8), Ct);
        Assert.Equal((created.Sid, "first"), (again.Sid, again.Metadata));

        LiveKitRoom listed = Assert.Single(await rooms.ListRoomsAsync([name], Ct));
        Assert.Equal((created.Sid, "first", 0), (listed.Sid, listed.Metadata, listed.Participants));
        Assert.Contains(await rooms.ListRoomsAsync([], Ct), room => room.Name == name);
        using (JsonDocument raw = await RawRoomAsync(http, name))
        {
            JsonElement room = raw.RootElement.GetProperty("rooms")[0];
            Assert.Equal((30, 20), (room.GetProperty("empty_timeout").GetInt32(), room.GetProperty("departure_timeout").GetInt32()));
        }

        Assert.Empty(await rooms.ParticipantsAsync(name, Ct));
        await rooms.RemoveParticipantAsync(name, "p_nobody.c_nobody", Ct);

        await rooms.DeleteAsync(name, Ct);
        Assert.Empty(await rooms.ListRoomsAsync([name], Ct));
        await rooms.DeleteAsync(name, Ct);
        Assert.Empty(await rooms.ParticipantsAsync(name, Ct));
    }

    private async Task<JsonDocument> RawRoomAsync(HttpClient http, string name)
    {
        using HttpRequestMessage list = new(HttpMethod.Post, $"{server.ApiUrl}/twirp/livekit.RoomService/ListRooms")
        {
            Content = new StringContent($$"""{"names":["{{name}}"]}""", Encoding.UTF8, "application/json"),
        };
        list.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Tokens().CreateAdminToken());
        using HttpResponseMessage response = await http.SendAsync(list, Ct);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task RoomClient_Unreachable_ThrowsUnavailable()
    {
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(2) };

        await Assert.ThrowsAsync<LiveKitUnavailableException>(() =>
            Client(http, apiUrl: "http://127.0.0.1:1").CreateRoomAsync(InvitationKey.Create(), Ct));
    }
}
