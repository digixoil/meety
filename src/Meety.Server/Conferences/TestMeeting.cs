using System.Security.Cryptography;
using System.Text;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

/// <summary>The optional test meeting: one invitation key, set by the operator, whose link keeps
/// working across meeting ends (a join recreates the meeting when it has ended), so test devices
/// can keep one link. Off unless <c>Meety:TestMeeting:Key</c> is set.</summary>
public sealed class TestMeeting(IOptions<MeetyOptions> options)
{
    private readonly byte[]? _key = Normalize(options.Value.TestMeeting.Key) is { Length: > 0 } key
        ? Encoding.ASCII.GetBytes(key)
        : null;

    public bool Enabled => _key is not null;

    /// <summary>True when <paramref name="key"/> is the test meeting's key (constant-time comparison).</summary>
    public bool Is(string key) =>
        _key is not null
        && key.Length == _key.Length
        && key.All(char.IsAscii)
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(key), _key);

    /// <summary>The configured value as used: surrounding white space (for example a line end from
    /// a secrets file) is ignored.</summary>
    internal static string Normalize(string? value) => value?.Trim() ?? string.Empty;
}
