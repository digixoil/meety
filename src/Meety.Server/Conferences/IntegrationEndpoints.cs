using Meety.Server.Api;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Identity;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

/// <summary>Body of a scheduled-meeting request: ISO 8601 times with an offset (for example
/// <c>2026-12-14T09:00:00Z</c>), rounded down to whole seconds.</summary>
/// <param name="StartsAt">Planned start. May lie in the past (the meeting is then open at once).</param>
/// <param name="EndsAt">Planned end: after the start, at most MaxHours (default 12) later, and at most MaxDaysAhead (default 90) days from now.</param>
/// <param name="OpensAt">From when the link may start the meeting; default 15 minutes before the start. A time in the past means now.</param>
public sealed record IntegrationScheduleRequest(DateTimeOffset StartsAt, DateTimeOffset EndsAt, DateTimeOffset? OpensAt = null);

/// <summary>Optional body of an instant-meeting request: how the link opens for everyone who
/// follows it. All default to false; without any of them the link is the plain meeting link.</summary>
/// <param name="Camera">The camera is on when the visitor joins (the browser asks for permission as usual).</param>
/// <param name="Microphone">The microphone is on when the visitor joins.</param>
/// <param name="JoinDirectly">Join at once, without the pre-join screen; a visitor without a saved name gives it first.</param>
/// <param name="CloseOnLeave">After leaving, the meeting's tab closes; where the browser keeps it, a page says it can be closed.</param>
public sealed record IntegrationMeetingRequest(bool? Camera = null, bool? Microphone = null, bool? JoinDirectly = null, bool? CloseOnLeave = null);

/// <summary>Whether a meeting is running now.</summary>
/// <param name="Key">The key that was asked about.</param>
/// <param name="Running">True while the meeting exists, also while nobody is in it yet. False: there is no such meeting now.</param>
/// <param name="Schedule">Scheduled meetings only: the planned times and where the meeting stands now. Null for an ordinary meeting.</param>
public sealed record IntegrationMeetingStatus(string Key, bool Running, ScheduleInfo? Schedule);

/// <summary>Body of a request for media credentials: who enters the meeting.</summary>
/// <param name="DisplayName">The name the others see: 1 to 64 characters.</param>
/// <param name="Participant">The application's own value for this participant in this meeting, 1 to 128 characters. With the same value a
/// new connection replaces the earlier one of the same participant. Without it every answer is for a further participant.</param>
public sealed record IntegrationMediaCredentialsRequest(string DisplayName, string? Participant = null);

/// <summary>What a LiveKit client needs to enter the meeting.</summary>
/// <param name="ServerUrl">LiveKit's address, for the client's connect call.</param>
/// <param name="AccessToken">The token for the same call. Whoever has it can enter as this participant: give it to that person's client only.</param>
/// <param name="ExpiresInSeconds">How long the token can be used to enter. A connection that exists goes on after it.</param>
public sealed record IntegrationMediaCredentials(string ServerUrl, string AccessToken, int ExpiresInSeconds);

/// <summary>The optional API for other applications: a scheduled meeting's link, an ordinary
/// meeting started now, media credentials for one, or whether a meeting is running. Mapped only when at least one key is
/// configured; without keys every <c>/integration</c> path answers 404. Callers are servers: the API middleware applies its JSON,
/// size and no-store rules here too, but not the browser same-origin rule.</summary>
public static class IntegrationEndpoints
{
    public const string Prefix = "/integration";

