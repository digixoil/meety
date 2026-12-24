using System.Security.Cryptography;
using System.Text;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Integrations;

/// <summary>A connection's LiveKit identity in an integration meeting: <c>p_…</c> (the participant,
/// the same for all of its connections in this meeting) <c>.</c> <c>c_…</c> (this admission).
/// The same admission used again gives the same identity, so LiveKit replaces the earlier
/// connection; different admissions never replace each other.</summary>
public readonly record struct ConnectionIdentity(string Participant, string Connection)
{
    private static readonly System.Buffers.SearchValues<char> Base64UrlCharacters =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    public string Value => $"{Participant}.{Connection}";

    public static bool TryParse(string? identity, out ConnectionIdentity parsed)
    {
        parsed = default;
        int dot = identity?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        if (dot <= 0)
        {
            return false;
        }

        string participant = identity![..dot];
        string connection = identity[(dot + 1)..];
        if (!IsPart(participant, "p_") || !IsPart(connection, "c_"))
        {
            return false;
        }

        parsed = new ConnectionIdentity(participant, connection);
        return true;
    }

    /// <summary>A new connection value for one admission.</summary>
    public static string NewConnection() => "c_" + Base64Url(RandomNumberGenerator.GetBytes(12));

    /// <summary>A connection value as it may appear in a path.</summary>
    public static bool IsConnection(string? value) => value is not null && IsPart(value, "c_");

    internal static string Base64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool IsPart(string value, string prefix) =>
        value.Length is > 2 and <= 40
        && value.StartsWith(prefix, StringComparison.Ordinal)
        && value.AsSpan(2).ContainsAnyExcept(Base64UrlCharacters) is false;
}

/// <summary>Derives the participant part: HMAC of the meeting's room and the application's
/// participant value. It says nothing about the value and cannot be compared between meetings.</summary>
public sealed class ParticipantHandles(IOptions<MeetyOptions> options)
{
    private readonly byte[] _key = HKDF.DeriveKey(
        HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(options.Value.LiveKit.ApiSecret), 32, info: "meety integration participant v1"u8.ToArray());

    /// <summary>The participant of <paramref name="participant"/>, or a new one when the application gave none.</summary>
    public string For(string room, string? participant)
    {
        if (participant is null)
        {
            return "p_" + ConnectionIdentity.Base64Url(RandomNumberGenerator.GetBytes(16));
        }

        // Room names have no line breaks, so room and participant cannot be divided in another way.
        byte[] hash = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{room}\n{participant}"));
        return "p_" + ConnectionIdentity.Base64Url(hash.AsSpan(0, 16));
    }
}
