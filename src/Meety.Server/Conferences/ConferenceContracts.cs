namespace Meety.Server.Conferences;

// HTTP contracts shared by the browser API (ConferenceEndpoints) and the integration API
// (IntegrationEndpoints). Their JSON names are part of both published contracts.

/// <summary>A meeting's link. <c>TestMeeting</c>: the operator's test meeting, whose link keeps working.
/// <c>Schedule</c>: only for scheduled meetings. <c>Launch</c>: only when the link carries signed
/// launch options (see <see cref="LaunchLinks"/>).</summary>
public sealed record ConferenceResponse(string Key, string Url, bool TestMeeting = false, ScheduleInfo? Schedule = null, LaunchOptions? Launch = null);

/// <summary>A scheduled meeting's planned times and where it stands now (server time;
/// <c>State</c> is one of <see cref="ScheduleStates"/>).</summary>
public sealed record ScheduleInfo(DateTimeOffset OpensAt, DateTimeOffset StartsAt, DateTimeOffset EndsAt, DateTimeOffset Now, string State, bool Running)
{
    public static ScheduleInfo For(ScheduledMeeting meeting, DateTimeOffset now, bool running)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        return new(
            meeting.OpensAt, meeting.StartsAt, meeting.EndsAt, DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()),
            meeting.StateAt(now, running), running);
    }
}

/// <summary>Body of a planning request. Times are ISO 8601 with an offset (<c>Z</c> or <c>+01:00</c>).</summary>
public sealed record ScheduleRequest(string? CreationCode, string? OpensAt, string? StartsAt, string? EndsAt);

/// <summary>Diagnostics (Diagnostic observability profile only, otherwise absent): an opaque,
/// expiring capability the browser sends with its reports of what happens in the meeting. Only the
/// server can make one, so a report names no participant it did not join.</summary>
public sealed record JoinResponse(string ServerUrl, string AccessToken, string ParticipantId, string DisplayName, string? Diagnostics = null);

/// <summary>Optional body of <c>POST /api/conferences</c>.</summary>
public sealed record CreateConferenceRequest(string? CreationCode);

/// <summary>What the browser needs to know before offering to start a meeting.</summary>
public sealed record FeaturesResponse(bool CreationCodeRequired, bool SchedulingAvailable = false);

/// <summary>Problem types of scheduled meetings that may not be started now.</summary>
public static class ScheduleProblemTypes
{
    public const string NotOpen = "urn:meety:meeting-not-open";
    public const string Ended = "urn:meety:meeting-ended";
}
