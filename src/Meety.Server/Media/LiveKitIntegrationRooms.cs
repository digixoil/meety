using System.Text.Json.Serialization;

namespace Meety.Server.Media;

/// <summary>A room as LiveKit reports it, with what integration meetings need: the room's
/// <c>sid</c> (one per creation), its sealed metadata and its creation time.</summary>
public sealed record LiveKitRoom(
    string Name, string Sid, string Metadata, DateTimeOffset CreatedAt, int Participants, int MaxParticipants);

/// <summary>One connection in a room: LiveKit's identity and when it joined.</summary>
public sealed record LiveKitParticipant(string Identity, DateTimeOffset JoinedAt);

/// <summary>What a new room gets; zero leaves LiveKit's configured value.</summary>
public sealed record LiveKitRoomSpec(
    string Name, string Metadata, int EmptyTimeoutSeconds, int DepartureTimeoutSeconds, int MaxParticipants);

/// <summary>The room operations of integration meetings. Every call throws
/// <see cref="LiveKitUnavailableException"/> when LiveKit cannot answer; nothing is ever guessed.</summary>
public interface IIntegrationRooms
{
    /// <summary>Creates the room with its settings; for a room that runs already LiveKit ignores the
    /// request and returns the running room unchanged (its own settings and metadata).</summary>
    Task<LiveKitRoom> CreateAsync(LiveKitRoomSpec spec, CancellationToken cancellationToken);

    /// <summary>The running rooms among <paramref name="names"/>; an empty list asks for every room.</summary>
    Task<IReadOnlyList<LiveKitRoom>> ListRoomsAsync(IReadOnlyList<string> names, CancellationToken cancellationToken);

    Task<IReadOnlyList<LiveKitParticipant>> ParticipantsAsync(string room, CancellationToken cancellationToken);

    /// <summary>Deletes the room by name; a missing room is not an error.</summary>
    Task DeleteAsync(string room, CancellationToken cancellationToken);

    /// <summary>Disconnects one identity; a missing room or identity is not an error.</summary>
    Task RemoveParticipantAsync(string room, string identity, CancellationToken cancellationToken);
}

