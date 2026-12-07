using Meety.Server.Api;
using Meety.Server.Hosting;
using Meety.Server.Identity;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

/// <summary>A meeting's link. <c>TestMeeting</c>: the operator's test meeting, whose link keeps working.
/// <c>Schedule</c>: only for scheduled meetings. <c>Launch</c>: only when the link carries signed
/// launch options (see <see cref="LaunchLinks"/>).</summary>
public sealed record ConferenceResponse(string Key, string Url, bool TestMeeting = false, ScheduleInfo? Schedule = null, LaunchOptions? Launch = null);

/// <summary>A scheduled meeting's planned times and where it stands now (server time;
/// <c>State</c> is one of <see cref="ScheduleStates"/>).</summary>
public sealed record ScheduleInfo(DateTimeOffset OpensAt, DateTimeOffset StartsAt, DateTimeOffset EndsAt, DateTimeOffset Now, string State, bool Running)
{
    public static ScheduleInfo For(ScheduledMeeting meeting, DateTimeOffset now, bool running) => new(
        meeting.OpensAt, meeting.StartsAt, meeting.EndsAt, DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()),
        meeting.StateAt(now, running), running);
}

/// <summary>Body of a planning request. Times are ISO 8601 with an offset (<c>Z</c> or <c>+01:00</c>).</summary>
public sealed record ScheduleRequest(string? CreationCode, string? OpensAt, string? StartsAt, string? EndsAt);

public sealed record JoinResponse(string ServerUrl, string AccessToken, string ParticipantId, string DisplayName);

/// <summary>Optional body of <c>POST /api/conferences</c>.</summary>
public sealed record CreateConferenceRequest(string? CreationCode);

