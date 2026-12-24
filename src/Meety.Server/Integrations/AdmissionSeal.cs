using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace Meety.Server.Integrations;

/// <summary>What Meety's page does when the person leaves an integration meeting.</summary>
public enum LeaveAction
{
    Stay,
    Close,
    Return,
    CloseOrReturn,
}

/// <summary>Devices and entry as the application asked for them.</summary>
public sealed record EntryOptions(bool Camera, bool Microphone, bool Sound, bool JoinDirectly, LeaveAction OnLeave, string? ReturnUrl)
{
    public static readonly EntryOptions Plain = new(false, false, true, false, LeaveAction.Stay, null);
}

/// <summary>Permission to enter one occurrence of a meeting, carried in a link's fragment. A personal
/// admission names its connection and the person's name and expires; the open meeting's common link
/// (<see cref="Identity"/> null) lets anybody in under a name of their own while the occurrence runs.</summary>
public sealed record AdmissionTicket(
    string Integration, string Reference, string Occurrence, ConnectionIdentity? Identity, string? DisplayName,
    EntryOptions Entry, DateTimeOffset? ExpiresAt)
{
    public bool IsCommon => Identity is null;
}

/// <summary>Seals and opens <see cref="AdmissionTicket"/> with Meety's Data Protection key ring, as
/// base64url for a URL fragment. Opening fails, never throws, for anything Meety did not seal.</summary>
public sealed class AdmissionSeal(IDataProtectionProvider provider)
{
    private const string Purpose = "meety integration admission v1";

    /// <summary>Longer input is not even tried (a ticket is a few hundred characters).</summary>
    public const int MaxLength = 4096;

    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string Seal(AdmissionTicket ticket) =>
        TrySeal(ticket, out string sealedText) ? sealedText : throw new ArgumentException($"The sealed ticket exceeds {MaxLength} characters.", nameof(ticket));

    /// <summary>Seals <paramref name="ticket"/>; false when the result is longer than <see cref="TryOpen"/> reads.</summary>
    public bool TrySeal(AdmissionTicket ticket, out string sealedText)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        sealedText = ConnectionIdentity.Base64Url(_protector.Protect(JsonSerializer.SerializeToUtf8Bytes(Wire.From(ticket), Json)));
        return sealedText.Length <= MaxLength;
    }

    public bool TryOpen(string? text, out AdmissionTicket ticket)
    {
        ticket = null!;
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength)
        {
            return false;
        }

        try
        {
            string padded = text.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - (padded.Length % 4)) % 4);
            Wire? wire = JsonSerializer.Deserialize<Wire>(_protector.Unprotect(Convert.FromBase64String(padded)), Json);
            if (wire?.ToTicket() is not { } valid)
            {
                return false;
            }

            ticket = valid;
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
        [property: JsonPropertyName("o")] string? Occurrence,
        [property: JsonPropertyName("id")] string? Identity,
        [property: JsonPropertyName("n")] string? DisplayName,
        [property: JsonPropertyName("cam")] bool Camera,
        [property: JsonPropertyName("mic")] bool Microphone,
        [property: JsonPropertyName("snd")] bool Sound,
        [property: JsonPropertyName("jd")] bool JoinDirectly,
        [property: JsonPropertyName("ol")] LeaveAction OnLeave,
        [property: JsonPropertyName("ru")] string? ReturnUrl,
        [property: JsonPropertyName("x")] long ExpiresAt)
    {
        public static Wire From(AdmissionTicket ticket) => new(
            1, ticket.Integration, ticket.Reference, ticket.Occurrence, ticket.Identity?.Value, ticket.DisplayName,
            ticket.Entry.Camera, ticket.Entry.Microphone, ticket.Entry.Sound, ticket.Entry.JoinDirectly, ticket.Entry.OnLeave,
            ticket.Entry.ReturnUrl, ticket.ExpiresAt?.ToUnixTimeSeconds() ?? 0);

        public AdmissionTicket? ToTicket()
        {
            if (Version != 1 || string.IsNullOrEmpty(Integration) || !MeetingNames.IsReference(Reference)
                || string.IsNullOrEmpty(Occurrence) || !Enum.IsDefined(OnLeave))
            {
                return null;
            }

            ConnectionIdentity? identity = null;
            if (Identity is not null)
            {
                // A personal admission always has its connection, its name and an expiry.
                if (!ConnectionIdentity.TryParse(Identity, out ConnectionIdentity parsed) || string.IsNullOrEmpty(DisplayName) || ExpiresAt <= 0)
                {
                    return null;
                }

                identity = parsed;
            }

            return new AdmissionTicket(
                Integration, Reference!, Occurrence, identity, identity is null ? null : DisplayName,
                new EntryOptions(Camera, Microphone, Sound, JoinDirectly, OnLeave, ReturnUrl),
                ExpiresAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(ExpiresAt) : null);
        }
    }
}
