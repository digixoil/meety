using Meety.Server.Api;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Meety.Server.Integrations;

/// <summary>Body of a meeting request. Every field is optional: an empty body gives an open meeting
/// with a name of Meety's choice and the server's limits.</summary>
/// <param name="Reference">The application's name for the meeting (1 to 128 of letters, digits and -._~:), for example
/// call:0b6f…. The same reference with the same settings finds the running meeting again; one reference per occurrence.</param>
/// <param name="Access">open (default): whoever has the meeting's link enters. restricted: only admissions enter.</param>
/// <param name="CreateBefore">Refuse the creation after this time (410): a late repetition creates nothing.</param>
/// <param name="StartTimeoutSeconds">The meeting ends when nobody joins within this time after creation.</param>
/// <param name="DepartureTimeoutSeconds">The meeting ends this long after the last connection left, unless somebody comes back.</param>
/// <param name="MaxConnections">Most connections at the same time, within the server's limit.</param>
/// <param name="MaxDurationMinutes">The meeting ends at the latest this long after creation, within the server's limit.</param>
public sealed record CreateMeetingRequest(
    string? Reference = null, string? Access = null, DateTimeOffset? CreateBefore = null, int? StartTimeoutSeconds = null,
    int? DepartureTimeoutSeconds = null, int? MaxConnections = null, int? MaxDurationMinutes = null);

/// <summary>A running meeting as created or found again.</summary>
/// <param name="Id">The meeting's address in this API: the reference, or Meety's choice when none was given.</param>
/// <param name="Occurrence">This life of the meeting. A meeting created again under the same id has another occurrence.</param>
/// <param name="Access">open or restricted.</param>
/// <param name="CreatedAt">When this occurrence began.</param>
/// <param name="EndsBy">When Meety ends it at the latest (within about a minute).</param>
public sealed record MeetingAnswer(string Id, string Occurrence, string Access, DateTimeOffset CreatedAt, DateTimeOffset EndsBy);

/// <summary>One connection in a meeting.</summary>
/// <param name="Participant">The participant (p_…), the same for all of its connections in this meeting.</param>
/// <param name="Connection">This connection (c_…), one per admission.</param>
/// <param name="JoinedAt">When it joined.</param>
public sealed record ConnectionAnswer(string Participant, string Connection, DateTimeOffset JoinedAt);

/// <summary>A meeting's state now.</summary>
/// <param name="Id">The id that was asked about.</param>
/// <param name="State">running: the meeting exists (also while nobody is in it). absent: no such meeting now, ended or never created.</param>
/// <param name="Occurrence">running only: this life of the meeting.</param>
/// <param name="CreatedAt">running only: when this occurrence began.</param>
/// <param name="PoliciesKnown">running only: false when Meety can no longer read the meeting's settings (after its key ring was
/// replaced); such a meeting can be asked about and ended, but admits nobody.</param>
/// <param name="Access">running with known policies: open or restricted.</param>
/// <param name="EndsBy">running with known policies: when Meety ends it at the latest.</param>
/// <param name="Connections">running only: who is connected now.</param>
public sealed record MeetingStatusAnswer(
    string Id, string State, string? Occurrence = null, DateTimeOffset? CreatedAt = null, bool? PoliciesKnown = null,
    string? Access = null, DateTimeOffset? EndsBy = null, IReadOnlyList<ConnectionAnswer>? Connections = null);

/// <summary>One running meeting in the list.</summary>
public sealed record MeetingSummary(string Id, string Occurrence, DateTimeOffset CreatedAt, int Connections);

/// <summary>The integration's running meetings.</summary>
public sealed record MeetingListAnswer(IReadOnlyList<MeetingSummary> Meetings);

/// <summary>The meetings of integrations: create (or find again), status, list and end.</summary>
public static class IntegrationMeetingEndpoints
{
    public const string Running = "running";
    public const string Absent = "absent";