public sealed partial class LiveKitRoomClient
{
    public Task<LiveKitRoom> CreateAsync(LiveKitRoomSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.Name);
        return MeasureAsync("CreateRoom", async () =>
        {
            using HttpResponseMessage response = await SendAsync(
                "CreateRoom",
                new CreateRoomWithSettings(spec.Name, spec.EmptyTimeoutSeconds, spec.DepartureTimeoutSeconds, spec.MaxParticipants, spec.Metadata),
                tokens.CreateAdminToken(), cancellationToken).ConfigureAwait(false);
            FullRoom? room = await ReadAsync<FullRoom>(response, "CreateRoom", cancellationToken).ConfigureAwait(false);
            return room?.ToRoom() is { } created && string.Equals(created.Name, spec.Name, StringComparison.Ordinal)
                ? created
                : throw InvalidAnswer("CreateRoom", "not the requested room");
        });
    }

    public Task<IReadOnlyList<LiveKitRoom>> ListRoomsAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        return MeasureAsync("ListRooms", async () =>
        {
            using HttpResponseMessage response = await SendAsync("ListRooms", new ListRoomsRequest(names), tokens.CreateAdminToken(), cancellationToken).ConfigureAwait(false);
            FullRoomList? body = await ReadAsync<FullRoomList>(response, "ListRooms", cancellationToken).ConfigureAwait(false);
            if (body is null)
            {
                throw InvalidAnswer("ListRooms", "null");
            }

            List<LiveKitRoom> rooms = [];
            foreach (FullRoom? entry in body.Rooms ?? [])
            {
                rooms.Add(entry?.ToRoom() ?? throw InvalidAnswer("ListRooms", "invalid room entry"));
            }

            return (IReadOnlyList<LiveKitRoom>)rooms;
        });
    }

    public Task<IReadOnlyList<LiveKitParticipant>> ParticipantsAsync(string room, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(room);
        return MeasureAsync("ListParticipants", async () =>
        {
            using HttpResponseMessage response = await SendAsync(
                "ListParticipants", new ListParticipantsRequest(room), tokens.CreateRoomAdminToken(room), cancellationToken).ConfigureAwait(false);
            FullParticipantList? body = await ReadAsync<FullParticipantList>(response, "ListParticipants", cancellationToken).ConfigureAwait(false);
            if (body is null)
            {
                throw InvalidAnswer("ListParticipants", "null");
            }

            List<LiveKitParticipant> participants = [];
            foreach (FullParticipant? entry in body.Participants ?? [])
            {
                if (entry is null || string.IsNullOrEmpty(entry.Identity) || entry.JoinedAt < 0)
                {
                    throw InvalidAnswer("ListParticipants", "invalid participant entry");
                }

                participants.Add(new LiveKitParticipant(entry.Identity, DateTimeOffset.FromUnixTimeSeconds(entry.JoinedAt)));
            }

            return (IReadOnlyList<LiveKitParticipant>)participants;
        });
    }

    public Task DeleteAsync(string room, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(room);
        return MeasureAsync("DeleteRoom", async () =>
        {
            // LiveKit asks for the roomCreate grant here, and answers 404 (Twirp not_found) for a
            // room that is gone: the wanted end state.
            using HttpResponseMessage response = await SendAllowingNotFoundAsync(
                "DeleteRoom", new DeleteRoomRequest(room), tokens.CreateAdminToken(), cancellationToken).ConfigureAwait(false);
            return true;
        });
    }

    public Task RemoveParticipantAsync(string room, string identity, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(room);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        return MeasureAsync("RemoveParticipant", async () =>
        {
            using HttpResponseMessage response = await SendAllowingNotFoundAsync(
                "RemoveParticipant", new RemoveParticipantRequest(room, identity), tokens.CreateRoomAdminToken(room), cancellationToken).ConfigureAwait(false);
            return true;
        });
    }

    private async Task<HttpResponseMessage> SendAllowingNotFoundAsync<TRequest>(string method, TRequest request, string token, CancellationToken cancellationToken)
    {
        try
        {
            return await SendAsync(method, request, token, cancellationToken).ConfigureAwait(false);
        }
        catch (LiveKitUnavailableException exception) when (exception.Status == 404)
        {
            return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
        }
    }

    private sealed record CreateRoomWithSettings(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("empty_timeout")] int EmptyTimeout,
        [property: JsonPropertyName("departure_timeout")] int DepartureTimeout,
        [property: JsonPropertyName("max_participants")] int MaxParticipants,
        [property: JsonPropertyName("metadata")] string Metadata);

    private sealed record DeleteRoomRequest([property: JsonPropertyName("room")] string Room);

    private sealed record RemoveParticipantRequest(
        [property: JsonPropertyName("room")] string Room, [property: JsonPropertyName("identity")] string Identity);

    private sealed record FullRoomList([property: JsonPropertyName("rooms")] IReadOnlyList<FullRoom?>? Rooms);

    private sealed record FullParticipantList([property: JsonPropertyName("participants")] IReadOnlyList<FullParticipant?>? Participants);

    // LiveKit writes 64-bit numbers as JSON strings (protobuf JSON); both forms are read.
    private sealed record FullParticipant(
        [property: JsonPropertyName("identity")] string? Identity,
        [property: JsonPropertyName("joined_at"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] long JoinedAt);

    private sealed record FullRoom(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("sid")] string? Sid,
        [property: JsonPropertyName("metadata")] string? Metadata,
        [property: JsonPropertyName("creation_time"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] long CreationTime,
        [property: JsonPropertyName("num_participants")] int NumParticipants,
        [property: JsonPropertyName("max_participants")] int MaxParticipants)
    {
        public LiveKitRoom? ToRoom() =>
            string.IsNullOrEmpty(Name) || string.IsNullOrEmpty(Sid) || CreationTime < 0 || NumParticipants < 0 || MaxParticipants < 0
                ? null
                : new LiveKitRoom(Name, Sid, Metadata ?? string.Empty, DateTimeOffset.FromUnixTimeSeconds(CreationTime), NumParticipants, MaxParticipants);
    }
}
