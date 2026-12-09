using Meety.Server.Api;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Identity;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

/// <summary>The browser API for meetings: start, look up, join, and plan. Browser policy lives here
/// (display name, creation code); the operations shared with the integration API are in
/// <see cref="ConferenceOperations"/> and their answers in <see cref="ConferenceProblems"/>.</summary>
public static class ConferenceEndpoints
{
    public static RouteGroupBuilder MapConferenceEndpoints(this RouteGroupBuilder api)
    {
        // Every conference request may call LiveKit: the total in progress is bounded.
        RouteGroupBuilder group = api.MapGroup("/conferences").WithTags("Conferences").AddEndpointFilter<UpstreamAdmissionFilter>();

        group.MapPost("/", CreateAsync).RequireRateLimiting(RateLimitPolicies.Create);
        group.MapGet("/{key}", GetAsync).RequireRateLimiting(RateLimitPolicies.Lookup);
        group.MapPost("/{key}/join", JoinAsync).RequireRateLimiting(RateLimitPolicies.Join);
        api.MapGet("/features", (CreationCodeGuard guard, ScheduledMeetings scheduled) =>
            TypedResults.Ok(new FeaturesResponse(guard.Required, scheduled.Enabled)));

        // Signing calls nothing: not counted by the upstream bound, but it costs a start's budget.
        api.MapPost("/scheduled-meetings", PlanAsync).WithTags("Conferences").RequireRateLimiting(RateLimitPolicies.Create);

        return api;
    }

    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> CreateAsync(
        HttpContext context, VisitorIdentity identity, CreationCodeGuard codes, RoomCreationCoordinator creator,
        IOptions<MeetyOptions> options, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        (CreateConferenceRequest? request, ProblemHttpResult? invalid) =
            await RequestBody.ReadOptionalAsync<CreateConferenceRequest>(context, cancellationToken).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        if (identity.GetDisplayName(context) is null)
        {
            return ConferenceProblems.NameRequired();
        }

        ILogger logger = loggers.CreateLogger(typeof(ConferenceEndpoints));
        if (CreationCodeProblem(codes, context, request?.CreationCode, logger) is { } codeRefused)
        {
            return codeRefused;
        }

        (string? key, ProblemHttpResult? notStarted) =
            await ConferenceOperations.StartInstantMeetingAsync(creator, context, cancellationToken).ConfigureAwait(false);
        if (notStarted is not null)
        {
            return notStarted;
        }

        logger.ConferenceCreated();
        return TypedResults.Created($"/api/conferences/{key}", new ConferenceResponse(key!, ConferenceOperations.InvitationUrl(options.Value, key!)));
    }

