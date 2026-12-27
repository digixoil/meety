using Meety.Server.Api;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Identity;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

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
/// <param name="EndsBy">When it becomes due to end; Meety ends it at its next check, about a minute later while healthy.</param>
/// <param name="Link">open meetings only: the common link, for everybody, valid while this occurrence runs. Whoever has it
/// enters under a name of their own. Keep it confidential like the meeting itself.</param>
public sealed record MeetingAnswer(string Id, string Occurrence, string Access, DateTimeOffset CreatedAt, DateTimeOffset EndsBy, string? Link);

/// <summary>Body of an admission: one connection of one person.</summary>
/// <param name="Deliver">link (default): a link for Meety's page. credentials: LiveKit's address and a token, for a client of
/// the application's own. both.</param>
/// <param name="Participant">The application's value for this person in this meeting (1 to 128 characters, for example caller).
/// The same value gives the same participant; without it every admission is a participant of its own.</param>
/// <param name="DisplayName">The name the others see: 1 to 64 characters.</param>
/// <param name="Camera">Link only: camera on when entering (default false).</param>
/// <param name="Microphone">Link only: microphone on when entering (default false).</param>
/// <param name="Sound">Link only: the others are heard from the start (default true).</param>
/// <param name="JoinDirectly">Link only: enter at once, without the pre-join screen (default false).</param>
/// <param name="ExpiresInSeconds">Link only: how long the link can be used to enter, 1 to 900 (default 300). A connection that
/// exists goes on after it.</param>
/// <param name="OnLeave">Link only: stay (default), close the tab, return to returnUrl, or closeOrReturn.</param>
/// <param name="ReturnUrl">Link only, with return or closeOrReturn: an address within the integration's return origins.</param>
public sealed record AdmissionRequestBody(
    string DisplayName, string? Deliver = null, string? Participant = null, bool? Camera = null, bool? Microphone = null,
    bool? Sound = null, bool? JoinDirectly = null, int? ExpiresInSeconds = null, string? OnLeave = null, string? ReturnUrl = null);

/// <summary>What a client of the application's own needs to enter with one of LiveKit's SDKs.</summary>
/// <param name="ServerUrl">LiveKit's address.</param>
/// <param name="AccessToken">Valid for entering during expiresInSeconds; a connection goes on after it.</param>
/// <param name="ExpiresInSeconds">The time to enter.</param>
public sealed record MediaCredentials(string ServerUrl, string AccessToken, int ExpiresInSeconds);

