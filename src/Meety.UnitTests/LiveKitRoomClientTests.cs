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

    private static LiveKitRoomClient Client(string body, string contentType = "application/json")
    {
        IOptions<MeetyOptions> options = Options.Create(new MeetyOptions
        {
            LiveKit = new LiveKitOptions { ApiUrl = "http://livekit:7880", ApiKey = "key", ApiSecret = new string('s', 40) },
        });
        HttpClient http = new(new Answer(body, contentType));
        return new LiveKitRoomClient(http, new LiveKitAccessTokens(options, TimeProvider.System), options, NullLogger<LiveKitRoomClient>.Instance);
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

    private sealed class Answer(string body, string contentType) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, contentType),
            });
    }
}
