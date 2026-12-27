using Meety.Server.Diagnostics;

namespace Meety.Server.Hosting;

/// <summary>Log catalog. Event ids: hosting 1000-1099, API 1100-1199, identity 1200-1299,
/// conferences 1300-1399, media 1400-1499, browser reports 1500-1599. Messages never contain names, keys, tokens or secrets.</summary>
internal static partial class HostingLog
{
    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "{Identity} starting")]
    public static partial void Starting(this ILogger logger, ComponentIdentity identity);

    // Validator messages name settings only, never values.
    [LoggerMessage(EventId = 1002, Level = LogLevel.Critical, Message = "Settings refused, not starting: {Failures}")]
    public static partial void SettingsRefused(this ILogger logger, string failures);

    // Repeated by the conference events below; the key and the link are never logged.
    [LoggerMessage(EventId = 1001, Level = LogLevel.Warning, Message = "Test meeting enabled: its link keeps working and needs no creation code. Remove Meety:TestMeeting:Key when testing is done")]
    public static partial void TestMeetingEnabled(this ILogger logger);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Information, Message = "Scheduled meetings enabled")]
    public static partial void SchedulingEnabled(this ILogger logger);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Information, Message = "Integration API enabled with {Count} key(s)")]
    public static partial void IntegrationEnabled(this ILogger logger, int count);

    // One line per API, integration and system request, by route template: the path itself carries
    // invitation keys and scheduled links. The outcome says why (RequestOutcome); the trace id finds
    // the request's trace and error answer.
    [LoggerMessage(EventId = 1005, Level = LogLevel.Information, Message = "{Method} {Route} answered {StatusCode} {Outcome} in {ElapsedMilliseconds:0.0} ms (trace {TraceId})")]
    public static partial void RequestCompleted(this ILogger logger, string method, string route, int statusCode, string outcome, double elapsedMilliseconds, string traceId);

    [LoggerMessage(EventId = 1100, Level = LogLevel.Warning, Message = "Cross-origin {Method} request to the API rejected")]
    public static partial void CrossOriginRequestRejected(this ILogger logger, string method);

    [LoggerMessage(EventId = 1101, Level = LogLevel.Warning, Message = "Conference request refused: too many requests in progress")]
    public static partial void ServerBusy(this ILogger logger);

    // The policy names a budget (create, join, lookup, identity), never the client.
    [LoggerMessage(EventId = 1105, Level = LogLevel.Information, Message = "Request refused by the {Policy} rate limit")]
    public static partial void RateLimited(this ILogger logger, string policy);

    [LoggerMessage(EventId = 1104, Level = LogLevel.Warning, Message = "Conference request stopped: its time budget ran out (LiveKit too slow)")]
    public static partial void OperationBudgetExceeded(this ILogger logger);

    [LoggerMessage(EventId = 1102, Level = LogLevel.Information, Message = "API request body too large")]
    public static partial void RequestBodyTooLarge(this ILogger logger);

    // Neither the sent value nor any part of a key is logged.
    [LoggerMessage(EventId = 1103, Level = LogLevel.Warning, Message = "Integration request with a missing or wrong API key")]
    public static partial void IntegrationKeyRejected(this ILogger logger);

    [LoggerMessage(EventId = 1200, Level = LogLevel.Information, Message = "Identity cookie could not be read; treated as no saved name")]
    public static partial void IdentityCookieRejected(this ILogger logger);

    [LoggerMessage(EventId = 1300, Level = LogLevel.Information, Message = "Conference created")]
    public static partial void ConferenceCreated(this ILogger logger);

    [LoggerMessage(EventId = 1301, Level = LogLevel.Information, Message = "Join token issued")]
    public static partial void JoinTokenIssued(this ILogger logger);

    [LoggerMessage(EventId = 1302, Level = LogLevel.Warning, Message = "Wrong creation code")]
    public static partial void CreationCodeRejected(this ILogger logger);

    [LoggerMessage(EventId = 1303, Level = LogLevel.Warning, Message = "Creation refused: too many wrong codes from this client")]
    public static partial void CreationCodeLockedOut(this ILogger logger);

    [LoggerMessage(EventId = 1304, Level = LogLevel.Warning, Message = "Creation refused: {Cap} meetings already active")]
    public static partial void ActiveRoomCapReached(this ILogger logger, int cap);

    [LoggerMessage(EventId = 1305, Level = LogLevel.Warning, Message = "Test meeting started")]
    public static partial void TestMeetingStarted(this ILogger logger);

    [LoggerMessage(EventId = 1306, Level = LogLevel.Warning, Message = "Creation refused: other starts held the turn too long, or too many were waiting")]
    public static partial void RoomCreationBusy(this ILogger logger);

    [LoggerMessage(EventId = 1307, Level = LogLevel.Warning, Message = "Room creation answer was lost, but the room exists: treated as created")]
    public static partial void RoomCreationConfirmed(this ILogger logger);

    [LoggerMessage(EventId = 1308, Level = LogLevel.Information, Message = "Scheduled meeting planned")]
    public static partial void ScheduledMeetingPlanned(this ILogger logger);

    [LoggerMessage(EventId = 1309, Level = LogLevel.Information, Message = "Scheduled meeting started")]
    public static partial void ScheduledMeetingStarted(this ILogger logger);

    [LoggerMessage(EventId = 1310, Level = LogLevel.Information, Message = "Scheduled meeting not started: outside its period")]
    public static partial void ScheduledStartRefused(this ILogger logger);

    // Debug: the decisions behind a start or join (Diagnostic profile), counts and times only.
    [LoggerMessage(EventId = 1311, Level = LogLevel.Debug, Message = "Creation turn {Outcome} after {WaitedMilliseconds:0.0} ms")]
    public static partial void CreationTurn(this ILogger logger, string outcome, double waitedMilliseconds);

    [LoggerMessage(EventId = 1312, Level = LogLevel.Debug, Message = "{Active} of at most {Cap} meetings active")]
    public static partial void ActiveRooms(this ILogger logger, int active, int cap);

    [LoggerMessage(EventId = 1313, Level = LogLevel.Debug, Message = "Join ({Kind} meeting): {Participants} in the room, limit {MaxParticipants} (0: none)")]
    public static partial void JoinOccupancy(this ILogger logger, string kind, int participants, int maxParticipants);

    [LoggerMessage(EventId = 1314, Level = LogLevel.Debug, Message = "Join ({Kind} meeting): not running")]
    public static partial void JoinRoomMissing(this ILogger logger, string kind);

    // Readiness changes, once each (not on every probe). The reason is the check's fixed text.
    [LoggerMessage(EventId = 1404, Level = LogLevel.Warning, Message = "LiveKit not ready: {Reason}")]
    public static partial void LiveKitNotReady(this ILogger logger, string reason);

    [LoggerMessage(EventId = 1405, Level = LogLevel.Information, Message = "LiveKit ready")]
    public static partial void LiveKitReady(this ILogger logger);

    // LiveKit's webhooks (LiveKitWebhook): kinds, counts, durations, sources and reasons only.
    [LoggerMessage(EventId = 1406, Level = LogLevel.Information, Message = "LiveKit opened a room ({Kind} meeting)")]
    public static partial void RoomStarted(this ILogger logger, string kind);

    [LoggerMessage(EventId = 1407, Level = LogLevel.Information, Message = "LiveKit closed a room after {DurationSeconds:0} s ({Kind} meeting)")]
    public static partial void RoomFinished(this ILogger logger, string kind, double durationSeconds);

    [LoggerMessage(EventId = 1408, Level = LogLevel.Information, Message = "Participant joined ({Kind} meeting)")]
    public static partial void ParticipantJoined(this ILogger logger, string kind);

    [LoggerMessage(EventId = 1409, Level = LogLevel.Information, Message = "Participant left after {DurationSeconds:0} s: {Reason} ({Kind} meeting)")]
    public static partial void ParticipantLeft(this ILogger logger, string kind, double durationSeconds, string reason);

    [LoggerMessage(EventId = 1410, Level = LogLevel.Warning, Message = "Participant's connection broke off before it was established ({Kind} meeting)")]
    public static partial void ParticipantConnectionAborted(this ILogger logger, string kind);

    [LoggerMessage(EventId = 1411, Level = LogLevel.Debug, Message = "Track {Source} {Change} ({Kind} meeting)")]
    public static partial void TrackChanged(this ILogger logger, string source, string change, string kind);

    [LoggerMessage(EventId = 1412, Level = LogLevel.Warning, Message = "LiveKit webhook refused: {Reason}")]
    public static partial void LiveKitWebhookRefused(this ILogger logger, string reason);

    [LoggerMessage(EventId = 1413, Level = LogLevel.Debug, Message = "LiveKit sent the {Event} event again (a retry); recorded once")]
    public static partial void LiveKitEventRepeated(this ILogger logger, string @event);

    [LoggerMessage(EventId = 1414, Level = LogLevel.Information, Message = "Participant left: {Reason} ({Kind} meeting; LiveKit sent no join time)")]
    public static partial void ParticipantLeftAfterUnknown(this ILogger logger, string kind, string reason);

    [LoggerMessage(EventId = 1415, Level = LogLevel.Information, Message = "LiveKit closed a room ({Kind} meeting; LiveKit sent no creation time)")]
    public static partial void RoomFinishedAfterUnknown(this ILogger logger, string kind);

    // A browser's report (Diagnostic profile): the event, its outcome and attributes from the
    // catalog in BrowserDiagnostics, never free text from the browser.
    [LoggerMessage(EventId = 1500, Message = "Browser {Event} {Outcome}{Details}, {AgeSeconds:0.0} s ago")]
    public static partial void BrowserReported(this ILogger logger, LogLevel level, string @event, string outcome, string details, double ageSeconds);

    [LoggerMessage(EventId = 1501, Level = LogLevel.Debug, Message = "Browser report refused: no valid capability (missing, forged or expired)")]
    public static partial void BrowserReportRefused(this ILogger logger);

    // Profile in force at start: Diagnostic records more and accepts browser reports.
    [LoggerMessage(EventId = 1006, Level = LogLevel.Warning, Message = "Diagnostic observability profile: decisions logged at Debug, browser reports accepted. Use Standard in production")]
    public static partial void DiagnosticProfile(this ILogger logger);

    [LoggerMessage(EventId = 1007, Level = LogLevel.Information, Message = "LiveKit webhooks accepted at {Path}")]
    public static partial void LiveKitWebhooksEnabled(this ILogger logger, string path);

    // Integration meetings: bounded facts only, never references, names or links.
    [LoggerMessage(EventId = 1600, Level = LogLevel.Information, Message = "Ended an integration meeting at its latest end ({Basis})")]
    public static partial void IntegrationMeetingExpired(this ILogger logger, string basis);

    [LoggerMessage(EventId = 1601, Level = LogLevel.Warning, Message = "Integration meetings not checked for their end: LiveKit unavailable")]
    public static partial void IntegrationSweepUnavailable(this ILogger logger);

    [LoggerMessage(EventId = 1602, Level = LogLevel.Error, Message = "Integration meetings not checked for their end: unexpected failure")]
    public static partial void IntegrationSweepFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1606, Level = LogLevel.Warning, Message = "An integration meeting past its latest end was not ended: LiveKit failed; tried again next time")]
    public static partial void IntegrationMeetingNotEnded(this ILogger logger);

    [LoggerMessage(EventId = 1607, Level = LogLevel.Warning, Message = "Integration meetings: the check for their end stopped after {Failures} failures in a row; the rest next time")]
    public static partial void IntegrationSweepStopped(this ILogger logger, int failures);

    [LoggerMessage(EventId = 1608, Level = LogLevel.Information, Message = "Integration meetings past their end: {Attempted} found, {Ended} ended, {Failed} failed, the most overdue by {OverdueSeconds} s")]
    public static partial void IntegrationSweepDone(this ILogger logger, int attempted, int ended, int failed, long overdueSeconds);

    [LoggerMessage(EventId = 1603, Level = LogLevel.Debug, Message = "Notification {Type} delivered at attempt {Attempt}")]
    public static partial void NotificationDelivered(this ILogger logger, string type, int attempt);

    [LoggerMessage(EventId = 1604, Level = LogLevel.Warning, Message = "Notification {Type} dropped after {Attempts} attempts ({Outcome})")]
    public static partial void NotificationDropped(this ILogger logger, string type, int attempts, string outcome);

    [LoggerMessage(EventId = 1605, Level = LogLevel.Warning, Message = "Notification {Type} dropped: too many waiting")]
    public static partial void NotificationQueueFull(this ILogger logger, string type);

    [LoggerMessage(EventId = 1400, Level = LogLevel.Warning, Message = "LiveKit {Operation} failed with status {StatusCode}")]
    public static partial void LiveKitCallFailed(this ILogger logger, string operation, int statusCode);

    [LoggerMessage(EventId = 1401, Level = LogLevel.Warning, Message = "LiveKit {Operation} unreachable")]
    public static partial void LiveKitUnreachable(this ILogger logger, string operation, Exception exception);

    // The exception type only: the body may hold TURN credentials and is never logged.
    [LoggerMessage(EventId = 1402, Level = LogLevel.Warning, Message = "LiveKit {Operation} returned an unreadable response ({ErrorType})")]
    public static partial void LiveKitResponseInvalid(this ILogger logger, string operation, string errorType);

    [LoggerMessage(EventId = 1403, Level = LogLevel.Error, Message = "LiveKit {Operation} rejected the credentials (status {StatusCode}): check Meety:LiveKit:ApiKey and ApiSecret against the LiveKit keys")]
    public static partial void LiveKitCredentialsRejected(this ILogger logger, string operation, int statusCode);
}