/// <summary>An admission: the connection it makes, and what was asked for.</summary>
/// <param name="Participant">The participant (p_…), as in the meeting's connections.</param>
/// <param name="Connection">The connection this admission makes (c_…); used again, it replaces its own earlier connection.</param>
/// <param name="ExpiresAt">Until when the link can be used to enter.</param>
/// <param name="Link">With deliver link or both: the personal link. It lets whoever has it enter as this person until
/// expiresAt: give it to that person only.</param>
/// <param name="Credentials">With deliver credentials or both.</param>
public sealed record AdmissionAnswer(string Participant, string Connection, DateTimeOffset ExpiresAt, string? Link, MediaCredentials? Credentials);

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
/// <param name="Policies">running only: known, or unknown when Meety can no longer read the meeting's settings (after its key
/// ring was replaced); such a meeting can be asked about and ended, but admits nobody.</param>
/// <param name="Access">running with known policies: open or restricted.</param>
/// <param name="EndsBy">running with known policies: when it becomes due to end (ended at Meety's next check).</param>
/// <param name="Connections">running only: who is connected now.</param>
public sealed record MeetingStatusAnswer(
    string Id, string State, string? Occurrence = null, DateTimeOffset? CreatedAt = null, string? Policies = null,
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
    public const string PoliciesKnown = "known";
    public const string PoliciesUnknown = "unknown";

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
        group.MapPost("/meetings/{id}/admissions", AdmitAsync)
            .AddEndpointFilter<UpstreamAdmissionFilter>()
            .WithName(IntegrationApiReference.AdmitOperation)
            .WithSummary("Admit one connection")
            .WithDescription(
                "Lets one person enter a running meeting, open or restricted: with a personal link for Meety's page, with media "
                + "credentials for a client of the application's own, or both. Each admission is one connection; the same admission "
                + "used again (a reload) replaces its own connection, other admissions of the same participant stay. Refused while "
                + "the meeting is full (409; best effort) or when the participant has too many connections.")
            .Accepts<AdmissionRequestBody>("application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapDelete("/meetings/{id}/connections/{connection}", RemoveAsync)
            .AddEndpointFilter<UpstreamAdmissionFilter>()
            .WithName(IntegrationApiReference.RemoveConnectionOperation)
            .WithSummary("Remove one connection")
            .WithDescription(
                "Disconnects one connection; the others stay. Meety's page does not reconnect after it. It withdraws nothing: an "
                + "admission still valid can enter again. 204 also when the connection is not there; repeating is safe.")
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
        HttpContext context, IntegrationMeetings meetings, IntegrationAdmissions admissions, CancellationToken cancellationToken)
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
                    $"{IntegrationEndpoints.Prefix}/v1/meetings/{Uri.EscapeDataString(outcome.Meeting!.Record!.Reference)}", Answer(outcome.Meeting, admissions)),
                CreateResult.Existing => TypedResults.Ok(Answer(outcome.Meeting!, admissions)),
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
                id, Running, meeting.Occurrence, meeting.Room.CreatedAt, Policies: record is null ? PoliciesUnknown : PoliciesKnown,
                Access: record is null ? null : AccessName(record.Policies.Access), EndsBy: record?.EndsBy, Connections: answers));
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }

    internal static async Task<Results<Ok<AdmissionAnswer>, ProblemHttpResult>> AdmitAsync(
        string id, HttpContext context, IntegrationAdmissions admissions, IOptions<MeetyOptions> options, CancellationToken cancellationToken)
    {
        (AdmissionRequestBody? body, ProblemHttpResult? unreadable) =
            await RequestBody.ReadRequiredAsync<AdmissionRequestBody>(context, cancellationToken).ConfigureAwait(false);
        if (unreadable is not null)
        {
            return unreadable;
        }

        IntegrationClient caller = IntegrationKeyFilter.Caller(context);
        if (ReadAdmission(body!, caller) is not { } request)
        {
            return InvalidAdmission(body!, caller);
        }

        if (!MeetingNames.IsReference(id))
        {
            return ConferenceProblems.NotFound();
        }

        RequestOutcome.SetMeetingKind(context, MeetingKind.Integration);
        try
        {
            AdmissionOutcome<IssuedAdmission> outcome = await admissions.IssueAsync(context, caller, id, request, cancellationToken).ConfigureAwait(false);
            if (outcome.Value is not { } issued)
            {
                return outcome.Result switch
                {
                    AdmissionResult.Absent => ConferenceProblems.NotFound(),
                    AdmissionResult.PoliciesUnknown => IntegrationProblems.PoliciesUnknown(),
                    AdmissionResult.ParticipantLimit => IntegrationProblems.ParticipantLimit(),
                    AdmissionResult.LinkTooLong => IntegrationProblems.InvalidAdmission(
                        outcome.Field!, $"The link would exceed {AdmissionSeal.MaxLength} characters: give a shorter value."),
                    _ => ConferenceProblems.Full(),
                };
            }

            MediaCredentials? credentials = issued.AccessToken is { } token
                ? new MediaCredentials(options.Value.LiveKit.PublicUrl, token, (int)LiveKitAccessTokens.JoinTokenLifetime.TotalSeconds)
                : null;
            return TypedResults.Ok(new AdmissionAnswer(issued.Identity.Participant, issued.Identity.Connection, issued.ExpiresAt, issued.Link, credentials));
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> RemoveAsync(
        string id, string connection, HttpContext context, IntegrationMeetings meetings, CancellationToken cancellationToken)
    {
        if (!MeetingNames.IsReference(id) || !ConnectionIdentity.IsConnection(connection))
        {
            return TypedResults.NoContent();
        }

        try
        {
            await meetings.RemoveConnectionAsync(IntegrationKeyFilter.Caller(context), id, connection, cancellationToken).ConfigureAwait(false);
            return TypedResults.NoContent();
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

    private static MeetingAnswer Answer(FoundMeeting meeting, IntegrationAdmissions admissions) =>
        new(meeting.Record!.Reference, meeting.Occurrence, AccessName(meeting.Record.Policies.Access), meeting.Room.CreatedAt, meeting.Record.EndsBy,
            admissions.CommonLink(meeting));

    internal const string Link = "link";
    internal const string Credentials = "credentials";
    internal const string Both = "both";
    internal static readonly string[] LeaveNames = ["stay", "close", "return", "closeOrReturn"];
    private const int MaxReturnUrlLength = 2048;

    /// <summary>The request when every field is valid; null otherwise (<see cref="InvalidAdmission"/> names the field).</summary>
    private static AdmissionRequest? ReadAdmission(AdmissionRequestBody body, IntegrationClient caller)
    {
        if (FirstInvalidField(body, caller) is not null)
        {
            return null;
        }

        DisplayName.TryNormalize(body.DisplayName, out string displayName, out _);
        LeaveAction leave = (LeaveAction)Array.IndexOf(LeaveNames, body.OnLeave ?? LeaveNames[0]);
        string deliver = body.Deliver ?? Link;
        return new AdmissionRequest(
            body.Participant, displayName, deliver != Credentials, deliver != Link,
            new EntryOptions(body.Camera == true, body.Microphone == true, body.Sound != false, body.JoinDirectly == true, leave, body.ReturnUrl),
            TimeSpan.FromSeconds(body.ExpiresInSeconds ?? 300));
    }

    private static ProblemHttpResult InvalidAdmission(AdmissionRequestBody body, IntegrationClient caller)
    {
        (string field, string detail) = FirstInvalidField(body, caller)!.Value;
        return IntegrationProblems.InvalidAdmission(field, detail);
    }

    private static (string Field, string Detail)? FirstInvalidField(AdmissionRequestBody body, IntegrationClient caller)
    {
        if (body.Deliver is not (null or Link or Credentials or Both))
        {
            return ("deliver", "Give link, credentials or both, or leave it out.");
        }

        if (body.Participant is not null && !ParticipantValue.IsValid(body.Participant))
        {
            return ("participant", $"Give 1 to {ParticipantValue.MaxLength} characters without control characters, or leave it out.");
        }

        if (!DisplayName.TryNormalize(body.DisplayName, out _, out string nameError))
        {
            return ("displayName", nameError);
        }

        if (body.ExpiresInSeconds is < 1 || body.ExpiresInSeconds > (int)IntegrationAdmissions.MaxExpiry.TotalSeconds)
        {
            return ("expiresInSeconds", $"Give 1 to {(int)IntegrationAdmissions.MaxExpiry.TotalSeconds} seconds, or leave it out.");
        }

        if (body.OnLeave is not null && !LeaveNames.Contains(body.OnLeave, StringComparer.Ordinal))
        {
            return ("onLeave", "Give stay, close, return or closeOrReturn, or leave it out.");
        }

        bool returns = body.OnLeave is "return" or "closeOrReturn";
        if (returns != (body.ReturnUrl is not null))
        {
            return ("returnUrl", "Give it with return or closeOrReturn only.");
        }

        return body.ReturnUrl is { } url && !IsReturnAllowed(caller, url)
            ? ("returnUrl", "Give an http or https address within the integration's return origins.")
            : null;
    }

    private static bool IsReturnAllowed(IntegrationClient caller, string url) =>
        url.Length <= MaxReturnUrlLength
        && Uri.TryCreate(url, UriKind.Absolute, out Uri? target)
        && (target.Scheme == Uri.UriSchemeHttps || target.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(target.UserInfo)
        && caller.ReturnOrigins.Any(origin =>
            !string.IsNullOrWhiteSpace(origin)
            && string.Equals(origin.Trim().TrimEnd('/'), target.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase));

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
    public const string InvalidAdmissionType = "urn:meety:invalid-admission";
    public const string PoliciesUnknownType = "urn:meety:policies-unknown";
    public const string ParticipantLimitType = "urn:meety:participant-limit";
    public const string AdmissionInvalidType = "urn:meety:admission-invalid";
    public const string AdmissionExpiredType = "urn:meety:admission-expired";
    public const string MeetingEndedType = "urn:meety:meeting-ended";

    public static ProblemHttpResult PoliciesUnknown() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict, title: "Meeting settings unknown",
        detail: "Meety cannot read this meeting's settings, so it admits nobody. End it and create it again.", type: PoliciesUnknownType);

    public static ProblemHttpResult ParticipantLimit() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict, title: "Too many connections",
        detail: "This participant has the most connections allowed. Remove one first.", type: ParticipantLimitType);

    public static ProblemHttpResult InvalidAdmission(string field, string detail) => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Invalid admission request", detail: detail, type: InvalidAdmissionType,
        extensions: new Dictionary<string, object?> { ["field"] = field });

    // Meety's page: short, for the person who opened the link.
    public static ProblemHttpResult AdmissionInvalid() => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Link not valid", detail: "This link is not valid.", type: AdmissionInvalidType);

    public static ProblemHttpResult AdmissionExpired() => TypedResults.Problem(
        statusCode: StatusCodes.Status410Gone, title: "Link expired", detail: "This link has expired.", type: AdmissionExpiredType);

    public static ProblemHttpResult MeetingEnded() => TypedResults.Problem(
        statusCode: StatusCodes.Status410Gone, title: "Meeting ended", detail: "This meeting has ended.", type: MeetingEndedType);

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
