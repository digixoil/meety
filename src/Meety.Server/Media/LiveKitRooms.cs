using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Media;

/// <summary>LiveKit is unreachable, timed out or answered with an unexpected status.</summary>
public sealed class LiveKitUnavailableException : Exception
{
    public LiveKitUnavailableException() { }

    public LiveKitUnavailableException(string message) : base(message) { }

    public LiveKitUnavailableException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Occupancy of an existing room. MaxParticipants 0 means no limit.</summary>
public sealed record RoomOccupancy(int Participants, int MaxParticipants)
{
    public bool IsFull => MaxParticipants > 0 && Participants >= MaxParticipants;
}

/// <summary>The room operations Meety needs. LiveKit is authoritative for room existence.</summary>
public interface ILiveKitRooms
{
    /// <summary>Creates the room; limits and timeouts come from the LiveKit server configuration.</summary>
    Task CreateRoomAsync(string name, CancellationToken cancellationToken);

    Task<bool> RoomExistsAsync(string name, CancellationToken cancellationToken);

    /// <summary>Occupancy of the room, or null when it does not exist.</summary>
    Task<RoomOccupancy?> GetOccupancyAsync(string name, CancellationToken cancellationToken);

    /// <summary>Number of rooms that currently exist.</summary>
    Task<int> CountRoomsAsync(CancellationToken cancellationToken);
}

/// <summary>RoomService over Twirp JSON (<c>POST /twirp/livekit.RoomService/{Method}</c>).
/// Response bodies are never logged: CreateRoom returns TURN credentials.</summary>
public sealed class LiveKitRoomClient(HttpClient httpClient, LiveKitAccessTokens tokens, IOptions<MeetyOptions> options, ILogger<LiveKitRoomClient> logger) : ILiveKitRooms
{
    public const string HttpClientName = "livekit-rooms";

    public async Task CreateRoomAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        using HttpResponseMessage response = await SendAsync("CreateRoom", new CreateRoomRequest(name), cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RoomExistsAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        using HttpResponseMessage response = await SendAsync("ListRooms", new ListRoomsRequest([name]), cancellationToken).ConfigureAwait(false);
        ListRoomsResponse? body = await ReadAsync<ListRoomsResponse>(response, "ListRooms", cancellationToken).ConfigureAwait(false);
        return body?.Rooms?.Any(room => string.Equals(room.Name, name, StringComparison.Ordinal)) == true;
    }

    public async Task<RoomOccupancy?> GetOccupancyAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        using HttpResponseMessage response = await SendAsync("ListRooms", new ListRoomsRequest([name]), cancellationToken).ConfigureAwait(false);
        ListRoomsResponse? body = await ReadAsync<ListRoomsResponse>(response, "ListRooms", cancellationToken).ConfigureAwait(false);
        RoomInfo? room = body?.Rooms?.FirstOrDefault(room => string.Equals(room.Name, name, StringComparison.Ordinal));
        return room is null ? null : new RoomOccupancy(room.NumParticipants, room.MaxParticipants);
    }

    public async Task<int> CountRoomsAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync("ListRooms", new ListRoomsRequest([]), cancellationToken).ConfigureAwait(false);
        ListRoomsResponse? body = await ReadAsync<ListRoomsResponse>(response, "ListRooms", cancellationToken).ConfigureAwait(false);
        return body?.Rooms?.Count ?? 0;
    }

    private async Task<HttpResponseMessage> SendAsync<TRequest>(string method, TRequest request, CancellationToken cancellationToken)
    {
        Uri uri = new(new Uri(options.Value.LiveKit.ApiUrl), $"/twirp/livekit.RoomService/{method}");
        using HttpRequestMessage message = new(HttpMethod.Post, uri) { Content = JsonContent.Create(request) };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.CreateAdminToken());

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            logger.LiveKitUnreachable(method, exception);
            throw new LiveKitUnavailableException($"LiveKit {method} unreachable", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LiveKitUnreachable(method, exception);
            throw new LiveKitUnavailableException($"LiveKit {method} timed out", exception);
        }

        if (!response.IsSuccessStatusCode)
        {
            int status = (int)response.StatusCode;
            response.Dispose();
            logger.LiveKitCallFailed(method, status);
            throw new LiveKitUnavailableException($"LiveKit {method} returned {status}");
        }

        return response;
    }

    /// <summary>Reads a JSON body; anything unreadable (not JSON, wrong shape, connection dropped
    /// mid-body) counts as LiveKit being unavailable, like an unexpected status. An absent or empty
    /// room list stays valid: LiveKit omits <c>rooms</c> when there are none.</summary>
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
            throw new LiveKitUnavailableException($"LiveKit {method} returned an unreadable response", exception);
        }
    }

    private sealed record CreateRoomRequest([property: JsonPropertyName("name")] string Name);

    private sealed record ListRoomsRequest([property: JsonPropertyName("names")] IReadOnlyList<string> Names);

    private sealed record ListRoomsResponse([property: JsonPropertyName("rooms")] IReadOnlyList<RoomInfo>? Rooms);

    private sealed record RoomInfo(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("num_participants")] int NumParticipants,
        [property: JsonPropertyName("max_participants")] int MaxParticipants);
}
