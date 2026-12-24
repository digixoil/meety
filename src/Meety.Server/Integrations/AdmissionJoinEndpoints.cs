using Meety.Server.Api;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Identity;
using Meety.Server.Media;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Server.Integrations;

/// <summary>The fragment of an admission link, sent by Meety's page. It never appears in an address
/// that reaches the server, and is never logged.</summary>
public sealed record AdmissionJoinRequest(string? Admission);

/// <summary>What Meety's page needs to enter an integration meeting, with how the application asked it to.</summary>
public sealed record AdmissionJoinResponse(
    string ServerUrl, string AccessToken, string ParticipantId, string DisplayName, bool Camera, bool Microphone, bool Sound,
    bool JoinDirectly, string OnLeave, string? ReturnUrl, string? Diagnostics = null);

/// <summary>Meety's page enters an integration meeting with an admission link (browser API).</summary>
public static class AdmissionJoinEndpoints
{
    public static RouteGroupBuilder MapAdmissionJoin(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/admissions/join", JoinAsync)
            .WithTags("Conferences")
            .AddEndpointFilter<UpstreamAdmissionFilter>()
            .RequireRateLimiting(RateLimitPolicies.Join);
        return api;
    }

    internal static async Task<Results<Ok<AdmissionJoinResponse>, ProblemHttpResult>> JoinAsync(
        HttpContext context, IntegrationAdmissions admissions, VisitorIdentity identity, IOptions<MeetyOptions> options,
        SessionCorrelation correlation, BrowserReportCapability capabilities, CancellationToken cancellationToken)
    {
        (AdmissionJoinRequest? body, ProblemHttpResult? unreadable) =
            await RequestBody.ReadRequiredAsync<AdmissionJoinRequest>(context, cancellationToken).ConfigureAwait(false);
        if (unreadable is not null)
        {
            return unreadable;
        }

        RequestOutcome.SetMeetingKind(context, MeetingKind.Integration);
        try
        {
            AdmissionOutcome<RedeemedAdmission> outcome = await admissions.RedeemAsync(
                context, body!.Admission, identity.GetDisplayName(context), cancellationToken).ConfigureAwait(false);
            if (outcome.Value is not { } entered)
            {
                return outcome.Result switch
                {
                    AdmissionResult.Expired => IntegrationProblems.AdmissionExpired(),
                    AdmissionResult.Ended => IntegrationProblems.MeetingEnded(),
                    AdmissionResult.PoliciesUnknown => IntegrationProblems.PoliciesUnknown(),
                    AdmissionResult.NameRequired => ConferenceProblems.NameRequired(),
                    AdmissionResult.Full => ConferenceProblems.Full(),
                    _ => IntegrationProblems.AdmissionInvalid(),
                };
            }

            string participantId = entered.Identity.Value;
            EntryOptions entry = entered.Entry;
            return TypedResults.Ok(new AdmissionJoinResponse(
                options.Value.LiveKit.PublicUrl, entered.AccessToken, participantId, entered.DisplayName, entry.Camera, entry.Microphone,
                entry.Sound, entry.JoinDirectly, IntegrationMeetingEndpoints.LeaveNames[(int)entry.OnLeave], entry.ReturnUrl,
                correlation.Enabled ? capabilities.Issue(participantId) : null));
        }
        catch (LiveKitUnavailableException)
        {
            return ConferenceProblems.MediaUnavailable();
        }
    }
}
