using System.Security.Cryptography;
using Meety.Server.Media;

namespace Meety.Server.Conferences;

/// <summary>Conference invitation key: 16 cryptographically random bytes as unpadded base64url
/// (22 characters). Whoever has it can join, so LiveKit sees only its hash (<see cref="RoomName"/>).
/// Clients never choose it.</summary>
public static class InvitationKey
{
    public const int ByteLength = 16;
    public const int TextLength = 22;

    public static string Create() => LiveKitAccessTokens.Base64Url(RandomNumberGenerator.GetBytes(ByteLength));

    /// <summary>True only for the canonical encoding of 16 bytes (rejects other lengths, padding,
    /// standard base64 characters, and non-canonical final characters).</summary>
    public static bool IsCanonical(string? value)
    {
        if (value is not { Length: TextLength })
        {
            return false;
        }

        foreach (char c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                return false;
            }
        }

        // The last character carries 2 data bits followed by 4 zero bits: only A, Q, g, w are canonical.
        return value[^1] is 'A' or 'Q' or 'g' or 'w';
    }
}
