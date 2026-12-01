using Meety.Server.Hosting;
using Meety.Server.Identity;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

public sealed record ConferenceResponse(string Key, string Url);

public sealed record JoinResponse(string ServerUrl, string AccessToken, string ParticipantId, string DisplayName);

public static class ConferenceEndpoints
{
    public static RouteGroupBuilder MapConferenceEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder group = api.MapGroup("/conferences").WithTags("Conferences");

        group.MapPost("/", CreateAsync);
        group.MapGet("/{key}", GetAsync);
        group.MapPost("/{key}/join", JoinAsync);

        return api;
    }

    internal static async Task<Results<Created<ConferenceResponse>, ProblemHttpResult>> CreateAsync(
        HttpContext context, VisitorIdentity identity, ILiveKitRooms rooms, IOptions<MeetyOptions> options, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (identity.GetDisplayName(context) is null)
        {
            return NameRequired();
        }

        string key = InvitationKey.Create();
        try
        {
            await rooms.CreateRoomAsync(RoomName.For(key), cancellationToken).ConfigureAwait(false);
        }
        catch (LiveKitUnavailableException)
        {
            return MediaUnavailable();
        }

        loggers.CreateLogger(typeof(ConferenceEndpoints)).ConferenceCreated();
        return TypedResults.Created($"/api/conferences/{key}", new ConferenceResponse(key, InvitationUrl(options.Value, key)));
    }

    internal static async Task<Results<Ok<ConferenceResponse>, ProblemHttpResult>> GetAsync(
        string key, ILiveKitRooms rooms, IOptions<MeetyOptions> options, CancellationToken cancellationToken)
    {
        if (!InvitationKey.IsCanonical(key))
        {
            return NotFound();
        }

        try
        {
            return await rooms.RoomExistsAsync(RoomName.For(key), cancellationToken).ConfigureAwait(false)
                ? TypedResults.Ok(new ConferenceResponse(key, InvitationUrl(options.Value, key)))
                : NotFound();
        }
        catch (LiveKitUnavailableException)
        {
            return MediaUnavailable();
        }
    }

    internal static async Task<Results<Ok<JoinResponse>, ProblemHttpResult>> JoinAsync(
        string key, HttpContext context, VisitorIdentity identity, ILiveKitRooms rooms, LiveKitAccessTokens tokens,
        IOptions<MeetyOptions> options, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (!InvitationKey.IsCanonical(key))
        {
            return NotFound();
        }

        string? displayName = identity.GetDisplayName(context);
        if (displayName is null)
        {
            return NameRequired();
        }

        string room = RoomName.For(key);
        try
        {
            if (!await rooms.RoomExistsAsync(room, cancellationToken).ConfigureAwait(false))
            {
                return NotFound();
            }
        }
        catch (LiveKitUnavailableException)
        {
            return MediaUnavailable();
        }

        // A new participant id per intentional join: tabs and reloads never collide.
        string participantId = Guid.NewGuid().ToString("D");
        string token = tokens.CreateJoinToken(room, participantId, displayName);
        loggers.CreateLogger(typeof(ConferenceEndpoints)).JoinTokenIssued();
        return TypedResults.Ok(new JoinResponse(options.Value.LiveKit.PublicUrl, token, participantId, displayName));
    }

    /// <summary>Built from the configured public origin, never from the request Host header.</summary>
    internal static string InvitationUrl(MeetyOptions options, string key) =>
        $"{options.PublicBaseUrl.TrimEnd('/')}/conference/{key}";

    private static ProblemHttpResult NameRequired() => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Display name required", detail: "Set a display name first.", type: "urn:meety:display-name-required");

    private static ProblemHttpResult NotFound() => TypedResults.Problem(
        statusCode: StatusCodes.Status404NotFound, title: "Conference not found", detail: "The conference does not exist or has ended.", type: "urn:meety:conference-not-found");

    private static ProblemHttpResult MediaUnavailable() => TypedResults.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable, title: "Media server unavailable", detail: "Try again in a moment.", type: "urn:meety:media-unavailable");
}