    public static RouteGroupBuilder MapIntegrationMeetings(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        // Calls to LiveKit: the same bound on requests in progress as the browser's conference requests.
        group.MapPost("/meetings", CreateAsync)
            .AddEndpointFilter<UpstreamAdmissionFilter>()
            .WithName(IntegrationApiReference.CreateMeetingOperation)
            .WithSummary("Create a meeting, or find it again")
            .WithDescription(
                "Creates a meeting now. With a reference, the same request again returns the running meeting (200) with the same "
                + "occurrence, and a request with other settings is refused (409): repeating after a lost answer is safe. Without a "
                + "body the meeting is open, named by Meety, with the server's limits. Nothing is stored: the meeting lives in LiveKit "
                + "and ends by its timeouts, its maximum duration, or a DELETE.")
            // The optional body is described by the document only: content-type metadata would make
            // routing skip this endpoint for requests without a body.
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapGet("/meetings", ListAsync)
            .AddEndpointFilter<StatusAdmissionFilter>()
            .WithName(IntegrationApiReference.ListMeetingsOperation)
            .WithSummary("List the running meetings")
            .WithDescription(
                "This integration's running meetings whose settings Meety can read. For reconciliation: ask every few minutes at "
                + "most. A meeting that is missing here may still run with unreadable settings; ask for its status by id.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapGet("/meetings/{id}", StatusAsync)
            .AddEndpointFilter<StatusAdmissionFilter>()
            .WithName(IntegrationApiReference.MeetingStatusOperation)
            .WithSummary("Get a meeting's state")
            .WithDescription(
                "running with its occurrence and connections, or absent. Meety stores no meetings, so absent cannot tell an ended "
                + "meeting from one that never existed. 503 means that the state is not known now, never that the meeting has "
                + "ended. Asking creates nothing and does not keep the meeting alive.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapDelete("/meetings/{id}", EndAsync)
            .AddEndpointFilter<UpstreamAdmissionFilter>()
            .WithName(IntegrationApiReference.EndMeetingOperation)
            .WithSummary("End a meeting")
            .WithDescription(
                "Ends the meeting for everybody at once. With occurrence, only that occurrence: a late request cannot end a newer "
                + "one (best effort: only a recreation in the same instant is hit). 204 also when nothing runs; repeating is safe.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return group;
    }

    internal static async Task<Results<Created<MeetingAnswer>, Ok<MeetingAnswer>, ProblemHttpResult>> CreateAsync(
        HttpContext context, IntegrationMeetings meetings, CancellationToken cancellationToken)
    {
        (CreateMeetingRequest? body, ProblemHttpResult? unreadable) =
            await RequestBody.ReadOptionalAsync<CreateMeetingRequest>(context, cancellationToken).ConfigureAwait(false);
        if (unreadable is not null)
        {
            return unreadable;
        }

        body ??= new CreateMeetingRequest();
        if (!TryParseAccess(body.Access, out MeetingAccess access))
        {
            return IntegrationProblems.Invalid("access", "Give open or restricted, or leave it out.");
        }

        IntegrationClient caller = IntegrationKeyFilter.Caller(context);
        try
        {
            CreateOutcome outcome = await meetings.CreateAsync(caller, new MeetingRequest(
                body.Reference, access, body.CreateBefore, body.StartTimeoutSeconds, body.DepartureTimeoutSeconds,
                body.MaxConnections, body.MaxDurationMinutes), cancellationToken).ConfigureAwait(false);
            return outcome.Result switch
            {
                CreateResult.Created => TypedResults.Created(
                    $"{IntegrationEndpoints.Prefix}/v1/meetings/{Uri.EscapeDataString(outcome.Meeting!.Record!.Reference)}", Answer(outcome.Meeting)),
                CreateResult.Existing => TypedResults.Ok(Answer(outcome.Meeting!)),
                CreateResult.Conflict => IntegrationProblems.ReferenceConflict(),
                CreateResult.TooLate => IntegrationProblems.TooLate(),
                _ => IntegrationProblems.Invalid(outcome.Field!, outcome.Detail!),
            };
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }

    internal static async Task<Results<Ok<MeetingListAnswer>, ProblemHttpResult>> ListAsync(
        HttpContext context, IntegrationMeetings meetings, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<FoundMeeting> found = await meetings.ListAsync(IntegrationKeyFilter.Caller(context), cancellationToken).ConfigureAwait(false);
            return TypedResults.Ok(new MeetingListAnswer(
                [.. found.Select(meeting => new MeetingSummary(meeting.Record!.Reference, meeting.Occurrence, meeting.Room.CreatedAt, meeting.Room.Participants))]));
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }

    internal static async Task<Results<Ok<MeetingStatusAnswer>, ProblemHttpResult>> StatusAsync(
        string id, HttpContext context, IntegrationMeetings meetings, CancellationToken cancellationToken)
    {
        if (!MeetingNames.IsReference(id))
        {
            return TypedResults.Ok(new MeetingStatusAnswer(id, Absent));
        }

        try
        {
            if (await meetings.FindAsync(IntegrationKeyFilter.Caller(context), id, cancellationToken).ConfigureAwait(false) is not { } meeting)
            {
                return TypedResults.Ok(new MeetingStatusAnswer(id, Absent));
            }

            IReadOnlyList<LiveKitParticipant> connections = await meetings.ConnectionsAsync(meeting, cancellationToken).ConfigureAwait(false);
            List<ConnectionAnswer> answers = [];
            foreach (LiveKitParticipant participant in connections)
            {
                if (ConnectionIdentity.TryParse(participant.Identity, out ConnectionIdentity identity))
                {
                    answers.Add(new ConnectionAnswer(identity.Participant, identity.Connection, participant.JoinedAt));
                }
            }

            MeetingRecord? record = meeting.Record;
            return TypedResults.Ok(new MeetingStatusAnswer(
                id, Running, meeting.Occurrence, meeting.Room.CreatedAt, PoliciesKnown: record is not null,
                Access: record is null ? null : AccessName(record.Policies.Access), EndsBy: record?.EndsBy, Connections: answers));
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> EndAsync(
        string id, [FromQuery] string? occurrence, HttpContext context, IntegrationMeetings meetings, CancellationToken cancellationToken)
    {
        if (!MeetingNames.IsReference(id))
        {
            return TypedResults.NoContent();
        }

        try
        {
            await meetings.EndAsync(IntegrationKeyFilter.Caller(context), id, occurrence, cancellationToken).ConfigureAwait(false);
            return TypedResults.NoContent();
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }

    internal static string AccessName(MeetingAccess access) => access == MeetingAccess.Restricted ? "restricted" : "open";

    private static MeetingAnswer Answer(FoundMeeting meeting) =>
        new(meeting.Record!.Reference, meeting.Occurrence, AccessName(meeting.Record.Policies.Access), meeting.Room.CreatedAt, meeting.Record.EndsBy);

    private static bool TryParseAccess(string? value, out MeetingAccess access)
    {
        access = MeetingAccess.Open;
        switch (value)
        {
            case null or "open":
                return true;
            case "restricted":
                access = MeetingAccess.Restricted;
                return true;
            default:
                return false;
        }
    }
}

/// <summary>ProblemDetails answers of the integration meetings.</summary>
internal static class IntegrationProblems
{
    public const string ReferenceConflictType = "urn:meety:reference-conflict";
    public const string TooLateType = "urn:meety:too-late";
    public const string InvalidMeetingType = "urn:meety:invalid-meeting";

    public static ProblemHttpResult ReferenceConflict() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict, title: "Reference in use",
        detail: "A meeting with this reference runs with other settings.", type: ReferenceConflictType);

    public static ProblemHttpResult TooLate() => TypedResults.Problem(
        statusCode: StatusCodes.Status410Gone, title: "Too late",
        detail: "The request arrived after createBefore; nothing was created.", type: TooLateType);

    /// <summary>400 naming the field; <paramref name="detail"/> never repeats the value.</summary>
    public static ProblemHttpResult Invalid(string field, string detail) => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Invalid meeting request", detail: detail, type: InvalidMeetingType,
        extensions: new Dictionary<string, object?> { ["field"] = field });
}
