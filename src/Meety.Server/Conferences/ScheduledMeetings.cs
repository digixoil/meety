using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

/// <summary>Where a scheduled meeting stands at a moment, as the conference page shows it.</summary>
public static class ScheduleStates
{
    /// <summary>Not running, and it may not be started yet.</summary>
    public const string NotYetOpen = "notYetOpen";

    /// <summary>Before the planned start; it may be started (or is running).</summary>
    public const string Early = "early";

    /// <summary>Within the planned time.</summary>
    public const string Open = "open";

    /// <summary>After the planned end, still running: joining works.</summary>
    public const string Overtime = "overtime";

    /// <summary>After the planned end and not running: it can no longer be started.</summary>
    public const string Ended = "ended";
}

/// <summary>A scheduled meeting as its signed link describes it. Times are whole seconds, UTC,
/// with <c>OpensAt ≤ StartsAt &lt; EndsAt</c>.</summary>
public sealed record ScheduledMeeting(byte[] MeetingId, DateTimeOffset OpensAt, DateTimeOffset StartsAt, DateTimeOffset EndsAt)
{
    /// <summary>LiveKit room: "s_" + base64url(SHA-256(meeting id)). Invitation keys always give
    /// "r_" names (<see cref="RoomName"/>), so neither kind of link can reach the other's rooms.</summary>
    public string RoomName => "s_" + LiveKitAccessTokens.Base64Url(SHA256.HashData(MeetingId));

    /// <summary>True while the link may start the room: from the opening until the planned end.</summary>
    public bool MayStartAt(DateTimeOffset now) => OpensAt <= now && now < EndsAt;

    public string StateAt(DateTimeOffset now, bool running) =>
        now < OpensAt && !running ? ScheduleStates.NotYetOpen
        : now < StartsAt ? ScheduleStates.Early
        : now < EndsAt ? ScheduleStates.Open
        : running ? ScheduleStates.Overtime
        : ScheduleStates.Ended;
}

/// <summary>A planning request that cannot be signed: the field and a short reason.</summary>
public sealed record SchedulePlanError(string Field, string Detail);

/// <summary>Signs and verifies scheduled-meeting links. Off unless
/// <c>Meety:Scheduling:SigningSecret</c> is set.
/// <para>Format, version 1 (61 bytes, sent as 82 characters of unpadded base64url):
/// version (1 byte, 1), meeting id (16 random bytes), opensAt, startsAt, endsAt (unsigned 32-bit
/// big-endian Unix seconds each), then HMAC-SHA256 (32 bytes) over
/// <c>"meety-scheduled-meeting" 0x00</c> followed by the first 29 bytes. Only the canonical
/// spelling is accepted. The content is readable by link holders (times only, nothing personal)
/// and cannot be changed without the secret.</para></summary>
public sealed class ScheduledMeetings(IOptions<MeetyOptions> options, TimeProvider time)
{
    public const int TextLength = 82;
    public const byte Version = 1;
    public const int MeetingIdLength = 16;
    private const int PayloadLength = 1 + MeetingIdLength + 12;
    private const int MacLength = 32;
    private const int TokenLength = PayloadLength + MacLength;

    /// <summary>Opening when the planner gives none: 15 minutes before the start.</summary>
    public static readonly TimeSpan DefaultEarlyOpening = TimeSpan.FromMinutes(15);

    private static readonly byte[] Domain = Encoding.ASCII.GetBytes("meety-scheduled-meeting\0");

    private readonly byte[]? _secret = DecodeSecret(options.Value.Scheduling.SigningSecret);
    private readonly SchedulingOptions _limits = options.Value.Scheduling;

    public bool Enabled => _secret is not null;

    /// <summary>The configured secret as used (surrounding white space ignored), or null when it is
    /// empty or not base64.</summary>
    internal static byte[]? DecodeSecret(string? value)
    {
        string text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return null;
        }

