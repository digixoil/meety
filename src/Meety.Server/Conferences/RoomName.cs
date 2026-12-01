using System.Security.Cryptography;
using System.Text;
using Meety.Server.Media;

namespace Meety.Server.Conferences;

/// <summary>LiveKit room name for an invitation key: "r_" + base64url(SHA-256(key)).
/// LiveKit logs, admin views and join tokens then show only this hash. It cannot be turned back
/// into the key, and Meety issues tokens only to holders of the key, so the invitation key itself
/// never leaves Meety and the browser link.</summary>
public static class RoomName
{
    public static string For(string invitationKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(invitationKey);
        return "r_" + LiveKitAccessTokens.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(invitationKey)));
    }
}