/// <summary>What the browser needs to know before offering to start a meeting.</summary>
public sealed record FeaturesResponse(bool CreationCodeRequired, bool SchedulingAvailable = false);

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
        // Optional JSON body, read here: a declared optional body would make routing skip this
        // endpoint for requests without a content type (the API middleware already enforces JSON
        // and the size). No body, an empty body and JSON null all mean "no code".
        CreateConferenceRequest? request = null;
        if (RequestBody.CanHaveBody(context))
        {
            try
            {
                request = await context.Request.ReadFromJsonAsync<CreateConferenceRequest>(cancellationToken).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                return InvalidBody();
            }
            catch (BadHttpRequestException exception)
            {
                return TypedResults.Problem(statusCode: exception.StatusCode, title: exception.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? "Request body too large" : "Invalid request body");
            }
        }

        if (identity.GetDisplayName(context) is null)
        {
            return NameRequired();
        }

        ILogger logger = loggers.CreateLogger(typeof(ConferenceEndpoints));
        if (CodeRefusal(codes, context, request?.CreationCode, logger) is { } codeRefused)
        {
            return codeRefused;
        }

        string key = InvitationKey.Create();
        try
        {
            if (Refusal(await creator.CreateAsync(RoomName.For(key), onlyIfMissing: false, cancellationToken).ConfigureAwait(false), context) is { } refused)
            {
                return refused;
            }
        }
        catch (LiveKitUnavailableException)
        {
            return MediaUnavailable();
        }

        logger.ConferenceCreated();
        return TypedResults.Created($"/api/conferences/{key}", new ConferenceResponse(key, InvitationUrl(options.Value, key)));
    }

    internal static async Task<Results<Ok<ConferenceResponse>, ProblemHttpResult>> GetAsync(
        string key, string? launch, ILiveKitRooms rooms, TestMeeting testMeeting, ScheduledMeetings scheduled, LaunchLinks launchLinks,
        TimeProvider time, IOptions<MeetyOptions> options, CancellationToken cancellationToken)
    {
        // The answer's url is always the plain link (what visitors copy and pass on); genuine launch
        // options come back separately, an invalid launch value is ignored.
        LaunchOptions? launchOptions = launchLinks.TryRead(key, launch);
        if (!InvitationKey.IsCanonical(key))
        {
            if (!scheduled.TryVerify(key, out ScheduledMeeting meeting))
            {
                return NotFound();
            }

            // A genuine link always has an answer, running or not: the page shows its times and
            // state. Looking creates nothing.
            try
            {
                bool running = await rooms.RoomExistsAsync(meeting.RoomName, cancellationToken).ConfigureAwait(false);
                return TypedResults.Ok(new ConferenceResponse(
                    key, InvitationUrl(options.Value, key), Schedule: ScheduleInfo.For(meeting, time.GetUtcNow(), running), Launch: launchOptions));
            }
            catch (LiveKitUnavailableException)
            {
                return MediaUnavailable();
            }
        }

        // Always available, running or not: joining starts it again. A lookup alone (a link
        // preview, a reload) creates nothing.
        if (testMeeting.Is(key))
        {
            return TypedResults.Ok(new ConferenceResponse(key, InvitationUrl(options.Value, key), TestMeeting: true, Launch: launchOptions));
        }

        try
        {
            return await rooms.RoomExistsAsync(RoomName.For(key), cancellationToken).ConfigureAwait(false)
                ? TypedResults.Ok(new ConferenceResponse(key, InvitationUrl(options.Value, key), Launch: launchOptions))
                : NotFound();
        }
        catch (LiveKitUnavailableException)
        {
            return MediaUnavailable();
        }
    }

    internal static async Task<Results<Ok<JoinResponse>, ProblemHttpResult>> JoinAsync(
        string key, HttpContext context, VisitorIdentity identity, ILiveKitRooms rooms, LiveKitAccessTokens tokens,
        TestMeeting testMeeting, ScheduledMeetings scheduled, TimeProvider time, RoomCreationCoordinator creator,
        IOptions<MeetyOptions> options, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        // An invitation key names an "r_" room; only a genuine scheduled link names an "s_" room.
        ScheduledMeeting? meeting = null;
        if (!InvitationKey.IsCanonical(key))
        {
            if (!scheduled.TryVerify(key, out ScheduledMeeting verified))
            {
                return NotFound();
            }

            meeting = verified;
        }

        string? displayName = identity.GetDisplayName(context);
        if (displayName is null)
        {
            return NameRequired();
        }

        ILogger logger = loggers.CreateLogger(typeof(ConferenceEndpoints));
        string room = meeting?.RoomName ?? RoomName.For(key);
        try
        {
            RoomOccupancy? occupancy = await rooms.GetOccupancyAsync(room, cancellationToken).ConfigureAwait(false);
            if (occupancy is null && testMeeting.Is(key))
            {
                // The test meeting has ended (or never ran): start it again, as a new meeting
                // would be started, but without the creation code. The cap still applies.
                RoomCreation started = await creator.CreateAsync(room, onlyIfMissing: true, cancellationToken).ConfigureAwait(false);
                if (Refusal(started, context) is { } refused)
                {
                    return refused;
                }

                if (started == RoomCreation.Created)
                {
                    logger.TestMeetingStarted();
                }

                occupancy = await rooms.GetOccupancyAsync(room, cancellationToken).ConfigureAwait(false);
            }
            else if (occupancy is null && meeting is not null)
            {
                // Not running: the link may start it from the opening until the planned end. The
                // whole condition is asked again inside the creation turn, which a join may wait
                // for, and once more right before creating.
                DateTimeOffset now = time.GetUtcNow();
                if (!meeting.MayStartAt(now))
                {
                    logger.ScheduledStartRefused();
                    return ScheduleRefusal(meeting, now);
                }

                RoomCreation started = await creator.CreateAsync(
                    room, onlyIfMissing: true, cancellationToken, stillAllowed: () => meeting.MayStartAt(time.GetUtcNow())).ConfigureAwait(false);
                if (started == RoomCreation.NotAllowed)
                {
                    logger.ScheduledStartRefused();
                    return ScheduleRefusal(meeting, time.GetUtcNow());
                }

                if (Refusal(started, context) is { } refused)
                {
                    return refused;
                }

                if (started == RoomCreation.Created)
                {
                    logger.ScheduledMeetingStarted();
                }

                occupancy = await rooms.GetOccupancyAsync(room, cancellationToken).ConfigureAwait(false);
            }

            if (occupancy is null)
            {
                return NotFound();
            }

            // LiveKit enforces the limit at connect time but tells the browser only that the
            // connection failed; checking here gives a clear answer (simultaneous joins still race).
            if (occupancy.IsFull)
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status409Conflict, title: "Meeting full",
                    detail: "The meeting is full. Try again later.", type: "urn:meety:conference-full");
            }
        }
        catch (LiveKitUnavailableException)
        {
            return MediaUnavailable();
        }

        // A new participant id per intentional join: tabs and reloads never collide.
        string participantId = Guid.NewGuid().ToString("D");
        string token = tokens.CreateJoinToken(room, participantId, displayName);
        logger.JoinTokenIssued();
        return TypedResults.Ok(new JoinResponse(options.Value.LiveKit.PublicUrl, token, participantId, displayName));
    }

    /// <summary>Signs a scheduled meeting for a visitor of the start page: same code rule as starting.</summary>
    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> PlanAsync(
        HttpContext context, CreationCodeGuard codes, ScheduledMeetings scheduled, TimeProvider time,
        IOptions<MeetyOptions> options, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (!scheduled.Enabled)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound);
        }

        (ScheduleRequest? request, ProblemHttpResult? invalid) = await ReadScheduleRequestAsync(context, cancellationToken).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        ILogger logger = loggers.CreateLogger(typeof(ConferenceEndpoints));
        if (CodeRefusal(codes, context, request!.CreationCode, logger) is { } codeRefused)
        {
            return codeRefused;
        }

        return Sign(scheduled, request, time, options.Value, logger);
    }

    /// <summary>Reads a planning body (also used by the integration API): JSON object required.</summary>
    internal static async Task<(ScheduleRequest? Request, ProblemHttpResult? Problem)> ReadScheduleRequestAsync(
        HttpContext context, CancellationToken cancellationToken)
    {
        if (!RequestBody.CanHaveBody(context))
        {
            return (null, InvalidBody());
        }

        try
        {
            ScheduleRequest? request = await context.Request.ReadFromJsonAsync<ScheduleRequest>(cancellationToken).ConfigureAwait(false);
            return request is null ? (null, InvalidBody()) : (request, null);
        }
        catch (System.Text.Json.JsonException)
        {
            return (null, InvalidBody());
        }
        catch (BadHttpRequestException exception)
        {
            return (null, TypedResults.Problem(statusCode: exception.StatusCode, title: exception.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? "Request body too large" : "Invalid request body"));
        }
    }

    /// <summary>Checks the times, signs, and answers 201 with the link (or 400 naming the field).</summary>
    internal static Results<Created<ConferenceResponse>, ProblemHttpResult> Sign(
        ScheduledMeetings scheduled, ScheduleRequest request, TimeProvider time, MeetyOptions options, ILogger logger)
    {
        if (!TryParseTime(request.StartsAt, required: true, out DateTimeOffset? startsAt))
        {
            return InvalidTime("startsAt", "Give the start as an ISO 8601 time with an offset, for example 2026-12-14T09:00:00Z.");
        }

        if (!TryParseTime(request.EndsAt, required: true, out DateTimeOffset? endsAt))
        {
            return InvalidTime("endsAt", "Give the end as an ISO 8601 time with an offset, for example 2026-12-14T10:00:00Z.");
        }

        if (!TryParseTime(request.OpensAt, required: false, out DateTimeOffset? opensAt))
        {
            return InvalidTime("opensAt", "Give the opening as an ISO 8601 time with an offset, or leave it out.");
        }

        if (scheduled.Plan(startsAt!.Value, endsAt!.Value, opensAt, out SchedulePlanError? error) is not { } planned)
        {
            return InvalidTime(error!.Field, error.Detail);
        }

        logger.ScheduledMeetingPlanned();
        return TypedResults.Created(
            $"/api/conferences/{planned.Token}",
            new ConferenceResponse(planned.Token, InvitationUrl(options, planned.Token), Schedule: ScheduleInfo.For(planned.Meeting, time.GetUtcNow(), running: false)));
    }

    /// <summary>Strict: ISO 8601 with a date, a time and an explicit offset; a time without an offset
    /// would silently use the server's zone.</summary>
    internal static bool TryParseTime(string? value, bool required, out DateTimeOffset? result)
    {
        result = null;
        if (value is null)
        {
            return !required;
        }

        if (value.Length is < 17 or > 40
            || !System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$")
            || !DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTimeOffset parsed))
        {
            return false;
        }

        result = parsed.ToUniversalTime();
        return true;
    }

    /// <summary>The answer for a wrong, missing or locked-out creation code; null when accepted.</summary>
    private static ProblemHttpResult? CodeRefusal(CreationCodeGuard codes, HttpContext context, string? code, ILogger logger)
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

    /// <summary>409 for a genuine scheduled link that may not start its meeting now, with its times.</summary>
    private static ProblemHttpResult ScheduleRefusal(ScheduledMeeting meeting, DateTimeOffset now)
    {
        bool ended = now >= meeting.EndsAt;
        return TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: ended ? "Meeting ended" : "Meeting not open yet",
            detail: ended ? "This meeting has ended and can no longer be started." : "This meeting cannot be opened yet.",
            type: ended ? ScheduleProblemTypes.Ended : ScheduleProblemTypes.NotOpen,
            extensions: new Dictionary<string, object?> { ["schedule"] = ScheduleInfo.For(meeting, now, running: false) });
    }

    private static ProblemHttpResult InvalidTime(string field, string detail) => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Invalid schedule", detail: detail, type: "urn:meety:invalid-schedule",
        extensions: new Dictionary<string, object?> { ["field"] = field });

    /// <summary>The answer for a start that created nothing; null when the room exists.</summary>
    internal static ProblemHttpResult? Refusal(RoomCreation result, HttpContext context) => result switch
    {
        RoomCreation.Created or RoomCreation.AlreadyExists => null,
        RoomCreation.NotAllowed => throw new InvalidOperationException("Handled by the caller."),
        RoomCreation.CapacityReached => TypedResults.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable, title: "Too many meetings",
            detail: "Too many meetings are running right now. Try again later.", type: "urn:meety:capacity-reached"),
        _ => ApiProblems.Busy(context),
    };

    /// <summary>Built from the configured public origin, never from the request Host header.</summary>
    internal static string InvitationUrl(MeetyOptions options, string key) =>
        $"{options.PublicBaseUrl.TrimEnd('/')}/conference/{key}";

    internal static ProblemHttpResult InvalidBody() => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Invalid request body");

    private static ProblemHttpResult NameRequired() => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Display name required", detail: "Set a display name first.", type: "urn:meety:display-name-required");

    private static ProblemHttpResult NotFound() => TypedResults.Problem(
        statusCode: StatusCodes.Status404NotFound, title: "Conference not found", detail: "The conference does not exist or has ended.", type: "urn:meety:conference-not-found");

    internal static ProblemHttpResult MediaUnavailable() => TypedResults.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable, title: "Media server unavailable", detail: "Try again in a moment.", type: "urn:meety:media-unavailable");
}

/// <summary>Problem types of scheduled meetings that may not be started now.</summary>
public static class ScheduleProblemTypes
{
    public const string NotOpen = "urn:meety:meeting-not-open";
    public const string Ended = "urn:meety:meeting-ended";
}
