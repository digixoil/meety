using System.Diagnostics;
using System.Net;
using System.Text;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Meety.UnitTests;

/// <summary>How the RoomService client treats answers that are not what the pinned LiveKit sends.</summary>
public sealed class LiveKitRoomClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LiveKitRoomClient Client(string body, string contentType = "application/json", HttpStatusCode status = HttpStatusCode.OK) =>
        Client(new Answer(body, contentType, status));

    private static LiveKitRoomClient Client(HttpMessageHandler handler)
    {
        IOptions<MeetyOptions> options = Options.Create(new MeetyOptions
        {
            LiveKit = new LiveKitOptions { ApiUrl = "http://livekit:7880", ApiKey = "key", ApiSecret = new string('s', 40) },
        });
        HttpClient http = new(handler);
        return new LiveKitRoomClient(http, new LiveKitAccessTokens(options, TimeProvider.System), options, MetricsProbe.Unobserved, NullLogger<LiveKitRoomClient>.Instance);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("{\"rooms\": 42}")]
    [InlineData("{\"rooms\": [{\"name\": \"r\", \"num_participants\": \"many\"}]}")]
    public async Task UnreadableResponses_CountAsLiveKitUnavailable(string body)
    {
        LiveKitRoomClient client = Client(body);

        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => client.CountRoomsAsync(Ct));
        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => client.RoomExistsAsync("r", Ct));
        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => client.GetOccupancyAsync("r", Ct));
    }

    [Fact]
    public async Task NonJsonContentType_CountsAsLiveKitUnavailable()
    {
        LiveKitRoomClient client = Client("<html>proxy error</html>", "text/html");

        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => client.CountRoomsAsync(Ct));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"rooms\": []}")]
    public async Task EmptyRoomLists_AreValid(string body)
    {
        LiveKitRoomClient client = Client(body);

        Assert.Equal(0, await client.CountRoomsAsync(Ct));
        Assert.False(await client.RoomExistsAsync("r", Ct));
        Assert.Null(await client.GetOccupancyAsync("r", Ct));
    }

    [Fact]
    public async Task ARoomList_IsRead()
    {
        LiveKitRoomClient client = Client("{\"rooms\": [{\"name\": \"r\", \"num_participants\": 2, \"max_participants\": 10}]}");

        Assert.Equal(1, await client.CountRoomsAsync(Ct));
        Assert.True(await client.RoomExistsAsync("r", Ct));
        Assert.Equal(new RoomOccupancy(2, 10), await client.GetOccupancyAsync("r", Ct));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"rooms\": [null]}")]
    [InlineData("{\"rooms\": [{\"num_participants\": 1}]}")]
    [InlineData("{\"rooms\": [{\"name\": \"\"}]}")]
    [InlineData("{\"rooms\": [{\"name\": \"r\", \"num_participants\": -1}]}")]
    [InlineData("{\"rooms\": [{\"name\": \"r\", \"max_participants\": -5}]}")]
    public async Task InvalidRoomLists_FailClosed_NeverCountAsNoRooms(string body)
    {
        LiveKitRoomClient client = Client(body);

        LiveKitUnavailableException error = await Assert.ThrowsAsync<LiveKitUnavailableException>(() => client.CountRoomsAsync(Ct));
        Assert.Equal(LiveKitFailure.InvalidResponse, error.Failure);
        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => client.RoomExistsAsync("r", Ct));
        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => client.GetOccupancyAsync("r", Ct));
    }

    [Fact]
    public async Task Calls_AreNamedInTheTrace_WithTheirOutcome()
    {
        using ActivitySource test = new("Meety.UnitTests.LiveKitTrace");
        List<Activity> spans = [];
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name is "Meety.Server" or "Meety.UnitTests.LiveKitTrace",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        using Activity parent = test.StartActivity("test")!;
        listener.ActivityStopped = span =>
        {
            if (span.TraceId == parent.TraceId)
            {
                lock (spans)
                {
                    spans.Add(span);
                }
            }
        };

        await Client("{\"sid\": \"RM_x\", \"name\": \"r\", \"empty_timeout\": 300}").CreateRoomAsync("r", Ct);
        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => Client("{}", status: HttpStatusCode.BadGateway).CountRoomsAsync(Ct));

        Assert.Contains(spans, span => span.OperationName == "meety.livekit.CreateRoom" && Equals(span.GetTagItem("meety.outcome"), "ok"));
        Assert.Contains(spans, span => span.OperationName == "meety.livekit.ListRooms" && Equals(span.GetTagItem("meety.outcome"), "server_error")
            && span.Status == ActivityStatusCode.Error);
    }

    [Fact]
    public async Task CreateRoom_AnswerNamingTheRoom_Succeeds()
    {
        await Client("{\"sid\": \"RM_x\", \"name\": \"r\", \"empty_timeout\": 300}").CreateRoomAsync("r", Ct);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"name\": \"other\"}")]
    [InlineData("<html>login</html>")]
    public async Task CreateRoom_SuccessWithoutTheRoom_IsInvalidNotCreated(string body)
    {
        LiveKitUnavailableException error = await Assert.ThrowsAsync<LiveKitUnavailableException>(() => Client(body).CreateRoomAsync("r", Ct));

        Assert.Equal(LiveKitFailure.InvalidResponse, error.Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, LiveKitFailure.Refused)]
    [InlineData(HttpStatusCode.NotFound, LiveKitFailure.Refused)]
    [InlineData(HttpStatusCode.Found, LiveKitFailure.Refused)]
    [InlineData(HttpStatusCode.RequestTimeout, LiveKitFailure.ServerError)]
    [InlineData(HttpStatusCode.InternalServerError, LiveKitFailure.ServerError)]
    [InlineData(HttpStatusCode.BadGateway, LiveKitFailure.ServerError)]
    [InlineData(HttpStatusCode.GatewayTimeout, LiveKitFailure.ServerError)]
    public async Task ErrorStatuses_SayWhetherTheCallMayHaveTakenEffect(HttpStatusCode status, LiveKitFailure expected)
    {
        LiveKitUnavailableException error = await Assert.ThrowsAsync<LiveKitUnavailableException>(
            () => Client("{}", status: status).CreateRoomAsync("r", Ct));

        Assert.Equal(expected, error.Failure);
    }

    [Fact]
    public async Task NoConnection_IsUnreachable()
    {
        LiveKitUnavailableException error = await Assert.ThrowsAsync<LiveKitUnavailableException>(
            () => Client(new Refusing()).CreateRoomAsync("r", Ct));

        Assert.Equal(LiveKitFailure.Unreachable, error.Failure);
    }

    private sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("simulated: connection refused");
    }

    private sealed class Answer(string body, string contentType, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, contentType),
            });
    }
}