    public static IEndpointRouteBuilder MapIntegrationEndpoints(this IEndpointRouteBuilder app, IntegrationKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (!keys.Enabled)
        {
            return app;
        }

        RouteGroupBuilder group = app.MapGroup(Prefix + "/v1")
            .WithTags("Meetings")
            .WithGroupName(IntegrationApiReference.GroupName)
            .AddEndpointFilter<RequestOutcomeFilter>()
            .AddEndpointFilter<IntegrationKeyFilter>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        group.MapPost("/scheduled-meetings", ScheduleAsync)
            .WithName(IntegrationApiReference.ScheduleMeetingOperation)
            .WithSummary("Get a scheduled meeting's link")
            .WithDescription(
                "Signs a link for a meeting at a planned time; nothing is created and nothing is stored. The link starts the "
                + "meeting when someone joins between opensAt and endsAt; while it runs everyone with the link joins it, also "
                + "after endsAt; after endsAt a meeting that is not running cannot be started again. One link for everyone; "
                + "it cannot be withdrawn and cannot be produced again: store it. 404 when the server has no signing secret.")
            .Accepts<IntegrationScheduleRequest>("application/json")
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        // Starting calls LiveKit: the same bound on requests in progress as the browser's conference requests.
        group.MapPost("/meetings", StartAsync)
            .AddEndpointFilter<UpstreamAdmissionFilter>()
            .WithName(IntegrationApiReference.StartMeetingOperation)
            .WithSummary("Start an ordinary meeting now")
            .WithDescription(
                "Starts an ordinary meeting and returns its link, for example after a call is answered. The meeting exists "
                + "from this answer; if nobody joins within the server's empty timeout (5 minutes in the Compose example) it "
                + "ends. Send the link at once. A repeated request starts another meeting. The optional body says how the "
                + "link opens (camera, microphone, joining without the pre-join screen, closing after leaving); the options are signed into the "
                + "link's launch parameter, so they cannot be added to other links, and expire after the server's LaunchMinutes "
                + "(default 15): open the link at once.")
            // The optional body is described by the document only: content-type metadata would make
            // routing skip this endpoint for requests without a body.
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapGet("/meetings/{key}", StatusAsync)
            .AddEndpointFilter<StatusAdmissionFilter>()
            .WithName(IntegrationApiReference.MeetingStatusOperation)
            .WithSummary("Ask whether a meeting is running")
            .WithDescription(
                "For the key of an ordinary or a scheduled meeting. Asking creates nothing, changes nothing and does not keep the "
                + "meeting alive. running is false when there is no such meeting now; Meety stores no meetings, so it cannot tell an "
                + "ended one from one that never existed. 503 means that the state is not known now, never that the meeting has "
                + "ended. 404 with the type urn:meety:conference-not-found means that the key is not a meeting key of this server. "
                + "Ask about a meeting every 30 seconds at most.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapPost("/meetings/{key}/media-credentials", IssueMediaCredentialsAsync)
            .AddEndpointFilter<UpstreamAdmissionFilter>()
            .WithName(IntegrationApiReference.MediaCredentialsOperation)
            .WithSummary("Get media credentials for one participant")
            .WithDescription(
                "For a client that shows the conversation itself, with one of LiveKit's SDKs, instead of opening the meeting's link. "
                + "The meeting must be running; this starts none. Asking changes nothing: it can be repeated, and credentials that are "
                + "not used expire. Only when a client enters does it replace an earlier connection of the same participant, which then "
                + "ends with LiveKit's reason DUPLICATE_IDENTITY. The participant's own earlier connection does not count for a full meeting.")
            .Accepts<IntegrationMediaCredentialsRequest>("application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return app;
    }

    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> ScheduleAsync(
        HttpContext context, ScheduledMeetings scheduled, TimeProvider time, IOptions<MeetyOptions> options,
        MeetyMetrics metrics, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (!scheduled.Enabled)
        {
            return ConferenceProblems.FeatureOff();
        }

        (ScheduleRequest? request, ProblemHttpResult? invalid) =
            await RequestBody.ReadRequiredAsync<ScheduleRequest>(context, cancellationToken).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        return ConferenceOperations.PlanScheduledMeeting(
            scheduled, request!, time, options.Value, metrics, PlanningSource.Integration, loggers.CreateLogger(typeof(IntegrationEndpoints)));
    }

    // The start page's start without a display name or code: same key, same coordinator, same cap.
    // The room closes after LiveKit's empty timeout if nobody joins. (A plain comment: XML comments on
    // endpoint handlers become the published OpenAPI summary.)
    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> StartAsync(
        HttpContext context, RoomCreationCoordinator creator, LaunchLinks launchLinks, IOptions<MeetyOptions> options,
        ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        // Optional body: no body, an empty body and JSON null all mean "plain link". Read before
        // anything is created, so a bad body creates nothing.
        (IntegrationMeetingRequest? request, ProblemHttpResult? invalid) =
            await RequestBody.ReadOptionalAsync<IntegrationMeetingRequest>(context, cancellationToken).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        (string? key, ProblemHttpResult? notStarted) =
            await ConferenceOperations.StartInstantMeetingAsync(creator, context, cancellationToken).ConfigureAwait(false);
        if (notStarted is not null)
        {
            return notStarted;
        }

        loggers.CreateLogger(typeof(IntegrationEndpoints)).ConferenceCreated();
        LaunchOptions launch = new(request?.Camera == true, request?.Microphone == true, request?.JoinDirectly == true, request?.CloseOnLeave == true);
        (string url, LaunchOptions? signed) = launchLinks.Sign(ConferenceOperations.InvitationUrl(options.Value, key!), key!, launch);
        return TypedResults.Created($"/api/conferences/{key}", new ConferenceResponse(key!, url, Launch: signed));
    }

    // One room lookup. The test meeting is not special here: its key says whether it runs now.
    internal static async Task<Results<Ok<IntegrationMeetingStatus>, ProblemHttpResult>> StatusAsync(
        string key, HttpContext context, ILiveKitRooms rooms, ScheduledMeetings scheduled, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!TryFindRoom(key, scheduled, out string room, out ScheduledMeeting? meeting))
        {
            return ConferenceProblems.NotFound();
        }

        RequestOutcome.SetMeetingKind(context, meeting is null ? MeetingKind.Instant : MeetingKind.Scheduled);
        try
        {
            bool running = await rooms.RoomExistsAsync(room, cancellationToken).ConfigureAwait(false);
            return TypedResults.Ok(new IntegrationMeetingStatus(
                key, running, meeting is null ? null : ScheduleInfo.For(meeting, time.GetUtcNow(), running)));
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }

    // The same admission as a join on Meety's page, for a name and a participant the application vouches for.
    internal static async Task<Results<Ok<IntegrationMediaCredentials>, ProblemHttpResult>> IssueMediaCredentialsAsync(
        string key, HttpContext context, ILiveKitRooms rooms, ParticipantAdmission admission, LiveKitAccessTokens tokens,
        ScheduledMeetings scheduled, TestMeeting testMeeting, IOptions<MeetyOptions> options, CancellationToken cancellationToken)
    {
        (MediaCredentialsBody? request, ProblemHttpResult? invalid) =
            await RequestBody.ReadRequiredAsync<MediaCredentialsBody>(context, cancellationToken).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        if (string.IsNullOrWhiteSpace(request!.DisplayName))
        {
            return ConferenceProblems.NameRequired();
        }

        if (!DisplayName.TryNormalize(request.DisplayName, out string displayName, out string nameError))
        {
            return ConferenceProblems.InvalidName(nameError);
        }

        if (request.Participant is { } value && !ParticipantValue.IsValid(value))
        {
            return ConferenceProblems.InvalidParticipant();
        }

        if (!TryFindRoom(key, scheduled, out string room, out ScheduledMeeting? meeting))
        {
            return ConferenceProblems.NotFound();
        }

        MeetingKind kind = meeting is not null ? MeetingKind.Scheduled : testMeeting.Is(key) ? MeetingKind.Test : MeetingKind.Instant;
        RequestOutcome.SetMeetingKind(context, kind);
        string participantId = request.Participant is { } participant ? tokens.ParticipantId(room, participant) : Guid.NewGuid().ToString("D");
        try
        {
            if (await rooms.GetOccupancyAsync(room, cancellationToken).ConfigureAwait(false) is not { } occupancy)
            {
                return ConferenceProblems.NotFound();
            }

            (string? token, ProblemHttpResult? refused) = await admission.AdmitAsync(
                context, new Entrant(room, kind, participantId, displayName, MayBeInside: request.Participant is not null), occupancy, cancellationToken).ConfigureAwait(false);
            return refused is not null
                ? refused
                : TypedResults.Ok(new IntegrationMediaCredentials(
                    options.Value.LiveKit.PublicUrl, token!, (int)LiveKitAccessTokens.JoinTokenLifetime.TotalSeconds));
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }

    /// <summary>The room of a meeting key: an ordinary one, or a genuine scheduled one. Asks nobody.</summary>
    private static bool TryFindRoom(string key, ScheduledMeetings scheduled, out string room, out ScheduledMeeting? meeting)
    {
        meeting = null;
        if (InvitationKey.IsCanonical(key))
        {
            room = RoomName.For(key);
            return true;
        }

        if (!scheduled.TryVerify(key, out ScheduledMeeting verified))
        {
            room = string.Empty;
            return false;
        }

        meeting = verified;
        room = verified.RoomName;
        return true;
    }

    /// <summary><see cref="IntegrationMediaCredentialsRequest"/> as it arrives: a missing name gets an answer of its own.</summary>
    private sealed record MediaCredentialsBody(string? DisplayName, string? Participant);
}
