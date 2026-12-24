using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Options;

namespace Meety.Server.Integrations;

/// <summary>What an application asks for when it admits one connection.</summary>
/// <param name="Participant">The application's value for the person in this meeting; null: a participant of its own.</param>
/// <param name="DisplayName">The name the others see, already normalized.</param>
/// <param name="Link">Deliver a link for Meety's page.</param>
/// <param name="Credentials">Deliver LiveKit's address and a token, for a client of the application's own.</param>
/// <param name="Entry">How Meety's page enters (links only).</param>
/// <param name="ExpiresIn">How long the link can be used to enter.</param>
public sealed record AdmissionRequest(
    string? Participant, string DisplayName, bool Link, bool Credentials, EntryOptions Entry, TimeSpan ExpiresIn);

/// <summary>An issued admission: the connection it makes, and what was delivered.</summary>
public sealed record IssuedAdmission(ConnectionIdentity Identity, DateTimeOffset ExpiresAt, string? Link, string? AccessToken);

/// <summary>A redeemed admission: what Meety's page needs to enter.</summary>
public sealed record RedeemedAdmission(string AccessToken, ConnectionIdentity Identity, string DisplayName, EntryOptions Entry);

public enum AdmissionResult
{
    Issued,
    Absent,
    PoliciesUnknown,
    Full,
    ParticipantLimit,
    Invalid,
    Expired,
    Ended,
    NameRequired,

    /// <summary>The link would be longer than Meety reads; <see cref="AdmissionOutcome{T}.Field"/> names the cause.</summary>
    LinkTooLong,
}

public sealed record AdmissionOutcome<T>(AdmissionResult Result, T? Value = null, string? Field = null)
    where T : class;

