using Meety.Server.Api;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Integrations;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

/// <summary>Body of a scheduled-meeting request: ISO 8601 times with an offset (for example
/// <c>2026-12-14T09:00:00Z</c>), rounded down to whole seconds.</summary>
/// <param name="StartsAt">Planned start. May lie in the past (the meeting is then open at once).</param>
/// <param name="EndsAt">Planned end: after the start, at most MaxHours (default 12) later, and at most MaxDaysAhead (default 90) days from now.</param>
/// <param name="OpensAt">From when the link may start the meeting; default 15 minutes before the start. A time in the past means now.</param>
public sealed record IntegrationScheduleRequest(DateTimeOffset StartsAt, DateTimeOffset EndsAt, DateTimeOffset? OpensAt = null);

/// <summary>The optional API for other applications: a scheduled meeting's link, and the meetings of
/// integrations (<see cref="Integrations.IntegrationMeetingEndpoints"/>). Mapped only when at least one integration is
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
        group.MapIntegrationMeetings();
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
}
