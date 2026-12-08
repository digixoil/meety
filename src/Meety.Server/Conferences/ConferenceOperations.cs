using System.Globalization;
using System.Text.RegularExpressions;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Server.Conferences;

/// <summary>Meeting operations that the browser API and the integration API both offer. Each
/// endpoint module applies its own access policy (display name and creation code for browsers,
/// the key filter for integrations) and then calls these.</summary>
internal static partial class ConferenceOperations
{
    /// <summary>Starts an ordinary meeting under a new invitation key, through the coordinator (cap,
    /// one creation turn at a time). Returns the key, or the answer for a start that created nothing.</summary>
    public static async Task<(string? Key, ProblemHttpResult? Problem)> StartInstantMeetingAsync(
        RoomCreationCoordinator creator, HttpContext context, CancellationToken cancellationToken)
    {
        string key = InvitationKey.Create();
        try
        {
            RoomCreation started = await creator.CreateAsync(RoomName.For(key), onlyIfMissing: false, cancellationToken).ConfigureAwait(false);
            return ConferenceProblems.ForCreation(started, context) is { } refused ? (null, refused) : (key, null);
        }
        catch (LiveKitUnavailableException)
        {
            return (null, ConferenceProblems.MediaUnavailable());
        }
    }

    /// <summary>Checks the times of a planning request, signs the meeting, and answers 201 with its
    /// link (or 400 naming the field). Requires <see cref="ScheduledMeetings.Enabled"/>.</summary>
    public static Results<Created<ConferenceResponse>, ProblemHttpResult> PlanScheduledMeeting(
        ScheduledMeetings scheduled, ScheduleRequest request, TimeProvider time, MeetyOptions options,
        MeetyMetrics metrics, PlanningSource source, ILogger logger)
    {
        if (!TryParseTime(request.StartsAt, required: true, out DateTimeOffset? startsAt))
        {
            return ConferenceProblems.InvalidSchedule("startsAt", "Give the start as an ISO 8601 time with an offset, for example 2026-12-14T09:00:00Z.");
        }

        if (!TryParseTime(request.EndsAt, required: true, out DateTimeOffset? endsAt))
        {
            return ConferenceProblems.InvalidSchedule("endsAt", "Give the end as an ISO 8601 time with an offset, for example 2026-12-14T10:00:00Z.");
        }

        if (!TryParseTime(request.OpensAt, required: false, out DateTimeOffset? opensAt))
        {
            return ConferenceProblems.InvalidSchedule("opensAt", "Give the opening as an ISO 8601 time with an offset, or leave it out.");
        }

        if (scheduled.Plan(startsAt!.Value, endsAt!.Value, opensAt, out SchedulePlanError? error) is not { } planned)
        {
            return ConferenceProblems.InvalidSchedule(error!.Field, error.Detail);
        }

        logger.ScheduledMeetingPlanned();
        metrics.MeetingPlanned(source);
        return TypedResults.Created(
            $"/api/conferences/{planned.Token}",
            new ConferenceResponse(planned.Token, InvitationUrl(options, planned.Token), Schedule: ScheduleInfo.For(planned.Meeting, time.GetUtcNow(), running: false)));
    }

    /// <summary>Built from the configured public origin, never from the request Host header.</summary>
    public static string InvitationUrl(MeetyOptions options, string key) =>
        $"{options.PublicBaseUrl.TrimEnd('/')}/conference/{key}";

    /// <summary>Strict: ISO 8601 with a date, a time and an explicit offset; a time without an offset
    /// would silently use the server's zone.</summary>
    public static bool TryParseTime(string? value, bool required, out DateTimeOffset? result)
    {
        result = null;
        if (value is null)
        {
            return !required;
        }

        if (value.Length is < 17 or > 40
            || !IsoTimeWithOffset().IsMatch(value)
            || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset parsed))
        {
            return false;
        }

        result = parsed.ToUniversalTime();
        return true;
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex IsoTimeWithOffset();
}
