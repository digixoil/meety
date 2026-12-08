using Meety.Server.Diagnostics;

namespace Meety.Server.Hosting;

/// <summary>Log catalog. Event ids: hosting 1000-1099, API 1100-1199, identity 1200-1299,
/// conferences 1300-1399, media 1400-1499. Messages never contain names, keys, tokens or secrets.</summary>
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
    // invitation keys and scheduled links. The trace id finds the request's trace and error answer.
    [LoggerMessage(EventId = 1005, Level = LogLevel.Information, Message = "{Method} {Route} answered {StatusCode} in {ElapsedMilliseconds:0.0} ms (trace {TraceId})")]
    public static partial void RequestCompleted(this ILogger logger, string method, string route, int statusCode, double elapsedMilliseconds, string traceId);

    [LoggerMessage(EventId = 1100, Level = LogLevel.Warning, Message = "Cross-origin {Method} request to the API rejected")]
    public static partial void CrossOriginRequestRejected(this ILogger logger, string method);

    [LoggerMessage(EventId = 1101, Level = LogLevel.Warning, Message = "Conference request refused: too many requests in progress")]
    public static partial void ServerBusy(this ILogger logger);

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
