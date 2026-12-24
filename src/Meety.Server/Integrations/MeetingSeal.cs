using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace Meety.Server.Integrations;

/// <summary>Who may enter: anyone with the meeting's link, or only admitted connections.</summary>
public enum MeetingAccess
{
    Open,
    Restricted,
}

/// <summary>What the application asked for; zero means "not asked" (LiveKit's or the operator's value).</summary>
public sealed record MeetingPolicies(
    MeetingAccess Access, int StartTimeoutSeconds, int DepartureTimeoutSeconds, int MaxConnections, int MaxDurationMinutes);

/// <summary>Everything Meety must know about an integration meeting, kept sealed in the room's
/// metadata: LiveKit sends the metadata to every participant, who cannot read it.</summary>
public sealed record MeetingRecord(string Integration, string Reference, MeetingPolicies Policies, DateTimeOffset EndsBy);

/// <summary>Seals and opens <see cref="MeetingRecord"/> with Meety's Data Protection key ring (the
/// same ring that keeps the name cookie, so it survives restarts and has its own rotation).
/// Opening fails, never throws, for anything Meety did not seal or can no longer read.</summary>
public sealed class MeetingSeal(IDataProtectionProvider provider)
{
    private const string Purpose = "meety integration meeting v1";
    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string Seal(MeetingRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        byte[] sealedBytes = _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(Wire.From(record), Json));
        return Convert.ToBase64String(sealedBytes);
    }

    public bool TryOpen(string? metadata, out MeetingRecord record)
    {
        record = null!;
        if (string.IsNullOrEmpty(metadata))
        {
            return false;
        }

        try
        {
            byte[] opened = _protector.Unprotect(Convert.FromBase64String(metadata));
            Wire? wire = JsonSerializer.Deserialize<Wire>(opened, Json);
            if (wire?.ToRecord() is not { } valid)
            {
                return false;
            }

            record = valid;
            return true;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or JsonException)
        {
            return false;
        }
    }

    /// <summary>The sealed form: short names, a version, times in seconds.</summary>
    private sealed record Wire(
        [property: JsonPropertyName("v")] int Version,
        [property: JsonPropertyName("i")] string? Integration,
        [property: JsonPropertyName("r")] string? Reference,
        [property: JsonPropertyName("a")] MeetingAccess Access,
        [property: JsonPropertyName("st")] int StartTimeout,
        [property: JsonPropertyName("dt")] int DepartureTimeout,
        [property: JsonPropertyName("mc")] int MaxConnections,
        [property: JsonPropertyName("md")] int MaxDuration,
        [property: JsonPropertyName("e")] long EndsBy)
    {
        public static Wire From(MeetingRecord record) => new(
            1, record.Integration, record.Reference, record.Policies.Access, record.Policies.StartTimeoutSeconds,
            record.Policies.DepartureTimeoutSeconds, record.Policies.MaxConnections, record.Policies.MaxDurationMinutes,
            record.EndsBy.ToUnixTimeSeconds());

        public MeetingRecord? ToRecord() =>
            Version != 1 || string.IsNullOrEmpty(Integration) || !MeetingNames.IsReference(Reference) || !Enum.IsDefined(Access)
                ? null
                : new MeetingRecord(Integration, Reference!, new MeetingPolicies(Access, StartTimeout, DepartureTimeout, MaxConnections, MaxDuration),
                    DateTimeOffset.FromUnixTimeSeconds(EndsBy));
    }
}
