using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Options;

namespace Meety.Server.Integrations;

/// <summary>What an application asks for when it creates a meeting; every field is optional.</summary>
public sealed record MeetingRequest(
    string? Reference, MeetingAccess Access, DateTimeOffset? CreateBefore,
    int? StartTimeoutSeconds, int? DepartureTimeoutSeconds, int? MaxConnections, int? MaxDurationMinutes);

/// <summary>A running integration meeting as Meety found it. <see cref="Record"/> is null when its
/// sealed metadata cannot be read (for example after the key ring was lost).</summary>
public sealed record FoundMeeting(LiveKitRoom Room, MeetingRecord? Record)
{
    public string Occurrence => MeetingNames.Occurrence(Room.Sid);
}

public enum CreateResult
{
    Created,
    Existing,
    Conflict,
    TooLate,
    Invalid,
}

/// <summary>The outcome of a creation: the meeting, or why there is none (with the field at fault).</summary>
public sealed record CreateOutcome(CreateResult Result, FoundMeeting? Meeting = null, string? Field = null, string? Detail = null);

/// <summary>The meetings of integrations, on LiveKit's state alone: names derived from the
/// integration and the reference, the rest sealed in the room's metadata. Nothing is stored.
/// Every operation throws <see cref="LiveKitUnavailableException"/> when LiveKit cannot answer.</summary>
public sealed class IntegrationMeetings(IIntegrationRooms rooms, MeetingNames names, MeetingSeal seal, IOptions<MeetyOptions> options, TimeProvider time)
{
    public const int MaxTimeoutSeconds = 86_400;

    /// <summary>Creates the meeting, or finds the running one when the same request comes again.</summary>
    public async Task<CreateOutcome> CreateAsync(IntegrationClient caller, MeetingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (Validate(caller, request) is { } invalid)
        {
            return invalid;
        }

        DateTimeOffset now = time.GetUtcNow();
        if (request.CreateBefore is { } deadline && now >= deadline)
        {
            return new CreateOutcome(CreateResult.TooLate);
        }

        string reference = request.Reference ?? MeetingNames.NewReference();
        MeetingPolicies policies = new(
            request.Access, request.StartTimeoutSeconds ?? 0, request.DepartureTimeoutSeconds ?? 0,
            request.MaxConnections ?? 0, request.MaxDurationMinutes ?? 0);

        // LiveKit ignores a creation for a running room (and would not compare anything): look first.
        if (await FindAsync(caller, reference, cancellationToken).ConfigureAwait(false) is { } running)
        {
            return Compare(running, policies, CreateResult.Existing);
        }

        MeetingRecord record = new(caller.Id, reference, policies, now.AddMinutes(EffectiveDuration(caller, policies)));
        string metadata = seal.Seal(record);
        LiveKitRoom room = await rooms.CreateAsync(
            new LiveKitRoomSpec(names.For(caller.Id, reference), metadata, policies.StartTimeoutSeconds, policies.DepartureTimeoutSeconds,
                EffectiveConnections(caller, policies)),
            cancellationToken).ConfigureAwait(false);

        // A creation that raced this one won: LiveKit returned its room unchanged.
        return string.Equals(room.Metadata, metadata, StringComparison.Ordinal)
            ? new CreateOutcome(CreateResult.Created, new FoundMeeting(room, record))
            : Compare(Open(caller, room), policies, CreateResult.Existing);
    }

    /// <summary>The running meeting of this reference, under any of its possible names; null when none runs.</summary>
    public async Task<FoundMeeting?> FindAsync(IntegrationClient caller, string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        IReadOnlyList<string> candidates = names.Candidates(caller.Id, reference);
        IReadOnlyList<LiveKitRoom> found = await rooms.ListRoomsAsync(candidates, cancellationToken).ConfigureAwait(false);

        // The current name first: after a rotation a meeting runs under one of them only.
        LiveKitRoom? room = candidates
            .Select(candidate => found.FirstOrDefault(entry => string.Equals(entry.Name, candidate, StringComparison.Ordinal)))
            .FirstOrDefault(entry => entry is not null);
        return room is null ? null : Open(caller, room);
    }

    /// <summary>The caller's running meetings whose metadata can be read (ownership comes from it;
    /// a room name cannot be turned back into an integration and a reference).</summary>
    public async Task<IReadOnlyList<FoundMeeting>> ListAsync(IntegrationClient caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        IReadOnlyList<LiveKitRoom> all = await rooms.ListRoomsAsync([], cancellationToken).ConfigureAwait(false);
        List<FoundMeeting> mine = [];
        foreach (LiveKitRoom room in all)
        {
            if (MeetingNames.IsMeetingRoom(room.Name) && Open(caller, room) is { Record: not null } meeting)
            {
                mine.Add(meeting);
            }
        }

        return mine;
    }

