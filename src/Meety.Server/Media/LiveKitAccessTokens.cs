using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Media;

/// <summary>Signs LiveKit access tokens (JWT, HS256) with the API secret.
/// Join tokens are built from a fixed allow-list of grants: they can join one existing room,
/// subscribe, and publish camera, microphone and screen share. They can never create, list,
/// administer, record or configure rooms, and cannot publish data.</summary>
public sealed class LiveKitAccessTokens(IOptions<MeetyOptions> options, TimeProvider timeProvider)
{
    /// <summary>Admission window for a join token. LiveKit adds about 60 s leeway on expiry.
    /// It limits admission only; an active call continues after the token expires.</summary>
    public static readonly TimeSpan JoinTokenLifetime = TimeSpan.FromMinutes(5);

    /// <summary>Lifetime of the server's own room-API tokens.</summary>
    public static readonly TimeSpan AdminTokenLifetime = TimeSpan.FromMinutes(1);

    /// <summary>Sources a participant may publish. Data channels are not granted.</summary>
    public static readonly IReadOnlyList<string> PublishSources = ["camera", "microphone", "screen_share", "screen_share_audio"];

    private static readonly JsonSerializerOptions JsonOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string CreateJoinToken(string room, string participantId, string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(room);
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        return Sign(new TokenClaims
        {
            Subject = participantId,
            Name = displayName,
            Video = new VideoGrant
            {
                Room = room,
                RoomJoin = true,
                CanSubscribe = true,
                CanPublish = true,
                CanPublishData = false,
                CanPublishSources = PublishSources,
            },
        }, JoinTokenLifetime);
    }

    /// <summary>Token for the server's own RoomService calls (never sent to browsers).</summary>
    public string CreateAdminToken() => Sign(new TokenClaims
    {
        Subject = "meety-server",
        Video = new VideoGrant { RoomCreate = true, RoomList = true, RoomAdmin = true },
    }, AdminTokenLifetime);

    /// <summary>The same for what LiveKit allows only for a named room: asking who is in it.</summary>
    public string CreateRoomAdminToken(string room)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(room);
        return Sign(new TokenClaims { Subject = "meety-server", Video = new VideoGrant { Room = room, RoomAdmin = true } }, AdminTokenLifetime);
    }

    private string Sign(TokenClaims claims, TimeSpan lifetime)
    {
        LiveKitOptions liveKit = options.Value.LiveKit;
        long now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        claims.Issuer = liveKit.ApiKey;
        claims.NotBefore = now;
        claims.IssuedAt = now;
        claims.Expires = now + (long)lifetime.TotalSeconds;

        string header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
        string payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims, JsonOptions));
        byte[] signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(liveKit.ApiSecret), Encoding.ASCII.GetBytes($"{header}.{payload}"));
        return $"{header}.{payload}.{Base64Url(signature)}";
    }

    internal static string Base64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal sealed class TokenClaims
    {
        [JsonPropertyName("iss")] public string? Issuer { get; set; }
        [JsonPropertyName("sub")] public string? Subject { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("nbf")] public long NotBefore { get; set; }
        [JsonPropertyName("iat")] public long IssuedAt { get; set; }
        [JsonPropertyName("exp")] public long Expires { get; set; }
        [JsonPropertyName("video")] public VideoGrant? Video { get; set; }
    }

    /// <summary>The only grant properties Meety ever writes. Absent properties are false in LiveKit.</summary>
    internal sealed class VideoGrant
    {
        [JsonPropertyName("room")] public string? Room { get; set; }
        [JsonPropertyName("roomJoin")] public bool? RoomJoin { get; set; }
        [JsonPropertyName("canSubscribe")] public bool? CanSubscribe { get; set; }
        [JsonPropertyName("canPublish")] public bool? CanPublish { get; set; }
        [JsonPropertyName("canPublishData")] public bool? CanPublishData { get; set; }
        [JsonPropertyName("canPublishSources")] public IReadOnlyList<string>? CanPublishSources { get; set; }
        [JsonPropertyName("roomCreate")] public bool? RoomCreate { get; set; }
        [JsonPropertyName("roomList")] public bool? RoomList { get; set; }
        [JsonPropertyName("roomAdmin")] public bool? RoomAdmin { get; set; }
    }
}
