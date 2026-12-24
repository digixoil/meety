using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Options;

namespace Meety.UnitTests;

public sealed class LiveKitAccessTokensTests
{
    private const string Key = "test-key";
    private const string Secret = "test-secret-0123456789-0123456789-0123";
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private static LiveKitAccessTokens Tokens(string secret = Secret) => new(
        Options.Create(new MeetyOptions { LiveKit = new LiveKitOptions { ApiKey = Key, ApiSecret = secret } }),
        new FixedTimeProvider(Now));

    [Fact]
    public void CreateJoinToken_GrantsOnlyJoinSubscribeAndMediaSources()
    {
        using JsonDocument payload = Decode(Tokens().CreateJoinToken("room-key", "participant-1", "Alice"));
        JsonElement video = payload.RootElement.GetProperty("video");

        string[] grantNames = video.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["canPublish", "canPublishData", "canPublishSources", "canSubscribe", "room", "roomJoin"], grantNames);
        Assert.Equal("room-key", video.GetProperty("room").GetString());
        Assert.True(video.GetProperty("roomJoin").GetBoolean());
        Assert.True(video.GetProperty("canSubscribe").GetBoolean());
        Assert.True(video.GetProperty("canPublish").GetBoolean());
        Assert.False(video.GetProperty("canPublishData").GetBoolean());
        Assert.Equal(["camera", "microphone", "screen_share", "screen_share_audio"],
            video.GetProperty("canPublishSources").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public void CreateJoinToken_SetsIdentityNameIssuerAndFiveMinuteWindow()
    {
        using JsonDocument payload = Decode(Tokens().CreateJoinToken("room-key", "participant-1", "Alice"));
        JsonElement root = payload.RootElement;

        Assert.Equal(Key, root.GetProperty("iss").GetString());
        Assert.Equal("participant-1", root.GetProperty("sub").GetString());
        Assert.Equal("Alice", root.GetProperty("name").GetString());
        Assert.Equal(Now.ToUnixTimeSeconds(), root.GetProperty("nbf").GetInt64());
        Assert.Equal(Now.ToUnixTimeSeconds() + 300, root.GetProperty("exp").GetInt64());
        Assert.False(root.TryGetProperty("roomConfig", out _));
    }

    [Fact]
    public void CreateJoinToken_SignatureVerifiesWithTheSecretOnly()
    {
        string token = Tokens().CreateJoinToken("room-key", "participant-1", "Alice");

        Assert.True(VerifiesWith(token, Secret));
        Assert.False(VerifiesWith(token, Secret + "x"));
        Assert.DoesNotContain(Secret, token, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateAdminToken_GrantsRoomServiceOnlyForOneMinute()
    {
        using JsonDocument payload = Decode(Tokens().CreateAdminToken());
        JsonElement video = payload.RootElement.GetProperty("video");

        string[] grantNames = video.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["roomAdmin", "roomCreate", "roomList"], grantNames);
        Assert.Equal(60, payload.RootElement.GetProperty("exp").GetInt64() - payload.RootElement.GetProperty("nbf").GetInt64());
    }

    [Fact]
    public void CreateRoomAdminToken_IsForThatRoomOnly()
    {
        using JsonDocument payload = Decode(Tokens().CreateRoomAdminToken("room-key"));
        JsonElement video = payload.RootElement.GetProperty("video");

        Assert.Equal(["room", "roomAdmin"], video.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("room-key", video.GetProperty("room").GetString());
        Assert.Equal(60, payload.RootElement.GetProperty("exp").GetInt64() - payload.RootElement.GetProperty("nbf").GetInt64());
    }

    [Fact]
    public void ParticipantHandle_IsTheSameOnEveryServer_AndDiffersByRoomParticipantAndSecret()
    {
        static Meety.Server.Integrations.ParticipantHandles Handles(string secret = Secret) =>
            new(Options.Create(new MeetyOptions { LiveKit = new LiveKitOptions { ApiKey = Key, ApiSecret = secret } }));
        string id = Handles().For("room", "alice@example.com");

        Assert.Equal(id, Handles().For("room", "alice@example.com"));
        Assert.NotEqual(id, Handles().For("other-room", "alice@example.com"));
        Assert.NotEqual(id, Handles().For("room", "Alice@example.com"));
        Assert.NotEqual(id, Handles(Secret + "x").For("room", "alice@example.com"));
        Assert.NotEqual(Handles().For("room", null), Handles().For("room", null));
        Assert.Matches("^p_[A-Za-z0-9_-]{22}$", id);
    }

    [Theory]
    [InlineData("", "p", "n")]
    [InlineData("r", " ", "n")]
    [InlineData("r", "p", "")]
    public void CreateJoinToken_MissingPart_Throws(string room, string participant, string name) =>
        Assert.ThrowsAny<ArgumentException>(() => Tokens().CreateJoinToken(room, participant, name));

    private static JsonDocument Decode(string jwt)
    {
        string[] parts = jwt.Split('.');
        Assert.Equal(3, parts.Length);
        using JsonDocument header = JsonDocument.Parse(FromBase64Url(parts[0]));
        Assert.Equal("HS256", header.RootElement.GetProperty("alg").GetString());
        return JsonDocument.Parse(FromBase64Url(parts[1]));
    }

    private static bool VerifiesWith(string jwt, string secret)
    {
        string[] parts = jwt.Split('.');
        byte[] expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"));
        return CryptographicOperations.FixedTimeEquals(expected, FromBase64Url(parts[2]));
    }

    private static byte[] FromBase64Url(string value)
    {
        string s = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + ((4 - (s.Length % 4)) % 4), '='));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
