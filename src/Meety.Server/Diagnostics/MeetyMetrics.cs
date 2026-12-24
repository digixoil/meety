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

    /// <summary>On spans Meety makes from what others reported (<c>browser</c>, <c>livekit_webhook</c>), so
    /// they are not mistaken for traced execution; LiveKit's own spans come from its service.</summary>
    public const string OriginTag = "meety.telemetry.origin";

    internal static readonly ActivitySource Activities = new(ActivitySourceName);

    private readonly Counter<long> _roomCreations;
    private readonly Counter<long> _lostCreationAnswers;
    private readonly Histogram<double> _turnWait;
    private readonly Histogram<double> _liveKitCalls;
    private readonly Counter<long> _refusedRequests;
    private readonly Counter<long> _joins;
    private readonly Counter<long> _plannedMeetings;
    private readonly Counter<long> _requestOutcomes;
    private readonly Counter<long> _liveKitEvents;
    private readonly Histogram<double> _meetingDuration;
    private readonly Histogram<double> _participantDuration;
    private readonly Counter<long> _browserEvents;
    private readonly Histogram<double> _browserConnect;
    private readonly Histogram<double> _browserReconnect;
    private readonly Histogram<double> _browserRoundTrip;
    private readonly Histogram<double> _browserJitter;
    private readonly Histogram<double> _browserPacketLoss;

    /// <summary>Calls and waits: milliseconds to the 15 s request budget.</summary>
    private static readonly InstrumentAdvice<double> ShortDurations = new()
    {
        HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 15, 30],
    };

    /// <summary>Meetings and participations: a minute to a working day.</summary>
    private static readonly InstrumentAdvice<double> LongDurations = new()
    {
        HistogramBucketBoundaries = [10, 60, 300, 900, 1800, 3600, 7200, 14400, 28800],
    };

    private static readonly InstrumentAdvice<double> Percentages = new()
    {
        HistogramBucketBoundaries = [0, 0.5, 1, 2, 5, 10, 20, 50, 100],
    };

    public MeetyMetrics(IMeterFactory meters, UpstreamAdmission admission, RoomCreationGate? gate = null)
    {
        ArgumentNullException.ThrowIfNull(meters);
        ArgumentNullException.ThrowIfNull(admission);
        Meter meter = meters.Create(MeterName);
        _roomCreations = meter.CreateCounter<long>(
            "meety.room.creations", "{creation}", "Attempts to create a room (new meetings, scheduled and test meetings), by outcome.");
        _lostCreationAnswers = meter.CreateCounter<long>(
            "meety.room.creation.lost_answers", "{answer}", "Room creations whose answer was lost, by whether the room turned out to exist.");
        _turnWait = meter.CreateHistogram(
            "meety.room.creation.turn.wait", "s", "Time a start waited for its creation turn, by whether it got the turn.", advice: ShortDurations);
        _liveKitCalls = meter.CreateHistogram(
            "meety.livekit.call.duration", "s", "LiveKit room service calls, by operation and outcome.", advice: ShortDurations);
        _refusedRequests = meter.CreateCounter<long>(
            "meety.conference.requests.refused", "{request}", "Conference requests refused or stopped by the server-wide bounds, by reason.");
        _joins = meter.CreateCounter<long>(
            "meety.conference.joins", "{join}", "Participants admitted to a meeting (a join token issued), by meeting kind.");
        _plannedMeetings = meter.CreateCounter<long>(
            "meety.scheduled_meetings.planned", "{meeting}", "Scheduled meeting links signed, by where the request came from.");
        meter.CreateObservableUpDownCounter(
            "meety.conference.requests.active", () => admission.ActiveRequests, "{request}", "Conference requests in progress (they call LiveKit).");
        if (gate is not null)
        {
            meter.CreateObservableUpDownCounter(
                "meety.room.creation.waiting", () => gate.Waiting, "{start}", "Starts waiting for their creation turn.");
        }

        _requestOutcomes = meter.CreateCounter<long>(
            "meety.api.request.outcomes", "{request}", "API, integration and system requests, by route template and outcome (why they ended as they did).");
        _liveKitEvents = meter.CreateCounter<long>(
            "meety.livekit.events", "{event}", "Room and participant events LiveKit reported (webhooks), by event and meeting kind.");
        _meetingDuration = meter.CreateHistogram(
            "meety.meeting.duration", "s", "How long rooms existed, from LiveKit's room-finished event, by meeting kind.", advice: LongDurations);
        _participantDuration = meter.CreateHistogram(
            "meety.participant.duration", "s", "How long participants stayed, from LiveKit's participant-left event, by meeting kind and disconnect reason.", advice: LongDurations);
        _browserEvents = meter.CreateCounter<long>(
            "meety.browser.events", "{event}", "What browsers reported (Diagnostic profile), by event and outcome.");
        _browserConnect = meter.CreateHistogram(
            "meety.browser.connect.duration", "s", "Time from a browser starting to connect to LiveKit until connected or failed, by outcome.", advice: ShortDurations);
        _browserReconnect = meter.CreateHistogram(
            "meety.browser.reconnect.duration", "s", "How long a browser's connection to LiveKit was being restored, by scope (signal or full).", advice: ShortDurations);
        _browserRoundTrip = meter.CreateHistogram(
            "meety.browser.media.round_trip", "s", "Round-trip time of a browser's media connection, by path (publish or subscribe), candidate type and transport.", advice: ShortDurations);
        _browserJitter = meter.CreateHistogram(
            "meety.browser.media.jitter", "s", "Highest jitter among the media streams a browser received.", advice: ShortDurations);
        _browserPacketLoss = meter.CreateHistogram(
            "meety.browser.media.packet_loss", "%", "Share of media packets lost, by direction (send or receive).", advice: Percentages);
    }

    public void RequestCompleted(string route, string outcome) =>
        _requestOutcomes.Add(1, new KeyValuePair<string, object?>("http.route", route), new KeyValuePair<string, object?>(RequestOutcome.OutcomeTag, outcome));

    public void LiveKitEvent(string liveKitEvent, string meetingKind) =>
        _liveKitEvents.Add(1, new KeyValuePair<string, object?>("meety.livekit.event", liveKitEvent), new KeyValuePair<string, object?>(RequestOutcome.MeetingKindTag, meetingKind));

    public void MeetingFinished(TimeSpan duration, string meetingKind) =>
        _meetingDuration.Record(duration.TotalSeconds, new KeyValuePair<string, object?>(RequestOutcome.MeetingKindTag, meetingKind));

    public void ParticipantLeft(TimeSpan duration, string meetingKind, string reason) =>
        _participantDuration.Record(
            duration.TotalSeconds,
            new KeyValuePair<string, object?>(RequestOutcome.MeetingKindTag, meetingKind),
            new KeyValuePair<string, object?>("meety.disconnect.reason", reason));

    public void BrowserEvent(string name, string outcome) =>
        _browserEvents.Add(1, new KeyValuePair<string, object?>("meety.browser.event", name), new KeyValuePair<string, object?>(RequestOutcome.OutcomeTag, outcome));

    public void BrowserConnected(TimeSpan duration, string outcome) =>
        _browserConnect.Record(duration.TotalSeconds, new KeyValuePair<string, object?>(RequestOutcome.OutcomeTag, outcome));

    public void BrowserReconnected(TimeSpan duration, string scope) =>
        _browserReconnect.Record(duration.TotalSeconds, new KeyValuePair<string, object?>("meety.reconnect.scope", scope));

    public void BrowserMediaRoundTrip(TimeSpan roundTrip, string candidate, string transport, string path) =>
        _browserRoundTrip.Record(
            roundTrip.TotalSeconds,
            new KeyValuePair<string, object?>("meety.ice.candidate", candidate),
            new KeyValuePair<string, object?>("network.transport", transport),
            new KeyValuePair<string, object?>("meety.media.path", path));

    public void BrowserMediaJitter(TimeSpan jitter) => _browserJitter.Record(jitter.TotalSeconds);

    public void BrowserPacketLoss(double percent, bool sending) =>
        _browserPacketLoss.Record(percent, new KeyValuePair<string, object?>("meety.direction", sending ? "send" : "receive"));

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
        _joins.Add(1, new KeyValuePair<string, object?>(RequestOutcome.MeetingKindTag, RequestOutcome.MeetingKindName(kind)));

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
    Integration,
}

/// <summary>Who asked for a scheduled meeting: the web app or the integration API.</summary>
public enum PlanningSource
{
    Browser,
    Integration,
}
