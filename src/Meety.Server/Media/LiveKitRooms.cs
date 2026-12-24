using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Media;

/// <summary>Why a LiveKit call failed. Only <see cref="Refused"/> proves that nothing happened;
/// after the others a room creation may still have taken effect, so the caller looks again.</summary>
public enum LiveKitFailure
{
    /// <summary>No answer: connection failed or broke, or the call timed out.</summary>
    Unreachable,

    /// <summary>Answered with a client error or a redirect (including a rejected token): the call was
    /// not carried out.</summary>
    Refused,

    /// <summary>Answered with a server error (5xx) or a request timeout (408), for example from a proxy
    /// in front of LiveKit: the call may have been carried out before the answer was lost.</summary>
    ServerError,

    /// <summary>Answered with success but a body that is not what the pinned LiveKit sends.</summary>
    InvalidResponse,
}

/// <summary>LiveKit is unreachable, timed out, refused the call or answered with something unusable.</summary>
public sealed class LiveKitUnavailableException : Exception
{
    public LiveKitUnavailableException() { }

    public LiveKitUnavailableException(string message) : base(message) { }

    public LiveKitUnavailableException(string message, Exception innerException) : base(message, innerException) { }

    public LiveKitUnavailableException(LiveKitFailure failure, string message, Exception? innerException = null)
        : base(message, innerException) => Failure = failure;

    public LiveKitFailure Failure { get; } = LiveKitFailure.Unreachable;

    /// <summary>LiveKit's HTTP status when it answered with an error; null otherwise.</summary>
    public int? Status { get; init; }
}

/// <summary>Occupancy of an existing room. MaxParticipants 0 means no limit.</summary>
public sealed record RoomOccupancy(int Participants, int MaxParticipants)
{
    public bool IsFull => MaxParticipants > 0 && Participants >= MaxParticipants;
}

/// <summary>The room operations Meety needs. LiveKit is authoritative for room existence.</summary>
public interface ILiveKitRooms
{
    /// <summary>Creates the room (an existing room of that name is left as it is); limits and
    /// timeouts come from the LiveKit server configuration.</summary>
    Task CreateRoomAsync(string name, CancellationToken cancellationToken);

    Task<bool> RoomExistsAsync(string name, CancellationToken cancellationToken);

    /// <summary>Occupancy of the room, or null when it does not exist.</summary>
    Task<RoomOccupancy?> GetOccupancyAsync(string name, CancellationToken cancellationToken);

    /// <summary>Whether a participant of that identity is in the room now; false when there is no such room.</summary>
    Task<bool> HasParticipantAsync(string room, string identity, CancellationToken cancellationToken);

    /// <summary>Number of rooms that currently exist.</summary>
    Task<int> CountRoomsAsync(CancellationToken cancellationToken);
}

/// <summary>RoomService over Twirp JSON (<c>POST /twirp/livekit.RoomService/{Method}</c>).
/// Response bodies are never logged: CreateRoom returns TURN credentials. Answers are checked
/// before use: a success whose body is not a valid room or room list counts as LiveKit being
/// unavailable, never as "no rooms" or "created".</summary>
public sealed partial class LiveKitRoomClient(HttpClient httpClient, LiveKitAccessTokens tokens, IOptions<MeetyOptions> options, MeetyMetrics metrics, ILogger<LiveKitRoomClient> logger) : ILiveKitRooms, IIntegrationRooms
{
    public const string HttpClientName = "livekit-rooms";

    /// <summary>Largest answer read. A room list of 100 rooms is about 100 KiB.</summary>
    public const int MaxResponseBytes = 4 * 1024 * 1024;

