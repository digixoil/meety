using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Meety.Server.Integrations;
using Meety.Server.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.IntegrationTests;

/// <summary>Notifications built from LiveKit's webhooks: the three types and their reasons, the
/// signature, one notification per LiveKit event, retries and refusals, nothing for meetings that
/// are not the integration's, and nothing of LiveKit's payload passed on or logged.</summary>
public sealed class IntegrationNotificationTests
{
    private const string Receiver = "https://app.example.test/meety/notifications";
    private const string Secret = "Nt4kQ8vR2xZ6mB1cW9eY3uH7jL5pA0sD";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The application's endpoint: what arrives, answered with the statuses queued.</summary>
    private sealed class FakeReceiver : HttpMessageHandler
    {
        public Channel<(string Signature, string Body)> Received { get; } = Channel.CreateUnbounded<(string, string)>();

        public Queue<HttpStatusCode> Answers { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(Receiver, request.RequestUri!.ToString());
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            await Received.Writer.WriteAsync((request.Headers.GetValues(IntegrationNotifications.SignatureHeader).Single(), body), cancellationToken);
            HttpStatusCode status;
            lock (Answers)
            {
                status = Answers.Count > 0 ? Answers.Dequeue() : HttpStatusCode.NoContent;
            }

            return new HttpResponseMessage(status);
        }

        public async Task<(string Signature, JsonElement Body)> NextAsync()
        {
            (string signature, string body) = await Received.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);
            using JsonDocument parsed = JsonDocument.Parse(body);
            return (signature, parsed.RootElement.Clone());
        }