/// <summary>Admissions to integration meetings, issued to the application and redeemed by Meety's
/// page. The last step is <see cref="ParticipantAdmission"/>, as for every other join, so the token
/// grants are the same; only the identity has the form of <see cref="ConnectionIdentity"/>. Every
/// operation throws <see cref="LiveKitUnavailableException"/> when LiveKit cannot answer.</summary>
internal sealed class IntegrationAdmissions(
    IntegrationMeetings meetings, ParticipantAdmission admission, ParticipantHandles handles, AdmissionSeal seal,
    IOptions<MeetyOptions> options, TimeProvider time)
{
    public const string JoinPath = "/join";

    public static readonly TimeSpan MaxExpiry = TimeSpan.FromMinutes(15);

    public async Task<AdmissionOutcome<IssuedAdmission>> IssueAsync(
        HttpContext context, IntegrationClient caller, string reference, AdmissionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (await meetings.FindAsync(caller, reference, cancellationToken).ConfigureAwait(false) is not { } meeting)
        {
            return new(AdmissionResult.Absent);
        }

        if (meeting.Record is null)
        {
            return new(AdmissionResult.PoliciesUnknown);
        }

        // Best effort before LiveKit, which enforces the limit itself but answers a plain error.
        RoomOccupancy occupancy = new(meeting.Room.Participants, meeting.Room.MaxParticipants);
        if (occupancy.IsFull)
        {
            return new(AdmissionResult.Full);
        }

        string participant = handles.For(meeting.Room.Name, request.Participant);
        if (request.Participant is not null && await ConnectionsOfAsync(meeting, participant, cancellationToken).ConfigureAwait(false)
            >= options.Value.Integration.MaxConnectionsPerParticipant)
        {
            return new(AdmissionResult.ParticipantLimit);
        }

        ConnectionIdentity identity = new(participant, ConnectionIdentity.NewConnection());
        DateTimeOffset expiresAt = time.GetUtcNow().Add(request.ExpiresIn);
        string? link = null;
        if (request.Link)
        {
            AdmissionTicket ticket = new(caller.Id, meeting.Record.Reference, meeting.Occurrence, identity, request.DisplayName, request.Entry, expiresAt);
            if (!seal.TrySeal(ticket, out string sealedText))
            {
                // The return address is the larger field; without it, only the name can be the cause.
                bool fitsWithoutReturn = request.Entry.ReturnUrl is not null
                    && seal.TrySeal(ticket with { Entry = ticket.Entry with { ReturnUrl = null } }, out _);
                return new(AdmissionResult.LinkTooLong, Field: fitsWithoutReturn ? "returnUrl" : "displayName");
            }

            link = JoinLink(sealedText);
        }

        string? token = null;
        if (request.Credentials)
        {
            (token, Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult? refused) = await admission.AdmitAsync(
                context, new Entrant(meeting.Room.Name, MeetingKind.Integration, identity.Value, request.DisplayName, MayBeInside: false),
                occupancy, cancellationToken).ConfigureAwait(false);
            if (refused is not null)
            {
                return new(AdmissionResult.Full);
            }
        }

        return new(AdmissionResult.Issued, new IssuedAdmission(identity, expiresAt, link, token));
    }

    /// <summary>The common link of an open meeting, bound to its occurrence; null for a restricted one.</summary>
    public string? CommonLink(FoundMeeting meeting)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        return meeting.Record is { Policies.Access: MeetingAccess.Open } record
            ? LinkFor(new AdmissionTicket(record.Integration, record.Reference, meeting.Occurrence, null, null, EntryOptions.Plain, null))
            : null;
    }

    /// <summary>Meety's page enters with an admission. <paramref name="visitorName"/> is the visitor's
    /// own name, used for the common link only.</summary>
    public async Task<AdmissionOutcome<RedeemedAdmission>> RedeemAsync(
        HttpContext context, string? sealedTicket, string? visitorName, CancellationToken cancellationToken)
    {
        if (!seal.TryOpen(sealedTicket, out AdmissionTicket ticket)
            || options.Value.Integrations.FirstOrDefault(client => !client.IsBlank() && string.Equals(client.Id, ticket.Integration, StringComparison.Ordinal))
                is not { } owner)
        {
            return new(AdmissionResult.Invalid);
        }

        if (ticket.ExpiresAt is { } expiresAt && time.GetUtcNow() >= expiresAt)
        {
            return new(AdmissionResult.Expired);
        }

        // A link of an ended occurrence never enters a later meeting under the same reference.
        if (await meetings.FindAsync(owner, ticket.Reference, cancellationToken).ConfigureAwait(false) is not { } meeting
            || !string.Equals(meeting.Occurrence, ticket.Occurrence, StringComparison.Ordinal))
        {
            return new(AdmissionResult.Ended);
        }

        if (meeting.Record is null)
        {
            return new(AdmissionResult.PoliciesUnknown);
        }

        if (ticket.IsCommon && meeting.Record.Policies.Access != MeetingAccess.Open)
        {
            return new(AdmissionResult.Invalid);
        }

        string? displayName = ticket.DisplayName ?? visitorName;
        if (displayName is null)
        {
            return new(AdmissionResult.NameRequired);
        }

        // The same personal admission again (a reload) replaces its own connection; each use of the
        // common link is a participant of its own.
        ConnectionIdentity identity = ticket.Identity ?? new ConnectionIdentity(handles.For(meeting.Room.Name, null), ConnectionIdentity.NewConnection());
        (string? token, Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult? refused) = await admission.AdmitAsync(
            context, new Entrant(meeting.Room.Name, MeetingKind.Integration, identity.Value, displayName, MayBeInside: !ticket.IsCommon),
            new RoomOccupancy(meeting.Room.Participants, meeting.Room.MaxParticipants), cancellationToken).ConfigureAwait(false);
        return refused is not null
            ? new(AdmissionResult.Full)
            : new(AdmissionResult.Issued, new RedeemedAdmission(token!, identity, displayName, ticket.Entry));
    }

    private async Task<int> ConnectionsOfAsync(FoundMeeting meeting, string participant, CancellationToken cancellationToken)
    {
        IReadOnlyList<LiveKitParticipant> connections = await meetings.ConnectionsAsync(meeting, cancellationToken).ConfigureAwait(false);
        return connections.Count(connection =>
            ConnectionIdentity.TryParse(connection.Identity, out ConnectionIdentity identity)
            && string.Equals(identity.Participant, participant, StringComparison.Ordinal));
    }

    private string LinkFor(AdmissionTicket ticket) => JoinLink(seal.Seal(ticket));

    private string JoinLink(string sealedText) => $"{options.Value.PublicBaseUrl.TrimEnd('/')}{JoinPath}#{sealedText}";
}