    internal static async Task<Results<Ok<ConferenceResponse>, ProblemHttpResult>> GetAsync(
        string key, string? launch, HttpContext context, ILiveKitRooms rooms, TestMeeting testMeeting, ScheduledMeetings scheduled, LaunchLinks launchLinks,
        TimeProvider time, IOptions<MeetyOptions> options, CancellationToken cancellationToken)
    {
        // The answer's url is always the plain link (what visitors copy and pass on); genuine launch
        // options come back separately, an invalid launch value is ignored.
        LaunchOptions? launchOptions = launchLinks.TryRead(key, launch);
        if (!InvitationKey.IsCanonical(key))
        {
            if (!scheduled.TryVerify(key, out ScheduledMeeting meeting))
            {
                return ConferenceProblems.NotFound();
            }

            // A genuine link always has an answer, running or not: the page shows its times and
            // state. Looking creates nothing.
            RequestOutcome.SetMeetingKind(context, MeetingKind.Scheduled);
            try
            {
                bool running = await rooms.RoomExistsAsync(meeting.RoomName, cancellationToken).ConfigureAwait(false);
                return TypedResults.Ok(new ConferenceResponse(
                    key, ConferenceOperations.InvitationUrl(options.Value, key), Schedule: ScheduleInfo.For(meeting, time.GetUtcNow(), running), Launch: launchOptions));
            }
            catch (LiveKitUnavailableException)
            {
                return ConferenceProblems.MediaUnavailable();
            }
        }

        // Always available, running or not: joining starts it again. A lookup alone (a link
        // preview, a reload) creates nothing.
        if (testMeeting.Is(key))
        {
            RequestOutcome.SetMeetingKind(context, MeetingKind.Test);
            return TypedResults.Ok(new ConferenceResponse(key, ConferenceOperations.InvitationUrl(options.Value, key), TestMeeting: true, Launch: launchOptions));
        }

        RequestOutcome.SetMeetingKind(context, MeetingKind.Instant);

        try
        {
            return await rooms.RoomExistsAsync(RoomName.For(key), cancellationToken).ConfigureAwait(false)
                ? TypedResults.Ok(new ConferenceResponse(key, ConferenceOperations.InvitationUrl(options.Value, key), Launch: launchOptions))
                : ConferenceProblems.NotFound();
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }

    internal static async Task<Results<Ok<JoinResponse>, ProblemHttpResult>> JoinAsync(
        string key, HttpContext context, VisitorIdentity identity, ILiveKitRooms rooms, LiveKitAccessTokens tokens,
        TestMeeting testMeeting, ScheduledMeetings scheduled, TimeProvider time, RoomCreationCoordinator creator,
        IOptions<MeetyOptions> options, MeetyMetrics metrics, SessionCorrelation correlation, BrowserReportCapability capabilities, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        // An invitation key names an "r_" room; only a genuine scheduled link names an "s_" room.
        ScheduledMeeting? meeting = null;
        if (!InvitationKey.IsCanonical(key))
        {
            if (!scheduled.TryVerify(key, out ScheduledMeeting verified))
            {
                return ConferenceProblems.NotFound();
            }

            meeting = verified;
        }

        string? displayName = identity.GetDisplayName(context);
        if (displayName is null)
        {
            return ConferenceProblems.NameRequired();
        }

        ILogger logger = loggers.CreateLogger(typeof(ConferenceEndpoints));
        MeetingKind kind = meeting is not null ? MeetingKind.Scheduled : testMeeting.Is(key) ? MeetingKind.Test : MeetingKind.Instant;
        RequestOutcome.SetMeetingKind(context, kind);
        string kindName = RequestOutcome.MeetingKindName(kind);
        string room = meeting?.RoomName ?? RoomName.For(key);
        try
        {
            RoomOccupancy? occupancy = await rooms.GetOccupancyAsync(room, cancellationToken).ConfigureAwait(false);
            if (occupancy is null)
            {
                logger.JoinRoomMissing(kindName);
            }

            if (occupancy is null && (testMeeting.Is(key) || meeting is not null))
            {
                ProblemHttpResult? notStarted = meeting is null
                    ? await RestartTestMeetingAsync(room, creator, context, logger, cancellationToken).ConfigureAwait(false)
                    : await StartScheduledMeetingAsync(meeting, creator, time, context, logger, cancellationToken).ConfigureAwait(false);
                if (notStarted is not null)
                {
                    return notStarted;
                }

                occupancy = await rooms.GetOccupancyAsync(room, cancellationToken).ConfigureAwait(false);
            }

            if (occupancy is null)
            {
                return ConferenceProblems.NotFound();
            }

            logger.JoinOccupancy(kindName, occupancy.Participants, occupancy.MaxParticipants);

            // LiveKit enforces the limit at connect time but tells the browser only that the
            // connection failed; checking here gives a clear answer (simultaneous joins still race).
            if (occupancy.IsFull)
            {
                return ConferenceProblems.Full();
            }
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }

        // A new participant id per intentional join: tabs and reloads never collide.
        string participantId = Guid.NewGuid().ToString("D");
        string token = tokens.CreateJoinToken(room, participantId, displayName);
        logger.JoinTokenIssued();
        metrics.Joined(kind);

        // Diagnostic profile: the browser's reports and LiveKit's events for this participant join this trace.
        correlation.RememberParticipant(participantId, context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpActivityFeature>()?.Activity);
        return TypedResults.Ok(new JoinResponse(options.Value.LiveKit.PublicUrl, token, participantId, displayName, correlation.Enabled ? capabilities.Issue(participantId) : null));
    }

    /// <summary>The test meeting has ended (or never ran): start it again, as a new meeting would be
    /// started, but without the creation code. The cap still applies. Null once the room exists.</summary>
    private static async Task<ProblemHttpResult?> RestartTestMeetingAsync(
        string room, RoomCreationCoordinator creator, HttpContext context, ILogger logger, CancellationToken cancellationToken)
    {
        RoomCreation started = await creator.CreateAsync(room, onlyIfMissing: true, cancellationToken).ConfigureAwait(false);
        if (started == RoomCreation.Created)
        {
            logger.TestMeetingStarted();
        }

        return ConferenceProblems.ForCreation(started, context);
    }

    /// <summary>A scheduled meeting that is not running: its link may start it from the opening until
    /// the planned end. The whole condition is asked again inside the creation turn, which a join may
    /// wait for, and once more right before creating. Null once the room exists.</summary>
    private static async Task<ProblemHttpResult?> StartScheduledMeetingAsync(
        ScheduledMeeting meeting, RoomCreationCoordinator creator, TimeProvider time, HttpContext context, ILogger logger,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        RoomCreation started = meeting.MayStartAt(now)
            ? await creator.CreateAsync(
                meeting.RoomName, onlyIfMissing: true, cancellationToken, stillAllowed: () => meeting.MayStartAt(time.GetUtcNow())).ConfigureAwait(false)
            : RoomCreation.NotAllowed;
        if (started == RoomCreation.NotAllowed)
        {
            logger.ScheduledStartRefused();
            return ConferenceProblems.ScheduleNotAllowed(meeting, time.GetUtcNow());
        }

        if (started == RoomCreation.Created)
        {
            logger.ScheduledMeetingStarted();
        }

        return ConferenceProblems.ForCreation(started, context);
    }

    /// <summary>Signs a scheduled meeting for a visitor of the start page: same code rule as starting.</summary>
    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> PlanAsync(
        HttpContext context, CreationCodeGuard codes, ScheduledMeetings scheduled, TimeProvider time,
        IOptions<MeetyOptions> options, MeetyMetrics metrics, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (!scheduled.Enabled)
        {
            return ConferenceProblems.FeatureOff();
        }

        (ScheduleRequest? request, ProblemHttpResult? invalid) = await RequestBody.ReadRequiredAsync<ScheduleRequest>(context, cancellationToken).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        ILogger logger = loggers.CreateLogger(typeof(ConferenceEndpoints));
        if (CreationCodeProblem(codes, context, request!.CreationCode, logger) is { } codeRefused)
        {
            return codeRefused;
        }

        return ConferenceOperations.PlanScheduledMeeting(scheduled, request, time, options.Value, metrics, PlanningSource.Browser, logger);
    }

    /// <summary>The answer for a wrong, missing or locked-out creation code; null when accepted.</summary>
    private static ProblemHttpResult? CreationCodeProblem(CreationCodeGuard codes, HttpContext context, string? code, ILogger logger)
    {
        switch (codes.Evaluate(RateLimitPolicies.ClientKey(context), code))
        {
            case CreationCodeResult.LockedOut:
                logger.CreationCodeLockedOut();
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status429TooManyRequests, title: "Too many wrong codes",
                    detail: "Too many wrong codes. Try again in 15 minutes.", type: RateLimitPolicies.RateLimitedType);
            case CreationCodeResult.Missing:
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status403Forbidden, title: "Code required",
                    detail: "Starting a meeting on this server needs a code.", type: "urn:meety:creation-code-required");
            case CreationCodeResult.Wrong:
                logger.CreationCodeRejected();
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status403Forbidden, title: "Wrong code",
                    detail: "The code is not correct.", type: "urn:meety:creation-code-invalid");
            default:
                return null;
        }
    }
}