        byte[] buffer = new byte[text.Length];
        return Convert.TryFromBase64String(text, buffer, out int written) ? buffer[..written] : null;
    }

    /// <summary>True for a genuine link of this server; <paramref name="meeting"/> is then its content.
    /// Every failure (scheduling off, length, spelling, version, signature, order of the times) is
    /// the same false.</summary>
    public bool TryVerify(string? text, out ScheduledMeeting meeting)
    {
        meeting = null!;
        if (_secret is null || text is not { Length: TextLength } || !IsCanonicalBase64Url(text))
        {
            return false;
        }

        Span<byte> token = stackalloc byte[TokenLength];
        if (!System.Buffers.Text.Base64Url.TryDecodeFromChars(text, token, out int written) || written != TokenLength)
        {
            return false;
        }

        Span<byte> expected = stackalloc byte[MacLength];
        ComputeMac(_secret, token[..PayloadLength], expected);
        if (!CryptographicOperations.FixedTimeEquals(expected, token[PayloadLength..]) || token[0] != Version)
        {
            return false;
        }

        DateTimeOffset opens = FromSeconds(token[17..21]);
        DateTimeOffset starts = FromSeconds(token[21..25]);
        DateTimeOffset ends = FromSeconds(token[25..29]);
        if (!(opens <= starts && starts < ends))
        {
            return false;
        }

        meeting = new ScheduledMeeting(token[1..17].ToArray(), opens, starts, ends);
        return true;
    }

    /// <summary>Checks and normalises a planning request and signs a new meeting with a random id.
    /// Returns the link text, or the first problem. Requires <see cref="Enabled"/>.</summary>
    public (string Token, ScheduledMeeting Meeting)? Plan(
        DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset? opensAt, out SchedulePlanError? error)
    {
        if (_secret is null)
        {
            throw new InvalidOperationException("Scheduling is not enabled.");
        }

        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset starts = Floor(startsAt);
        DateTimeOffset ends = Floor(endsAt);
        // The start and the end first: only a valid end (within MaxHours of the start, after now)
        // proves the start lies far enough from DateTimeOffset.MinValue to derive the default opening.
        error = starts >= ends ? new SchedulePlanError("endsAt", "The end must be after the start.")
            : ends - starts > TimeSpan.FromHours(_limits.MaxHours) ? new SchedulePlanError("endsAt", $"A meeting can be planned for at most {_limits.MaxHours} hours.")
            : ends <= now ? new SchedulePlanError("endsAt", "The end has already passed.")
            : ends > now + TimeSpan.FromDays(_limits.MaxDaysAhead) ? new SchedulePlanError("endsAt", $"A meeting can be planned at most {_limits.MaxDaysAhead} days ahead.")
            : null;
        if (error is not null)
        {
            return null;
        }

        DateTimeOffset opens = opensAt is { } given ? Floor(given) : starts - DefaultEarlyOpening;
        if (opens > starts)
        {
            error = new SchedulePlanError("opensAt", "The opening must not be after the start.");
            return null;
        }

        // An opening in the past moves to now, but never past the start (a meeting planned to have
        // started already opens at its start, which is in the past: it is open at once).
        DateTimeOffset floorNow = Floor(now);
        DateTimeOffset nowOrStart = floorNow < starts ? floorNow : starts;
        if (opens < nowOrStart)
        {
            opens = nowOrStart;
        }

        // Every signed link satisfies the order and lies within [now - MaxHours, now + MaxDaysAhead],
        // far inside the 32-bit range.
        if (!(opens <= starts && starts < ends) || opens < floorNow - TimeSpan.FromHours(_limits.MaxHours))
        {
            throw new InvalidOperationException("Normalised schedule out of bounds.");
        }

        ScheduledMeeting meeting = new(RandomNumberGenerator.GetBytes(MeetingIdLength), opens, starts, ends);
        return (Sign(meeting), meeting);
    }

    /// <summary>The link text for <paramref name="meeting"/> (fixed by a test vector).</summary>
    internal string Sign(ScheduledMeeting meeting)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        if (_secret is null)
        {
            throw new InvalidOperationException("Scheduling is not enabled.");
        }

        Span<byte> token = stackalloc byte[TokenLength];
        token[0] = Version;
        meeting.MeetingId.CopyTo(token[1..17]);
        WriteSeconds(token[17..21], meeting.OpensAt);
        WriteSeconds(token[21..25], meeting.StartsAt);
        WriteSeconds(token[25..29], meeting.EndsAt);
        ComputeMac(_secret, token[..PayloadLength], token[PayloadLength..]);
        return LiveKitAccessTokens.Base64Url(token.ToArray());
    }

    private static void ComputeMac(byte[] secret, ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        byte[] message = new byte[Domain.Length + payload.Length];
        Domain.CopyTo(message, 0);
        payload.CopyTo(message.AsSpan(Domain.Length));
        HMACSHA256.HashData(secret, message, destination);
    }

    /// <summary>82 characters of the base64url alphabet; 61 bytes leave 4 unused bits in the last
    /// character, so only A, Q, g and w are canonical there.</summary>
    private static bool IsCanonicalBase64Url(string text)
    {
        foreach (char c in text)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                return false;
            }
        }

        return text[^1] is 'A' or 'Q' or 'g' or 'w';
    }

    private static DateTimeOffset Floor(DateTimeOffset value) =>
        DateTimeOffset.FromUnixTimeSeconds(value.ToUnixTimeSeconds());

    private static DateTimeOffset FromSeconds(ReadOnlySpan<byte> bytes) =>
        DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadUInt32BigEndian(bytes));

    private static void WriteSeconds(Span<byte> destination, DateTimeOffset value)
    {
        long seconds = value.ToUnixTimeSeconds();
        if (seconds is < 0 or > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Time outside the token's range.");
        }

        BinaryPrimitives.WriteUInt32BigEndian(destination, (uint)seconds);
    }
}
