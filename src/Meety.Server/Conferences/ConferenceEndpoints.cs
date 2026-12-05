using Meety.Server.Api;
using Meety.Server.Hosting;
using Meety.Server.Identity;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

/// <summary>A meeting's link. <c>TestMeeting</c>: the operator's test meeting, whose link keeps working.</summary>
public sealed record ConferenceResponse(string Key, string Url, bool TestMeeting = false);

public sealed record JoinResponse(string ServerUrl, string AccessToken, string ParticipantId, string DisplayName);

/// <summary>Optional body of <c>POST /api/conferences</c>.</summary>
public sealed record CreateConferenceRequest(string? CreationCode);

/// <summary>What the browser needs to know before offering to start a meeting.</summary>
public sealed record FeaturesResponse(bool CreationCodeRequired);

/// <summary>Serializes the active-meeting count and the room creation that follows it.</summary>
public sealed class RoomCreationGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Turn(_semaphore);
    }

    public void Dispose() => _semaphore.Dispose();

    private sealed class Turn(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }
        }
    }
}

public static class ConferenceEndpoints
{
    public static RouteGroupBuilder MapConferenceEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder group = api.MapGroup("/conferences").WithTags("Conferences");

        group.MapPost("/", CreateAsync).RequireRateLimiting(RateLimitPolicies.Create);
        group.MapGet("/{key}", GetAsync).RequireRateLimiting(RateLimitPolicies.Lookup);
        group.MapPost("/{key}/join", JoinAsync).RequireRateLimiting(RateLimitPolicies.Join);
        api.MapGet("/features", (CreationCodeGuard guard) => TypedResults.Ok(new FeaturesResponse(guard.Required)));