    public Task CreateRoomAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return MeasureAsync("CreateRoom", async () =>
        {
            using HttpResponseMessage response = await SendAsync("CreateRoom", new CreateRoomRequest(name), tokens.CreateAdminToken(), cancellationToken).ConfigureAwait(false);
            RoomInfo? room = await ReadAsync<RoomInfo>(response, "CreateRoom", cancellationToken).ConfigureAwait(false);
            if (room is null || !string.Equals(room.Name, name, StringComparison.Ordinal))
            {
                throw InvalidAnswer("CreateRoom", "not the requested room");
            }

            return true;
        });
    }

    public async Task<bool> RoomExistsAsync(string name, CancellationToken cancellationToken) =>
        await FindAsync(name, cancellationToken).ConfigureAwait(false) is not null;

    public async Task<RoomOccupancy?> GetOccupancyAsync(string name, CancellationToken cancellationToken)
    {
        RoomInfo? room = await FindAsync(name, cancellationToken).ConfigureAwait(false);
        return room is null ? null : new RoomOccupancy(room.NumParticipants, room.MaxParticipants);
    }

    public async Task<int> CountRoomsAsync(CancellationToken cancellationToken) =>
        (await ListAsync([], cancellationToken).ConfigureAwait(false)).Count;

    public Task<bool> HasParticipantAsync(string room, string identity, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(room);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        return MeasureAsync("ListParticipants", async () =>
        {
            using HttpResponseMessage response = await SendAsync(
                "ListParticipants", new ListParticipantsRequest(room), tokens.CreateRoomAdminToken(room), cancellationToken).ConfigureAwait(false);
            ListParticipantsResponse? body = await ReadAsync<ListParticipantsResponse>(response, "ListParticipants", cancellationToken).ConfigureAwait(false);
            if (body is null || body.Participants?.Any(participant => string.IsNullOrEmpty(participant?.Identity)) == true)
            {
                throw InvalidAnswer("ListParticipants", "invalid participant list");
            }

            return body.Participants?.Any(participant => string.Equals(participant!.Identity, identity, StringComparison.Ordinal)) == true;
        });
    }

    private async Task<RoomInfo?> FindAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        IReadOnlyList<RoomInfo> rooms = await ListAsync([name], cancellationToken).ConfigureAwait(false);
        return rooms.FirstOrDefault(room => string.Equals(room.Name, name, StringComparison.Ordinal));
    }

    /// <summary>An absent or empty <c>rooms</c> is valid: LiveKit omits empty lists. A JSON null,
    /// a null entry, an entry without a name or with negative numbers is not.</summary>
    private Task<IReadOnlyList<RoomInfo>> ListAsync(IReadOnlyList<string> names, CancellationToken cancellationToken) =>
        MeasureAsync("ListRooms", () => ListOnceAsync(names, cancellationToken));

    private async Task<IReadOnlyList<RoomInfo>> ListOnceAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync("ListRooms", new ListRoomsRequest(names), tokens.CreateAdminToken(), cancellationToken).ConfigureAwait(false);
        ListRoomsResponse? body = await ReadAsync<ListRoomsResponse>(response, "ListRooms", cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            throw InvalidAnswer("ListRooms", "null");
        }

        IReadOnlyList<RoomInfo?> rooms = body.Rooms ?? [];
        foreach (RoomInfo? room in rooms)
        {
            if (room is null || string.IsNullOrEmpty(room.Name) || room.NumParticipants < 0 || room.MaxParticipants < 0)
            {
                throw InvalidAnswer("ListRooms", "invalid room entry");
            }
        }

        return rooms!;
    }

    /// <summary>Times one LiveKit operation, answer checks included, for the metrics, and names it
    /// in the trace (meety.livekit.CreateRoom): the HTTP call inside is only "POST" to the room
    /// service. A call the caller cancelled is not recorded.</summary>
    private async Task<T> MeasureAsync<T>(string operation, Func<Task<T>> call)
    {
        using Activity? span = MeetyMetrics.Activities.StartActivity($"meety.livekit.{operation}", ActivityKind.Internal);
        span?.SetTag("meety.livekit.operation", operation);
        long started = Stopwatch.GetTimestamp();
        try
        {
            T result = await call().ConfigureAwait(false);
            metrics.LiveKitCall(operation, Stopwatch.GetElapsedTime(started), failure: null);
            span?.SetTag("meety.outcome", "ok");
            return result;
        }
        catch (LiveKitUnavailableException exception)
        {
            metrics.LiveKitCall(operation, Stopwatch.GetElapsedTime(started), exception.Failure);
            span?.SetTag("meety.outcome", MeetyMetrics.FailureName(exception.Failure));
            span?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendAsync<TRequest>(string method, TRequest request, string token, CancellationToken cancellationToken)
    {
        Uri uri = new(new Uri(options.Value.LiveKit.ApiUrl), $"/twirp/livekit.RoomService/{method}");
        using HttpRequestMessage message = new(HttpMethod.Post, uri) { Content = JsonContent.Create(request) };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            logger.LiveKitUnreachable(method, exception);
            throw new LiveKitUnavailableException(LiveKitFailure.Unreachable, $"LiveKit {method} unreachable", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LiveKitUnreachable(method, exception);
            throw new LiveKitUnavailableException(LiveKitFailure.Unreachable, $"LiveKit {method} timed out", exception);
        }

        if (!response.IsSuccessStatusCode)
        {
            int status = (int)response.StatusCode;
            response.Dispose();
            if (status is 401 or 403)
            {
                logger.LiveKitCredentialsRejected(method, status);
            }
            else
            {
                logger.LiveKitCallFailed(method, status);
            }

            LiveKitFailure failure = status is >= 500 or 408 ? LiveKitFailure.ServerError : LiveKitFailure.Refused;
            throw new LiveKitUnavailableException(failure, $"LiveKit {method} returned {status}") { Status = status };
        }

        return response;
    }

    /// <summary>Reads a JSON body; anything unreadable (not JSON, wrong shape, connection dropped
    /// mid-body) counts as LiveKit being unavailable, like an unexpected status.</summary>
    private async Task<T?> ReadAsync<T>(HttpResponseMessage response, string method, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or HttpRequestException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LiveKitResponseInvalid(method, exception.GetType().Name);
            throw new LiveKitUnavailableException(LiveKitFailure.InvalidResponse, $"LiveKit {method} returned an unreadable response", exception);
        }
    }

    private LiveKitUnavailableException InvalidAnswer(string method, string reason)
    {
        logger.LiveKitResponseInvalid(method, reason);
        return new LiveKitUnavailableException(LiveKitFailure.InvalidResponse, $"LiveKit {method} returned an invalid response");
    }

    private sealed record CreateRoomRequest([property: JsonPropertyName("name")] string Name);

    private sealed record ListRoomsRequest([property: JsonPropertyName("names")] IReadOnlyList<string> Names);

    private sealed record ListRoomsResponse([property: JsonPropertyName("rooms")] IReadOnlyList<RoomInfo?>? Rooms);

    private sealed record ListParticipantsRequest([property: JsonPropertyName("room")] string Room);

    private sealed record ListParticipantsResponse([property: JsonPropertyName("participants")] IReadOnlyList<ParticipantInfo?>? Participants);

    // Only what is asked for: LiveKit also sends names and tracks, which Meety has no use for.
    private sealed record ParticipantInfo([property: JsonPropertyName("identity")] string? Identity);

    private sealed record RoomInfo(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("num_participants")] int NumParticipants,
        [property: JsonPropertyName("max_participants")] int MaxParticipants);
}
