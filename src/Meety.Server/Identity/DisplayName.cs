using System.Globalization;
using System.Text;

namespace Meety.Server.Identity;

/// <summary>A visitor's chosen name: trimmed, NFC-normalized, 1-64 user-perceived characters, no
/// control or invisible formatting characters (which could spoof other names). Not an identity.</summary>
public static class DisplayName
{
    public const int MaxLength = 64;

    /// <summary>Normalizes and validates <paramref name="input"/>; returns false with a reason that
    /// never repeats the input.</summary>
    public static bool TryNormalize(string? input, out string normalized, out string error)
    {
        normalized = string.Empty;
        string candidate;
        try
        {
            candidate = (input ?? string.Empty).Normalize(NormalizationForm.FormC).Trim();
        }
        catch (ArgumentException)
        {
            error = "The display name contains invalid characters.";
            return false;
        }

        if (candidate.Length == 0)
        {
            error = "The display name is required.";
            return false;
        }

        if (new StringInfo(candidate).LengthInTextElements > MaxLength || candidate.Length > MaxLength * 4)
        {
            error = $"The display name can have at most {MaxLength} characters.";
            return false;
        }

        // Strict decoding: EnumerateRunes would silently turn a lone surrogate into U+FFFD.
        ReadOnlySpan<char> remaining = candidate;
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out Rune rune, out int consumed) != System.Buffers.OperationStatus.Done)
            {
                error = "The display name contains invalid characters.";
                return false;
            }

            if (!IsAllowed(rune))
            {
                error = "The display name contains control or invisible formatting characters.";
                return false;
            }

            remaining = remaining[consumed..];
        }

        normalized = candidate;
        error = string.Empty;
        return true;
    }

    private static bool IsAllowed(Rune rune)
    {
        UnicodeCategory category = Rune.GetUnicodeCategory(rune);
        return category switch
        {
            UnicodeCategory.Control => false,
            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator => false,
            UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate => false,
            // Format characters include bidi overrides (U+202E) and zero-width spaces; keep only the
            // joiners that emoji and some scripts need.
            UnicodeCategory.Format => rune.Value is 0x200C or 0x200D,
            // U+FFFD marks text that was already corrupted on the way in.
            _ => rune.Value != 0xFFFD,
        };
    }
}