        public async Task NothingMoreAsync()
        {
            await Task.Delay(300, Ct);
            Assert.False(Received.Reader.TryRead(out _));
        }
    }

    private static MeetyFactory Factory(FakeReceiver receiver)
    {
        MeetyFactory factory = new();
        IntegrationApiTests.Enable(factory);
        factory.Overrides["Meety:Integrations:0:NotificationUrl"] = Receiver;
        factory.Overrides["Meety:Integrations:0:NotificationSecret"] = Secret;
        factory.Overrides["Meety:Integrations:0:NotificationKeyId"] = "k2";
        factory.Overrides["Meety:Observability:LiveKitWebhooks"] = "true";
        factory.ExtraServices = services => services.AddHttpClient(IntegrationNotifications.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => receiver);
        return factory;
    }

    private static async Task<LiveKitRoom> CreateAsync(MeetyFactory factory, HttpClient client, string reference)
    {
        (await client.PostAsJsonAsync(new Uri("/integration/v1/meetings", UriKind.Relative), new { reference }, Ct)).EnsureSuccessStatusCode();
        string name = factory.Services.GetRequiredService<MeetingNames>().For("app", reference);
        return Assert.Single(await factory.IntegrationRooms.ListRoomsAsync([name], Ct));
    }

    private static string Event(string name, LiveKitRoom room, string id, string? identity = null, string? reason = null, string? endReason = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["event"] = name,
            ["id"] = id,
            ["createdAt"] = "1766000000",
            ["roomEndReason"] = endReason,
            ["room"] = new Dictionary<string, object?>
            {
                ["name"] = room.Name,
                ["sid"] = room.Sid,
                ["metadata"] = room.Metadata,
                ["turnPassword"] = "turn-password-never-passed-on",
            },
            ["participant"] = identity is null ? null : new Dictionary<string, object?>
            {
                ["identity"] = identity,
                ["name"] = "Alice Berg",
                ["joinedAt"] = "1765999990",
                ["disconnectReason"] = reason,
            },
        });

    private static Task<HttpResponseMessage> SendAsync(MeetyFactory factory, string body) =>
        DiagnosticsTests.PostWebhookAsync(factory.CreateClient(), body, MeetyFactory.LiveKitApiSecret);

    [Fact]
    public async Task Joined_IsSignedAndCarriesTheConnection_OncePerLiveKitEvent()
    {
        FakeReceiver receiver = new();
        using MeetyFactory factory = Factory(receiver);
        using HttpClient client = IntegrationApiTests.Caller(factory);
        LiveKitRoom room = await CreateAsync(factory, client, "call:1");
        const string identity = "p_AAAAAAAAAAAAAAAAAAAAAA.c_BBBBBBBBBBBBBBBB";

        string joined = Event("participant_joined", room, "EV_join1", identity);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(factory, joined)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(factory, joined)).StatusCode); // LiveKit's retry

        (string signature, JsonElement body) = await receiver.NextAsync();
        await receiver.NothingMoreAsync();
        Assert.Equal("connection.joined", body.GetProperty("type").GetString());
        Assert.StartsWith("n_", body.GetProperty("id").GetString(), StringComparison.Ordinal);
        Assert.Equal("call:1", body.GetProperty("meeting").GetString());
        Assert.Equal(MeetingNames.Occurrence(room.Sid), body.GetProperty("occurrence").GetString());
        Assert.Equal(("p_AAAAAAAAAAAAAAAAAAAAAA", "c_BBBBBBBBBBBBBBBB"), (body.GetProperty("participant").GetString(), body.GetProperty("connection").GetString()));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1765999990), body.GetProperty("joinedAt").GetDateTimeOffset());
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1766000000), body.GetProperty("occurredAt").GetDateTimeOffset());
        Assert.False(body.TryGetProperty("reason", out _));

        // The receiver's check: HMAC-SHA256 over "t.body" with the shared secret, t within five minutes.
        Dictionary<string, string> parts = signature.Split(',').Select(part => part.Split('=', 2)).ToDictionary(part => part[0], part => part[1]);
        Assert.Equal("k2", parts["k"]);
        Assert.True(Math.Abs(long.Parse(parts["t"], System.Globalization.CultureInfo.InvariantCulture) - factory.Time.GetUtcNow().ToUnixTimeSeconds()) <= 1);
        string raw = body.GetRawText();
        byte[] expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes($"{parts["t"]}.{raw}"));
        Assert.Equal(Convert.ToHexStringLower(expected), parts["v1"]);

        Assert.DoesNotContain("turn-password", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Alice", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(factory.Logs.Records, record => record.Contains("turn-password", StringComparison.Ordinal) || record.Contains("call:1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("participant_left", "CLIENT_INITIATED", null, "connection.left", "left")]
    [InlineData("participant_left", "PARTICIPANT_REMOVED", null, "connection.left", "removed")]
    [InlineData("participant_left", "DUPLICATE_IDENTITY", null, "connection.left", "replaced")]
    [InlineData("participant_left", "ROOM_DELETED", null, "connection.left", "ended")]
    [InlineData("participant_left", "CONNECTION_TIMEOUT", null, "connection.left", "lost")]
    [InlineData("participant_left", "SOMETHING_NEW", null, "connection.left", "unknown")]
    [InlineData("participant_connection_aborted", null, null, "connection.left", "lost")]
    [InlineData("room_finished", null, "ROOM_END_API_DELETE", "meeting.ended", "deleted")]
    [InlineData("room_finished", null, "ROOM_END_IDLE_TIMEOUT", "meeting.ended", "idle")]
    [InlineData("room_finished", null, "ROOM_END_SERVER_SHUTDOWN", "meeting.ended", "shutdown")]
    [InlineData("room_finished", null, null, "meeting.ended", "unknown")]
    public async Task LeftAndEnded_SayWhy(string name, string? reason, string? endReason, string type, string expected)
    {
        FakeReceiver receiver = new();
        using MeetyFactory factory = Factory(receiver);
        using HttpClient client = IntegrationApiTests.Caller(factory);
        LiveKitRoom room = await CreateAsync(factory, client, "call:2");
        string? identity = name.StartsWith("participant_", StringComparison.Ordinal) ? "p_AAAAAAAAAAAAAAAAAAAAAA.c_BBBBBBBBBBBBBBBB" : null;

        (await SendAsync(factory, Event(name, room, "EV_" + name + reason + endReason, identity, reason, endReason))).Dispose();

        JsonElement body = (await receiver.NextAsync()).Body;
        Assert.Equal((type, expected), (body.GetProperty("type").GetString(), body.GetProperty("reason").GetString()));
        Assert.Equal(type == "meeting.ended", !body.TryGetProperty("connection", out _));
    }

    [Fact]
    public async Task Delivery_IsRetriedOnFailure_AndDroppedOnARefusal()
    {
        FakeReceiver receiver = new();
        using MeetyFactory factory = Factory(receiver);
        using HttpClient client = IntegrationApiTests.Caller(factory);
        LiveKitRoom room = await CreateAsync(factory, client, "call:3");
        factory.Services.GetRequiredService<IntegrationNotifications>().RetryDelays = [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10)];
        receiver.Answers.Enqueue(HttpStatusCode.InternalServerError);
        receiver.Answers.Enqueue(HttpStatusCode.TooManyRequests);

        (await SendAsync(factory, Event("room_finished", room, "EV_end3", endReason: "ROOM_END_API_DELETE"))).Dispose();
        string[] ids = [(await receiver.NextAsync()).Body.GetProperty("id").GetString()!, (await receiver.NextAsync()).Body.GetProperty("id").GetString()!,
            (await receiver.NextAsync()).Body.GetProperty("id").GetString()!];
        Assert.Single(ids.Distinct());
        await receiver.NothingMoreAsync();

        receiver.Answers.Enqueue(HttpStatusCode.BadRequest);
        (await SendAsync(factory, Event("participant_joined", room, "EV_join3", "p_AAAAAAAAAAAAAAAAAAAAAA.c_CCCCCCCCCCCCCCCC"))).Dispose();
        await receiver.NextAsync();
        await receiver.NothingMoreAsync();
        Assert.Contains(factory.Logs.Records, record => record.Contains("|1604|Notification connection.joined dropped after 1 attempts (status 400)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OtherRoomsAndIdentities_AndIntegrationsWithoutNotifications_GetNothing()
    {
        FakeReceiver receiver = new();
        using MeetyFactory factory = Factory(receiver);
        IntegrationApiTests.Enable(factory, "quiet", "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX", index: 1);
        using HttpClient client = IntegrationApiTests.Caller(factory);
        using HttpClient quiet = IntegrationApiTests.Caller(factory, "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX");
        LiveKitRoom mine = await CreateAsync(factory, client, "call:4");
        (await quiet.PostAsJsonAsync(new Uri("/integration/v1/meetings", UriKind.Relative), new { reference = "call:4" }, Ct)).EnsureSuccessStatusCode();
        LiveKitRoom theirs = Assert.Single(await factory.IntegrationRooms.ListRoomsAsync([factory.Services.GetRequiredService<MeetingNames>().For("quiet", "call:4")], Ct));
        LiveKitRoom unreadable = mine with { Metadata = "sealed-by-a-lost-key-ring" };
        LiveKitRoom ordinary = mine with { Name = "r_abc" };

        foreach (string body in (string[])[
            Event("room_finished", theirs, "EV_a"), Event("room_finished", unreadable, "EV_b"), Event("room_finished", ordinary, "EV_c"),
            Event("participant_joined", mine, "EV_d", "some-browser-visitor"), Event("track_published", mine, "EV_e", "p_AAAAAAAAAAAAAAAAAAAAAA.c_BBBBBBBBBBBBBBBB")])
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(factory, body)).StatusCode);
        }

        await receiver.NothingMoreAsync();
    }
}