    public Task<IReadOnlyList<LiveKitParticipant>> ConnectionsAsync(FoundMeeting meeting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        return rooms.ParticipantsAsync(meeting.Room.Name, cancellationToken);
    }

    /// <summary>Ends the meeting; with <paramref name="occurrence"/> only that occurrence. Best effort:
    /// LiveKit deletes by name, so only a recreation between the two calls is hit.</summary>
    public async Task EndAsync(IntegrationClient caller, string reference, string? occurrence, CancellationToken cancellationToken)
    {
        if (await FindAsync(caller, reference, cancellationToken).ConfigureAwait(false) is { } meeting
            && (occurrence is null || string.Equals(occurrence, meeting.Occurrence, StringComparison.Ordinal)))
        {
            await rooms.DeleteAsync(meeting.Room.Name, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Disconnects one connection, when it is there. LiveKit removes by identity, so a
    /// reconnection of the same admission in the same instant is hit as well.</summary>
    public async Task RemoveConnectionAsync(IntegrationClient caller, string reference, string connection, CancellationToken cancellationToken)
    {
        if (await FindAsync(caller, reference, cancellationToken).ConfigureAwait(false) is not { } meeting)
        {
            return;
        }

        IReadOnlyList<LiveKitParticipant> connections = await ConnectionsAsync(meeting, cancellationToken).ConfigureAwait(false);
        if (connections.FirstOrDefault(entry =>
                ConnectionIdentity.TryParse(entry.Identity, out ConnectionIdentity identity)
                && string.Equals(identity.Connection, connection, StringComparison.Ordinal)) is { } target)
        {
            await rooms.RemoveParticipantAsync(meeting.Room.Name, target.Identity, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The room's record, when it can be read and is really this integration's.</summary>
    private FoundMeeting Open(IntegrationClient caller, LiveKitRoom room) =>
        seal.TryOpen(room.Metadata, out MeetingRecord record)
        && string.Equals(record.Integration, caller.Id, StringComparison.Ordinal)
        && names.Candidates(caller.Id, record.Reference).Contains(room.Name, StringComparer.Ordinal)
            ? new FoundMeeting(room, record)
            : new FoundMeeting(room, null);

    /// <summary>The same request again finds the same meeting; another one is a conflict. Unreadable
    /// metadata is a conflict too: Meety cannot tell.</summary>
    private static CreateOutcome Compare(FoundMeeting running, MeetingPolicies wanted, CreateResult same) =>
        running.Record?.Policies == wanted
            ? new CreateOutcome(same, running)
            : new CreateOutcome(CreateResult.Conflict, running);

    private CreateOutcome? Validate(IntegrationClient caller, MeetingRequest request)
    {
        if (request.Reference is not null && !MeetingNames.IsReference(request.Reference))
        {
            return Invalid("reference", $"Give 1 to {MeetingNames.MaxReferenceLength} letters, digits or -._~: characters, or leave it out.");
        }

        if (request.StartTimeoutSeconds is < 1 or > MaxTimeoutSeconds)
        {
            return Invalid("startTimeoutSeconds", $"Give 1 to {MaxTimeoutSeconds} seconds, or leave it out.");
        }

        if (request.DepartureTimeoutSeconds is < 1 or > MaxTimeoutSeconds)
        {
            return Invalid("departureTimeoutSeconds", $"Give 1 to {MaxTimeoutSeconds} seconds, or leave it out.");
        }

        int connectionLimit = ConnectionLimit(caller);
        if (request.MaxConnections is < 1 || (connectionLimit > 0 && request.MaxConnections > connectionLimit))
        {
            return Invalid("maxConnections", connectionLimit > 0 ? $"Give 1 to {connectionLimit}, or leave it out." : "Give 1 or more, or leave it out.");
        }

        int durationLimit = DurationLimit(caller);
        return request.MaxDurationMinutes is < 1 || request.MaxDurationMinutes > durationLimit
            ? Invalid("maxDurationMinutes", $"Give 1 to {durationLimit} minutes, or leave it out.")
            : null;
    }

    private static CreateOutcome Invalid(string field, string detail) => new(CreateResult.Invalid, Field: field, Detail: detail);

    private int ConnectionLimit(IntegrationClient caller) =>
        caller.MaxConnections > 0 ? caller.MaxConnections : options.Value.Integration.MaxConnections;

    private int DurationLimit(IntegrationClient caller) =>
        caller.MaxDurationMinutes > 0 ? caller.MaxDurationMinutes : options.Value.Integration.MaxDurationMinutes;

    private int EffectiveConnections(IntegrationClient caller, MeetingPolicies policies) =>
        policies.MaxConnections > 0 ? policies.MaxConnections : ConnectionLimit(caller);

    private int EffectiveDuration(IntegrationClient caller, MeetingPolicies policies) =>
        policies.MaxDurationMinutes > 0 ? policies.MaxDurationMinutes : DurationLimit(caller);
}