        return api;
    }

    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> CreateAsync(
        HttpContext context, VisitorIdentity identity, CreationCodeGuard codes, ILiveKitRooms rooms, RoomCreationGate gate,
        IOptions<MeetyOptions> options, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        // Optional JSON body, read here: a declared optional body would make routing skip this
        // endpoint for requests without a content type (the API middleware already enforces JSON).
        CreateConferenceRequest? request = null;
        if (context.Request.ContentLength > 0 || context.Request.Headers.TransferEncoding.Count > 0)
        {
            try
            {
                request = await context.Request.ReadFromJsonAsync<CreateConferenceRequest>(cancellationToken).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid request body");
            }
        }

        if (identity.GetDisplayName(context) is null)
        {
            return NameRequired();
        }

        ILogger logger = loggers.CreateLogger(typeof(ConferenceEndpoints));
        if (codes.Required)
        {
            string client = RateLimitPolicies.ClientKey(context);
            if (codes.IsLockedOut(client))
            {
                logger.CreationCodeLockedOut();
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status429TooManyRequests, title: "Too many wrong codes",
                    detail: "Too many wrong codes. Try again in 15 minutes.", type: RateLimitPolicies.RateLimitedType);
            }

            if (string.IsNullOrWhiteSpace(request?.CreationCode))
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status403Forbidden, title: "Code required",
                    detail: "Starting a meeting on this server needs a code.", type: "urn:meety:creation-code-required");
            }

            if (!codes.Check(client, request.CreationCode))
            {
                logger.CreationCodeRejected();
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status403Forbidden, title: "Wrong code",
                    detail: "The code is not correct.", type: "urn:meety:creation-code-invalid");
            }
        }

        string key = InvitationKey.Create();
        try
        {
            if (await CreateRoomWithinCapAsync(RoomName.For(key), onlyIfMissing: false, rooms, gate, options.Value, logger, cancellationToken)
                    .ConfigureAwait(false) is { } refused)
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
        string key, ILiveKitRooms rooms, TestMeeting testMeeting, IOptions<MeetyOptions> options, CancellationToken cancellationToken)
    {
        if (!InvitationKey.IsCanonical(key))
        {
            return NotFound();
        }

        // Always available, running or not: joining starts it again. A lookup alone (a link
        // preview, a reload) creates nothing.
        if (testMeeting.Is(key))
        {
            return TypedResults.Ok(new ConferenceResponse(key, InvitationUrl(options.Value, key), TestMeeting: true));
        }

        try
        {
            return await rooms.RoomExistsAsync(RoomName.For(key), cancellationToken).ConfigureAwait(false)
                ? TypedResults.Ok(new ConferenceResponse(key, InvitationUrl(options.Value, key)))
                : NotFound();
        }
        catch (LiveKitUnavailableException)
        {
            return MediaUnavailable();
        }
    }

    internal static async Task<Results<Ok<JoinResponse>, ProblemHttpResult>> JoinAsync(
        string key, HttpContext context, VisitorIdentity identity, ILiveKitRooms rooms, LiveKitAccessTokens tokens,
        TestMeeting testMeeting, RoomCreationGate gate, IOptions<MeetyOptions> options, ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        if (!InvitationKey.IsCanonical(key))
        {
            return NotFound();
        }

        string? displayName = identity.GetDisplayName(context);
        if (displayName is null)
        {
            return NameRequired();
        }

        ILogger logger = loggers.CreateLogger(typeof(ConferenceEndpoints));
        string room = RoomName.For(key);
        try
        {
            RoomOccupancy? occupancy = await rooms.GetOccupancyAsync(room, cancellationToken).ConfigureAwait(false);
            if (occupancy is null && testMeeting.Is(key))
            {
                // The test meeting has ended (or never ran): start it again, as a new meeting
                // would be started, but without the creation code. The cap still applies.
                if (await CreateRoomWithinCapAsync(room, onlyIfMissing: true, rooms, gate, options.Value, logger, cancellationToken)
                        .ConfigureAwait(false) is { } refused)
                {
                    return refused;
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

    /// <summary>Creates a room unless the active-meeting cap is reached (the refusal is returned).
    /// Counting and creating are one step, so simultaneous starts cannot pass the cap together
    /// (exact for this instance; rooms created elsewhere are counted, not serialized).
    /// <paramref name="onlyIfMissing"/>: nothing is created or counted when the room exists by the
    /// time this request's turn comes (simultaneous joins of the test meeting).</summary>
    private static async Task<ProblemHttpResult?> CreateRoomWithinCapAsync(
        string room, bool onlyIfMissing, ILiveKitRooms rooms, RoomCreationGate gate, MeetyOptions options, ILogger logger,
        CancellationToken cancellationToken)
    {
        int cap = options.Abuse.MaxActiveRooms;
        using IDisposable? turn = cap > 0 || onlyIfMissing ? await gate.EnterAsync(cancellationToken).ConfigureAwait(false) : null;
        if (onlyIfMissing && await rooms.RoomExistsAsync(room, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (cap > 0 && await rooms.CountRoomsAsync(cancellationToken).ConfigureAwait(false) >= cap)
        {
            logger.ActiveRoomCapReached(cap);
            return TypedResults.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable, title: "Too many meetings",
                detail: "Too many meetings are running right now. Try again later.", type: "urn:meety:capacity-reached");
        }

        await rooms.CreateRoomAsync(room, cancellationToken).ConfigureAwait(false);
        if (onlyIfMissing)
        {
            logger.TestMeetingStarted();
        }

        return null;
    }

    /// <summary>Built from the configured public origin, never from the request Host header.</summary>
    internal static string InvitationUrl(MeetyOptions options, string key) =>
        $"{options.PublicBaseUrl.TrimEnd('/')}/conference/{key}";

    private static ProblemHttpResult NameRequired() => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Display name required", detail: "Set a display name first.", type: "urn:meety:display-name-required");

    private static ProblemHttpResult NotFound() => TypedResults.Problem(
        statusCode: StatusCodes.Status404NotFound, title: "Conference not found", detail: "The conference does not exist or has ended.", type: "urn:meety:conference-not-found");

    private static ProblemHttpResult MediaUnavailable() => TypedResults.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable, title: "Media server unavailable", detail: "Try again in a moment.", type: "urn:meety:media-unavailable");
}
