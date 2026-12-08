using System.Buffers.Text;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Meety.Server.Media;

/// <summary>LiveKit's webhooks: what happens in rooms after Meety handed out a join token. LiveKit
/// alone sees participants arrive, leave (and why), publish tracks, and rooms end when their
/// empty timeout cleans them up; Meety's own requests end at the token. Optional
/// (<c>Meety:Observability:LiveKitWebhooks</c>); LiveKit must send them signed with Meety's API key.
/// <para>Each event becomes a log line, a metric and a span. Names, identities, room names, track
/// ids and the body (a room's TURN password travels in it) are never recorded: only the event, the
/// meeting kind (from the room name's form), durations, counts, track sources and disconnect
/// reasons, each from a fixed vocabulary. With the Diagnostic profile, a participant's events join
/// the trace of the participant's join request, and a room's events the trace that created it.</para></summary>
public static class LiveKitWebhook
{
    public const string Path = "/system/livekit/webhook";

    /// <summary>LiveKit's events are a few KiB; a room's full information is the largest.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>LiveKit's token lifetime is minutes; allowed clock difference either way.</summary>
    private static readonly TimeSpan ClockLeeway = TimeSpan.FromMinutes(1);

    public static IEndpointRouteBuilder MapLiveKitWebhook(this IEndpointRouteBuilder app)
    {
        app.MapPost(Path, ReceiveAsync).ExcludeFromDescription();
        return app;
    }

    internal static async Task<IResult> ReceiveAsync(
        HttpContext context, IOptions<MeetyOptions> options, TimeProvider time, LiveKitEvents events, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        ILogger logger = loggers.CreateLogger(typeof(LiveKitWebhook));
        byte[]? body = await ReadBodyAsync(context, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            logger.LiveKitWebhookRefused("body too large");
            return TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        if (Verify(context.Request.Headers.Authorization, body, options.Value.LiveKit, time.GetUtcNow()) is { } refused)
        {
            logger.LiveKitWebhookRefused(refused);
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized);
        }

        LiveKitEvent? received = LiveKitEvent.Parse(body);
        if (received is null)
        {
            logger.LiveKitWebhookRefused("not a LiveKit event");
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest);
        }

        events.Record(received, context.Features.Get<IHttpActivityFeature>()?.Activity);
        return TypedResults.Ok();
    }

    /// <summary>Null when the token is valid for this body; otherwise why not (no secret in it).
    /// LiveKit signs a JWT (HS256) with the API secret, issued by the API key, whose claim
    /// <c>sha256</c> is the base64 SHA-256 of the body.</summary>
    internal static string? Verify(string? authorization, ReadOnlySpan<byte> body, LiveKitOptions liveKit, DateTimeOffset now)
    {
        string token = (authorization ?? string.Empty).Trim();
        if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            token = token["Bearer ".Length..].Trim();
        }

        string[] parts = token.Split('.');
        if (parts.Length != 3)
        {
            return "no token";
        }

        byte[] expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(liveKit.ApiSecret), Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"));
        if (!TryDecode(parts[2], out byte[] signature) || !CryptographicOperations.FixedTimeEquals(signature, expected))
        {
            return "wrong signature";
        }

        try
        {
            using JsonDocument header = JsonDocument.Parse(Decode(parts[0]));
            using JsonDocument claims = JsonDocument.Parse(Decode(parts[1]));
            if (header.RootElement.GetProperty("alg").GetString() != "HS256")
            {
                return "wrong algorithm";
            }

            JsonElement root = claims.RootElement;
            if (!root.TryGetProperty("iss", out JsonElement issuer) || issuer.GetString() != liveKit.ApiKey)
            {
                return "another API key";
            }

            long seconds = now.ToUnixTimeSeconds();
            if (root.TryGetProperty("exp", out JsonElement expires) && expires.GetInt64() < seconds - (long)ClockLeeway.TotalSeconds)
            {
                return "expired";
            }

            if (root.TryGetProperty("nbf", out JsonElement notBefore) && notBefore.GetInt64() > seconds + (long)ClockLeeway.TotalSeconds)
            {
                return "not yet valid";
            }

            string bodyHash = Convert.ToBase64String(SHA256.HashData(body));
            return root.TryGetProperty("sha256", out JsonElement hash)
                && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash.GetString() ?? string.Empty), Encoding.ASCII.GetBytes(bodyHash))
                ? null
                : "body does not match";
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return "unreadable token";
        }
    }

    private static bool TryDecode(string text, out byte[] bytes)
    {
        try
        {
            bytes = Decode(text);
            return true;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }

    private static byte[] Decode(string text) => Base64Url.DecodeFromChars(text);

    /// <summary>The body, or null when it is larger than <see cref="MaxBodyBytes"/>.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        using MemoryStream buffer = new();
        byte[] chunk = new byte[8192];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}

