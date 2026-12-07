using Meety.Server.Api;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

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

        RouteGroupBuilder group = app.MapGroup(Prefix + "/v1").WithTags("Integration").AddEndpointFilter<IntegrationKeyFilter>();
        group.MapPost("/scheduled-meetings", ScheduleAsync);
        // Starting calls LiveKit: the same bound on requests in progress as the browser's conference requests.
        group.MapPost("/meetings", StartAsync).AddEndpointFilter<UpstreamAdmissionFilter>();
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

    /// <summary>The start page's start without a display name or code: same key, same coordinator,
    /// same cap. The room closes after LiveKit's empty timeout if nobody joins.</summary>
    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> StartAsync(
        HttpContext context, RoomCreationCoordinator creator, IOptions<MeetyOptions> options, ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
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
        return TypedResults.Created($"/api/conferences/{key}", new ConferenceResponse(key, ConferenceEndpoints.InvitationUrl(options.Value, key)));
    }
}
