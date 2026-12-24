using Meety.Server.Api;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Server.Conferences;

/// <summary>ProblemDetails answers of the meeting operations, shared by the browser and the
/// integration API so that both report the same situation with the same status and type.</summary>
internal static class ConferenceProblems
{
    /// <summary>The answer for a start that created nothing; null when the room exists. A start
    /// that is no longer allowed (<see cref="RoomCreation.NotAllowed"/>) is the caller's to answer:
    /// only it knows why.</summary>
    public static ProblemHttpResult? ForCreation(RoomCreation result, HttpContext context) => result switch
    {
        RoomCreation.Created or RoomCreation.AlreadyExists => null,
        RoomCreation.NotAllowed => throw new InvalidOperationException("Handled by the caller."),
        RoomCreation.CapacityReached => TypedResults.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable, title: "Too many meetings",
            detail: "Too many meetings are running right now. Try again later.", type: "urn:meety:capacity-reached"),
        _ => ApiProblems.Busy(context),
    };

    /// <summary>409 for a genuine scheduled link that may not start its meeting now, with its times.</summary>
    public static ProblemHttpResult ScheduleNotAllowed(ScheduledMeeting meeting, DateTimeOffset now)
    {
        bool ended = now >= meeting.EndsAt;
        return TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: ended ? "Meeting ended" : "Meeting not open yet",
            detail: ended ? "This meeting has ended and can no longer be started." : "This meeting cannot be opened yet.",
            type: ended ? ScheduleProblemTypes.Ended : ScheduleProblemTypes.NotOpen,
            extensions: new Dictionary<string, object?> { ["schedule"] = ScheduleInfo.For(meeting, now, running: false) });
    }

    /// <summary>400 naming the planning field (<c>startsAt</c>, <c>endsAt</c>, <c>opensAt</c>).</summary>
    public static ProblemHttpResult InvalidSchedule(string field, string detail) => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Invalid schedule", detail: detail, type: "urn:meety:invalid-schedule",
        extensions: new Dictionary<string, object?> { ["field"] = field });

    public static ProblemHttpResult Full() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict, title: "Meeting full",
        detail: "The meeting is full. Try again later.", type: "urn:meety:conference-full");

    public static ProblemHttpResult NameRequired() => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Display name required", detail: "Set a display name first.", type: "urn:meety:display-name-required");

    /// <summary>400 for a name that other applications send; <paramref name="detail"/> never repeats it.</summary>
    public static ProblemHttpResult InvalidName(string detail) => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Invalid display name", detail: detail, type: "urn:meety:invalid-display-name");

    public static ProblemHttpResult NotFound() => TypedResults.Problem(
        statusCode: StatusCodes.Status404NotFound, title: "Conference not found", detail: "The conference does not exist or has ended.", type: "urn:meety:conference-not-found");

    public static ProblemHttpResult MediaUnavailable() => ApiProblems.MediaUnavailable();

    /// <summary>A switched-off feature (scheduling without a signing secret): plain 404.</summary>
    public static ProblemHttpResult FeatureOff() => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound);
}
