using System.Security.Cryptography;
using System.Text;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Integrations;

/// <summary>Names of integration meetings. The room is <c>i_</c> + 32 hex digits of
/// HMAC-SHA256(room secret, integration id ‖ reference): it proves the owner without any record,
/// says nothing about the integration or the reference, and no other room of Meety has that form.
/// The first room secret names new rooms; the others are still looked up after a rotation.</summary>
public sealed class MeetingNames
{
    public const string Prefix = "i_";
    public const int MaxReferenceLength = 128;
    private const int HexLength = 32;
    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789abcdef");

    private readonly byte[][] _secrets;

    public MeetingNames(IOptions<MeetyOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        IReadOnlyList<string> configured = options.Value.Integration.EffectiveRoomSecrets();
        _secrets = configured.Count > 0
            ? [.. configured.Select(secret => Encoding.UTF8.GetBytes(secret))]
            : [HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(options.Value.LiveKit.ApiSecret), 32, info: "meety integration room v1"u8.ToArray())];
    }

    /// <summary>The name a new room gets.</summary>
    public string For(string integration, string reference) => Derive(_secrets[0], integration, reference);

    /// <summary>Every name the meeting may run under: the current one first.</summary>
    public IReadOnlyList<string> Candidates(string integration, string reference) =>
        [.. _secrets.Select(secret => Derive(secret, integration, reference)).Distinct(StringComparer.Ordinal)];

    /// <summary>Whether a room is an integration meeting of Meety by its name alone.</summary>
    public static bool IsMeetingRoom(string room) =>
        room.Length == Prefix.Length + HexLength
        && room.StartsWith(Prefix, StringComparison.Ordinal)
        && room.AsSpan(Prefix.Length).ContainsAnyExcept(HexDigits) is false;

    /// <summary>A reference an application may choose: 1 to 128 of letters, digits and <c>-._~:</c>; not
    /// <c>.</c> or <c>..</c>, which name the collection or its parent in a URL.</summary>
    public static bool IsReference(string? reference) =>
        reference is { Length: > 0 and <= MaxReferenceLength } and not ("." or "..")
        && reference.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~' or ':');

    /// <summary>A reference for a meeting the application did not name.</summary>
    public static string NewReference() => "m_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The occurrence of a running room: LiveKit's room id, which is new on every creation.</summary>
    public static string Occurrence(string sid) => "o_" + (sid.StartsWith("RM_", StringComparison.Ordinal) ? sid[3..] : sid);

    private static string Derive(byte[] secret, string integration, string reference)
    {
        ArgumentException.ThrowIfNullOrEmpty(integration);
        ArgumentException.ThrowIfNullOrEmpty(reference);

        // An id has no line break, so id and reference cannot be divided in another way.
        byte[] hash = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes($"{integration}\n{reference}"));
        return Prefix + Convert.ToHexStringLower(hash.AsSpan(0, HexLength / 2));
    }
}
