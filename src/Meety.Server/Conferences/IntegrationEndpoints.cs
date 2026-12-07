using Meety.Server.Api;
using Meety.Server.Hosting;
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
public sealed record IntegrationMeetingRequest(bool? Camera = null, bool? Microphone = null, bool? JoinDirectly = null);

/// <summary>The optional API for other applications: a scheduled meeting's link, or an ordinary
/// meeting started now. Mapped only when at least one key is configured; without keys every
/// <c>/integration</c> path answers 404. Callers are servers: the API middleware applies its JSON,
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
            .AddEndpointFilter<IntegrationKeyFilter>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        group.MapPost("/scheduled-meetings", ScheduleAsync)
            .WithName("CreateScheduledMeeting")
            .WithSummary("Get a scheduled meeting's link")
            .WithDescription(
                "Signs a link for a meeting at a planned time; nothing is created and nothing is stored. The link starts the "
                + "meeting when someone joins between opensAt and endsAt; while it runs everyone with the link joins it, also "
                + "after endsAt; after endsAt a meeting that is not running cannot be started again. One link for everyone; "
                + "it cannot be withdrawn and cannot be produced again: store it. 404 when the server has no signing secret.")
            .Accepts<IntegrationScheduleRequest>("application/json")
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
                + "link opens (camera, microphone, joining without the pre-join screen); the options are signed into the "
                + "link's launch parameter, so they cannot be added to other links, and expire after the server's LaunchMinutes "
                + "(default 15): open the link at once.")
            // The optional body is described by the document only: content-type metadata would make
            // routing skip this endpoint for requests without a body.
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return app;
    }

    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> ScheduleAsync(
        HttpContext context, ScheduledMeetings scheduled, TimeProvider time, IOptions<MeetyOptions> options,
        ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (!scheduled.Enabled)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound);
        }

        (ScheduleRequest? request, ProblemHttpResult? invalid) = await ConferenceEndpoints.ReadScheduleRequestAsync(context, cancellationToken).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        return ConferenceEndpoints.Sign(scheduled, request!, time, options.Value, loggers.CreateLogger(typeof(IntegrationEndpoints)));
    }

    // The start page's start without a display name or code: same key, same coordinator, same cap.
    // The room closes after LiveKit's empty timeout if nobody joins. (A plain comment: XML comments on
    // endpoint handlers become the published OpenAPI summary.)
    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> StartAsync(
        HttpContext context, RoomCreationCoordinator creator, LaunchLinks launchLinks, IOptions<MeetyOptions> options,
        ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        // Optional body, read here (as for the browser's start): no body, an empty body and JSON null
        // all mean "plain link". Read before anything is created, so a bad body creates nothing.
        IntegrationMeetingRequest? request = null;
        if (RequestBody.CanHaveBody(context))
        {
            try
            {
                request = await context.Request.ReadFromJsonAsync<IntegrationMeetingRequest>(cancellationToken).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                return ConferenceEndpoints.InvalidBody();
            }
            catch (BadHttpRequestException exception)
            {
                return TypedResults.Problem(statusCode: exception.StatusCode, title: exception.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? "Request body too large" : "Invalid request body");
            }
        }

        LaunchOptions launch = new(request?.Camera == true, request?.Microphone == true, request?.JoinDirectly == true);
        string key = InvitationKey.Create();
        try
        {
            if (ConferenceEndpoints.Refusal(await creator.CreateAsync(RoomName.For(key), onlyIfMissing: false, cancellationToken).ConfigureAwait(false), context) is { } refused)
            {
                return refused;
            }
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceEndpoints.MediaUnavailable();
        }

        loggers.CreateLogger(typeof(IntegrationEndpoints)).ConferenceCreated();
        (string url, LaunchOptions? signed) = launchLinks.Sign(ConferenceEndpoints.InvitationUrl(options.Value, key), key, launch);
        return TypedResults.Created($"/api/conferences/{key}", new ConferenceResponse(key, url, Launch: signed));
    }
}
