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

/// <summary>The room operations Meety needs. LiveKit is authoritative for room existence.</summary>
public interface ILiveKitRooms
{
    /// <summary>Creates the room; limits and timeouts come from the LiveKit server configuration.</summary>
    Task CreateRoomAsync(string name, CancellationToken cancellationToken);

    Task<bool> RoomExistsAsync(string name, CancellationToken cancellationToken);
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
        ListRoomsResponse? body = await response.Content.ReadFromJsonAsync<ListRoomsResponse>(cancellationToken).ConfigureAwait(false);
        return body?.Rooms?.Any(room => string.Equals(room.Name, name, StringComparison.Ordinal)) == true;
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

    private sealed record CreateRoomRequest([property: JsonPropertyName("name")] string Name);

    private sealed record ListRoomsRequest([property: JsonPropertyName("names")] IReadOnlyList<string> Names);

    private sealed record ListRoomsResponse([property: JsonPropertyName("rooms")] IReadOnlyList<RoomInfo>? Rooms);

    private sealed record RoomInfo([property: JsonPropertyName("name")] string? Name);
}
