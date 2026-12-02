using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meety.Server.Conferences;

namespace Meety.IntegrationTests;

public sealed class ConferenceApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> NamedClientAsync(MeetyFactory factory, string name = "Alice")
    {
        HttpClient client = factory.CreateBrowserClient();
        using HttpResponseMessage response = await client.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = name }, Ct);
        response.EnsureSuccessStatusCode();
        return client;
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client) =>
        client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct);

    private static async Task<string> CreatedKeyAsync(HttpClient client)
    {
        using HttpResponseMessage response = await CreateAsync(client);
        response.EnsureSuccessStatusCode();
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.GetProperty("key").GetString()!;
    }

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;
    }

    [Fact]
    public async Task Create_WithName_Returns201WithCanonicalKeyAndInvitationUrl()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);

        using HttpResponseMessage response = await CreateAsync(client);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        string key = body.RootElement.GetProperty("key").GetString()!;

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(InvitationKey.IsCanonical(key));
        Assert.Equal($"{MeetyFactory.PublicOrigin}/conference/{key}", body.RootElement.GetProperty("url").GetString());
        Assert.Equal($"/api/conferences/{key}", response.Headers.Location?.OriginalString);
        Assert.True(factory.Rooms.Contains(RoomName.For(key)));
        Assert.False(factory.Rooms.Contains(key));
    }

    [Fact]
    public async Task Create_InvitationUrlIgnoresTheRequestHost()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/conferences");
        request.Headers.Host = "evil.example";

        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.DoesNotContain("evil.example", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_WithoutName_Returns400NameRequired()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage response = await CreateAsync(client);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("urn:meety:display-name-required", await ProblemTypeAsync(response));
        Assert.Equal(0, factory.Rooms.Calls);
    }

    [Fact]
    public async Task Create_CrossOrigin_Returns403WithoutCreatingARoom()
    {
        using MeetyFactory factory = new();
        using HttpClient named = await NamedClientAsync(factory);
        named.DefaultRequestHeaders.Remove("Origin");
        named.DefaultRequestHeaders.Add("Origin", "https://evil.example");

        using HttpResponseMessage response = await CreateAsync(named);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, factory.Rooms.Calls);
    }

    [Fact]
    public async Task Get_ExistingConference_Returns200()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(client);

        using HttpResponseMessage response = await client.GetAsync(new Uri($"/api/conferences/{key}", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Get_EndedConference_Returns404()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(client);
        factory.Rooms.Remove(RoomName.For(key));

        using HttpResponseMessage response = await client.GetAsync(new Uri($"/api/conferences/{key}", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("urn:meety:conference-not-found", await ProblemTypeAsync(response));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAB")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Get_NonCanonicalKey_Returns404WithoutAskingLiveKit(string key)
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri($"/api/conferences/{key}", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, factory.Rooms.Calls);
    }

    [Fact]
    public async Task Join_ExistingConference_ReturnsScopedTokenAndNoStore()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory, "Alice");
        string key = await CreatedKeyAsync(client);

        using HttpResponseMessage response = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        JsonElement root = body.RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(MeetyFactory.LiveKitPublicUrl, root.GetProperty("serverUrl").GetString());
        Assert.Equal("Alice", root.GetProperty("displayName").GetString());
        string participantId = root.GetProperty("participantId").GetString()!;
        Assert.True(Guid.TryParse(participantId, out _));

        using JsonDocument token = TestJwt.Payload(root.GetProperty("accessToken").GetString()!);
        Assert.Equal(participantId, token.RootElement.GetProperty("sub").GetString());
        Assert.Equal("Alice", token.RootElement.GetProperty("name").GetString());
        JsonElement video = token.RootElement.GetProperty("video");
        Assert.Equal(RoomName.For(key), video.GetProperty("room").GetString());
        Assert.DoesNotContain(key, root.GetProperty("accessToken").GetString()!, StringComparison.Ordinal);
        Assert.False(video.TryGetProperty("roomCreate", out _));
        Assert.False(video.TryGetProperty("roomAdmin", out _));
        Assert.False(video.GetProperty("canPublishData").GetBoolean());
    }

    [Fact]
    public async Task Join_TwiceSameVisitor_GetsDistinctParticipantIds()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(client);

        string first = await ParticipantIdAsync(client, key);
        string second = await ParticipantIdAsync(client, key);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task Join_SecondVisitorWithSameName_IsAllowed()
    {
        using MeetyFactory factory = new();
        using HttpClient alice = await NamedClientAsync(factory, "Sam");
        using HttpClient other = await NamedClientAsync(factory, "Sam");
        string key = await CreatedKeyAsync(alice);

        Assert.NotEqual(await ParticipantIdAsync(alice, key), await ParticipantIdAsync(other, key));
    }

    [Fact]
    public async Task Join_WithoutName_Returns400()
    {
        using MeetyFactory factory = new();
        using HttpClient creator = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(creator);
        using HttpClient anonymous = factory.CreateBrowserClient();

        using HttpResponseMessage response = await anonymous.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("urn:meety:display-name-required", await ProblemTypeAsync(response));
    }

    [Fact]
    public async Task Join_EndedConference_Returns404AndIssuesNoToken()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(client);
        factory.Rooms.Remove(RoomName.For(key));

        using HttpResponseMessage response = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("accessToken", body, StringComparison.Ordinal);
        Assert.False(factory.Rooms.Contains(RoomName.For(key)));
    }

    [Fact]
    public async Task Join_FullConference_Returns409AndIssuesNoToken()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(client);
        factory.Rooms.MaxParticipants = 2;
        factory.Rooms.Participants = 2;

        using HttpResponseMessage response = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("urn:meety:conference-full", body, StringComparison.Ordinal);
        Assert.DoesNotContain("accessToken", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(5, 0)] // no limit configured
    public async Task Join_RoomWithSpace_IssuesToken(int participants, int max)
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(client);
        factory.Rooms.Participants = participants;
        factory.Rooms.MaxParticipants = max;

        using HttpResponseMessage response = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task MediaServerDown_CreateGetJoin_Return503()
    {
        using MeetyFactory factory = new();
        using HttpClient client = await NamedClientAsync(factory);
        string key = await CreatedKeyAsync(client);
        factory.Rooms.Unavailable = true;

        using HttpResponseMessage create = await CreateAsync(client);
        using HttpResponseMessage get = await client.GetAsync(new Uri($"/api/conferences/{key}", UriKind.Relative), Ct);
        using HttpResponseMessage join = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[create, get, join])
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("urn:meety:media-unavailable", await ProblemTypeAsync(response));
        }
    }

    private static async Task<string> ParticipantIdAsync(HttpClient client, string key)
    {
        using HttpResponseMessage response = await client.PostAsync(new Uri($"/api/conferences/{key}/join", UriKind.Relative), null, Ct);
        response.EnsureSuccessStatusCode();
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.GetProperty("participantId").GetString()!;
    }
}
