using System.Diagnostics;
using System.Diagnostics.Metrics;
using Meety.Server.Api;
using Meety.Server.Conferences;
using Meety.Server.Media;

namespace Meety.Server.Diagnostics;

/// <summary>Meety's own metrics and spans: only what the runtime's HTTP metrics cannot tell (they
/// see routes and status codes, not why a start was refused or which LiveKit operation was slow).
/// Every tag value comes from a fixed set: never a room name, key, address or display name.
/// Recording costs nothing measurable when nothing listens (telemetry export off).</summary>
public sealed class MeetyMetrics
{
    public const string MeterName = "Meety.Server";
    public const string ActivitySourceName = "Meety.Server";

    internal static readonly ActivitySource Activities = new(ActivitySourceName);

    private readonly Counter<long> _roomCreations;
    private readonly Counter<long> _lostCreationAnswers;
    private readonly Histogram<double> _turnWait;
    private readonly Histogram<double> _liveKitCalls;
    private readonly Counter<long> _refusedRequests;
    private readonly Counter<long> _joins;
    private readonly Counter<long> _plannedMeetings;

    public MeetyMetrics(IMeterFactory meters, UpstreamAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(meters);
        ArgumentNullException.ThrowIfNull(admission);
        Meter meter = meters.Create(MeterName);
        _roomCreations = meter.CreateCounter<long>(
            "meety.room.creations", "{creation}", "Attempts to create a room (new meetings, scheduled and test meetings), by outcome.");
        _lostCreationAnswers = meter.CreateCounter<long>(
            "meety.room.creation.lost_answers", "{answer}", "Room creations whose answer was lost, by whether the room turned out to exist.");
        _turnWait = meter.CreateHistogram<double>(
            "meety.room.creation.turn.wait", "s", "Time a start waited for its creation turn, by whether it got the turn.");
        _liveKitCalls = meter.CreateHistogram<double>(
            "meety.livekit.call.duration", "s", "LiveKit room service calls, by operation and outcome.");
        _refusedRequests = meter.CreateCounter<long>(
            "meety.conference.requests.refused", "{request}", "Conference requests refused or stopped by the server-wide bounds, by reason.");
        _joins = meter.CreateCounter<long>(
            "meety.conference.joins", "{join}", "Participants admitted to a meeting (a join token issued), by meeting kind.");
        _plannedMeetings = meter.CreateCounter<long>(
            "meety.scheduled_meetings.planned", "{meeting}", "Scheduled meeting links signed, by where the request came from.");
        meter.CreateObservableUpDownCounter(
            "meety.conference.requests.active", () => admission.ActiveRequests, "{request}", "Conference requests in progress (they call LiveKit).");
    }

    public void RoomCreation(RoomCreation outcome) =>
        _roomCreations.Add(1, new KeyValuePair<string, object?>("meety.outcome", OutcomeName(outcome)));

    public void RoomCreationFailed() =>
        _roomCreations.Add(1, new KeyValuePair<string, object?>("meety.outcome", "media_unavailable"));

    public void LostCreationAnswer(bool roomFound) =>
        _lostCreationAnswers.Add(1, new KeyValuePair<string, object?>("meety.room.found", roomFound));

    public void TurnWait(TimeSpan waited, bool entered) =>
        _turnWait.Record(waited.TotalSeconds, new KeyValuePair<string, object?>("meety.outcome", entered ? "entered" : "busy"));

    public void LiveKitCall(string operation, TimeSpan duration, LiveKitFailure? failure) =>
        _liveKitCalls.Record(
            duration.TotalSeconds,
            new KeyValuePair<string, object?>("meety.livekit.operation", operation),
            new KeyValuePair<string, object?>("meety.outcome", failure is null ? "ok" : FailureName(failure.Value)));

    public void RequestRefused(bool budgetExceeded) =>
        _refusedRequests.Add(1, new KeyValuePair<string, object?>("meety.reason", budgetExceeded ? "budget_exceeded" : "busy"));

    public void Joined(MeetingKind kind) =>
        _joins.Add(1, new KeyValuePair<string, object?>("meety.meeting.kind", kind switch
        {
            MeetingKind.Scheduled => "scheduled",
            MeetingKind.Test => "test",
            _ => "instant",
        }));

    public void MeetingPlanned(PlanningSource source) =>
        _plannedMeetings.Add(1, new KeyValuePair<string, object?>("meety.source", source == PlanningSource.Integration ? "integration" : "browser"));

    internal static string OutcomeName(RoomCreation outcome) => outcome switch
    {
        Conferences.RoomCreation.Created => "created",
        Conferences.RoomCreation.AlreadyExists => "already_exists",
        Conferences.RoomCreation.CapacityReached => "capacity_reached",
        Conferences.RoomCreation.Busy => "busy",
        Conferences.RoomCreation.NotAllowed => "not_allowed",
        _ => "other",
    };

    internal static string FailureName(LiveKitFailure failure) => failure switch
    {
        LiveKitFailure.Unreachable => "unreachable",
        LiveKitFailure.Refused => "refused",
        LiveKitFailure.ServerError => "server_error",
        LiveKitFailure.InvalidResponse => "invalid_response",
        _ => "other",
    };
}

/// <summary>What a link leads to: an instant meeting (invitation key), a scheduled meeting (signed
/// link) or the configured test meeting.</summary>
public enum MeetingKind
{
    Instant,
    Scheduled,
    Test,
}

/// <summary>Who asked for a scheduled meeting: the web app or the integration API.</summary>
public enum PlanningSource
{
    Browser,
    Integration,
}