/// <summary>The parts of a LiveKit webhook event Meety records. Room name and participant identity
/// are kept only to tell the meeting kind and to find the join's trace; they are never recorded.</summary>
internal sealed record LiveKitEvent(
    string Name, string? RoomName, long? RoomCreatedMs, string? ParticipantId, long? JoinedMs,
    string? DisconnectReason, string? TrackSource, long? CreatedMs)
{
    public static LiveKitEvent? Parse(byte[] body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || String(root, "event") is not { Length: > 0 } name)
            {
                return null;
            }

            JsonElement room = Object(root, "room");
            JsonElement participant = Object(root, "participant");
            JsonElement track = Object(root, "track");
            return new LiveKitEvent(
                name,
                String(room, "name"),
                Milliseconds(room, "creationTimeMs", "creationTime"),
                String(participant, "identity"),
                Milliseconds(participant, "joinedAtMs", "joinedAt"),
                String(participant, "disconnectReason"),
                String(track, "source"),
                Milliseconds(root, null, "createdAt"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement Object(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Object ? value : default;

    private static string? String(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Protobuf JSON writes 64-bit numbers as strings, 32-bit ones as numbers.</summary>
    private static long? Number(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out long number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long number) => number,
            _ => null,
        };
    }

    private static long? Milliseconds(JsonElement parent, string? millisecondsName, string secondsName) =>
        (millisecondsName is null ? null : Number(parent, millisecondsName)) is { } ms and > 0 ? ms
        : Number(parent, secondsName) is { } seconds and > 0 ? seconds * 1000
        : null;
}

/// <summary>Records LiveKit's events as logs, metrics and spans (see <see cref="LiveKitWebhook"/>).</summary>
public sealed class LiveKitEvents(IOptions<MeetyOptions> options, TimeProvider time, MeetyMetrics metrics, SessionCorrelation correlation, ILogger<LiveKitEvents> logger)
{
    private static readonly HashSet<string> KnownEvents = new(StringComparer.Ordinal)
    {
        "room_started", "room_finished", "participant_joined", "participant_left", "participant_connection_aborted",
        "track_published", "track_unpublished",
    };

    private static readonly HashSet<string> KnownReasons = new(StringComparer.Ordinal)
    {
        "client_initiated", "duplicate_identity", "server_shutdown", "participant_removed", "room_deleted", "state_mismatch",
        "join_failure", "migration", "signal_close", "room_closed", "user_unavailable", "user_rejected", "connection_timeout",
        "media_failure",
    };

    private static readonly HashSet<string> KnownSources = new(StringComparer.Ordinal)
    {
        "camera", "microphone", "screen_share", "screen_share_audio",
    };

    private readonly string? _testRoom = TestMeeting.Normalize(options.Value.TestMeeting.Key) is { Length: > 0 } key ? Conferences.RoomName.For(key) : null;

    internal void Record(LiveKitEvent received, Activity? request)
    {
        string name = KnownEvents.Contains(received.Name) ? received.Name : "other";
        string kind = KindOf(received.RoomName);
        metrics.LiveKitEvent(name, kind);

        bool aboutParticipant = name.StartsWith("participant_", StringComparison.Ordinal) || name.StartsWith("track_", StringComparison.Ordinal);
        ActivityContext? parent = aboutParticipant ? correlation.Participant(received.ParticipantId) : correlation.Room(received.RoomName);
        using Activity? span = parent is { } joined
            ? MeetyMetrics.Activities.StartActivity($"livekit {name}", ActivityKind.Internal, joined, links: request is null ? null : [new ActivityLink(request.Context)])
            : MeetyMetrics.Activities.StartActivity($"livekit {name}");
        span?.SetTag("meety.livekit.event", name).SetTag(RequestOutcome.MeetingKindTag, kind);

        long now = received.CreatedMs ?? time.GetUtcNow().ToUnixTimeMilliseconds();
        switch (name)
        {
            case "room_started":
                logger.RoomStarted(kind);
                break;
            case "room_finished":
                TimeSpan existed = Since(received.RoomCreatedMs, now);
                metrics.MeetingFinished(existed, kind);
                span?.SetTag("meety.duration_s", Math.Round(existed.TotalSeconds));
                logger.RoomFinished(kind, existed.TotalSeconds);
                break;
            case "participant_joined":
                logger.ParticipantJoined(kind);
                break;
            case "participant_left":
                string reason = Reason(received.DisconnectReason);
                TimeSpan stayed = Since(received.JoinedMs, now);
                metrics.ParticipantLeft(stayed, kind, reason);
                span?.SetTag("meety.disconnect.reason", reason).SetTag("meety.duration_s", Math.Round(stayed.TotalSeconds));
                logger.ParticipantLeft(kind, stayed.TotalSeconds, reason);
                break;
            case "participant_connection_aborted":
                span?.SetStatus(ActivityStatusCode.Error);
                logger.ParticipantConnectionAborted(kind);
                break;
            case "track_published" or "track_unpublished":
                string source = received.TrackSource?.ToLowerInvariant() is { } value && KnownSources.Contains(value) ? value : "unknown";
                span?.SetTag("meety.track.source", source);
                logger.TrackChanged(source, name == "track_published" ? "published" : "unpublished", kind);
                break;
            default:
                break;
        }
    }

    /// <summary>From the room name's form only: "s_" scheduled, the test meeting's room, "r_" instant.</summary>
    private string KindOf(string? room) =>
        room is null ? "unknown"
        : room.StartsWith("s_", StringComparison.Ordinal) ? "scheduled"
        : string.Equals(room, _testRoom, StringComparison.Ordinal) ? "test"
        : room.StartsWith("r_", StringComparison.Ordinal) ? "instant"
        : "other";

    private static string Reason(string? reason) =>
        reason?.ToLowerInvariant() is { } value && KnownReasons.Contains(value) ? value : "unknown";

    private static TimeSpan Since(long? startedMs, long nowMs) =>
        startedMs is { } started && nowMs >= started ? TimeSpan.FromMilliseconds(nowMs - started) : TimeSpan.Zero;
}
