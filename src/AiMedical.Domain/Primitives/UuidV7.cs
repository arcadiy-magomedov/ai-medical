using System.Globalization;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Provides deterministic generation, formatting, and validation helpers for canonical lowercase 36-character RFC 9562 UUIDv7 identifiers.
/// </summary>
public static class UuidV7
{
    private const int CanonicalLength = 36;

    /// <summary>
    /// Creates a new RFC 9562 version 7 <see cref="Guid"/>.
    /// </summary>
    /// <returns>A newly generated version 7 <see cref="Guid"/>.</returns>
    public static Guid NewUuidV7() => Guid.CreateVersion7();

    /// <summary>
    /// Creates a new RFC 9562 version 7 <see cref="Guid"/> seeded with an explicit timestamp.
    /// </summary>
    /// <param name="timestamp">The timestamp to encode into the 48-bit Unix epoch millisecond prefix.</param>
    /// <returns>A newly generated version 7 <see cref="Guid"/>.</returns>
    public static Guid NewUuidV7(DateTimeOffset timestamp) => Guid.CreateVersion7(timestamp);

    /// <summary>
    /// Creates a new RFC 9562 version 7 <see cref="Guid"/> anchored to the supplied <see cref="TimeProvider"/>.
    /// </summary>
    /// <param name="timeProvider">The deterministic clock source providing the current UTC timestamp.</param>
    /// <returns>A newly generated version 7 <see cref="Guid"/>.</returns>
    public static Guid NewUuidV7(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return Guid.CreateVersion7(timeProvider.GetUtcNow());
    }

    /// <summary>
    /// Formats a <see cref="Guid"/> as its canonical 36-character lowercase hyphenated representation (<c>D</c> format).
    /// </summary>
    /// <param name="value">The identifier value to format.</param>
    /// <returns>A 36-character lowercase <c>xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx</c> string.</returns>
    public static string FormatCanonical(Guid value) => value.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>
    /// Determines whether a <see cref="Guid"/> represents a non-empty RFC 9562 version 7 UUID.
    /// </summary>
    /// <param name="value">The identifier to inspect.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> has version 7 and RFC 9562 variant bits; otherwise, <see langword="false"/>.</returns>
    public static bool IsUuidV7(Guid value) =>
        value != Guid.Empty && value.Version == 7 && (value.Variant & 0b1100) == 0b1000;

    /// <summary>
    /// Attempts to parse a strictly lowercase 36-character canonical RFC 9562 UUIDv7 string.
    /// </summary>
    /// <param name="input">The candidate string to validate and parse.</param>
    /// <param name="result">When this method returns <see langword="true"/>, contains the parsed version 7 <see cref="Guid"/>; otherwise, <see cref="Guid.Empty"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="input"/> is a lowercase 36-character canonical UUIDv7; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseCanonicalUuidV7(string? input, out Guid result)
    {
        if (input is null || !IsCanonicalLowercaseHyphenatedHex(input))
        {
            result = Guid.Empty;
            return false;
        }

        if (input[14] != '7' || input[19] is not ('8' or '9' or 'a' or 'b'))
        {
            result = Guid.Empty;
            return false;
        }

        if (!Guid.TryParseExact(input, "D", out Guid parsed) || parsed == Guid.Empty)
        {
            result = Guid.Empty;
            return false;
        }

        result = parsed;
        return true;
    }

    /// <summary>
    /// Attempts to parse any non-empty strictly lowercase 36-character canonical UUID string (<c>D</c> format).
    /// </summary>
    /// <param name="input">The candidate string to validate and parse.</param>
    /// <param name="result">When this method returns <see langword="true"/>, contains the parsed <see cref="Guid"/>; otherwise, <see cref="Guid.Empty"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="input"/> is a non-empty lowercase 36-character canonical UUID; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseCanonicalUuid(string? input, out Guid result)
    {
        if (input is null || !IsCanonicalLowercaseHyphenatedHex(input))
        {
            result = Guid.Empty;
            return false;
        }

        if (!Guid.TryParseExact(input, "D", out Guid parsed) || parsed == Guid.Empty)
        {
            result = Guid.Empty;
            return false;
        }

        result = parsed;
        return true;
    }

    private static bool IsCanonicalLowercaseHyphenatedHex(string input)
    {
        if (input.Length != CanonicalLength)
        {
            return false;
        }

        for (int index = 0; index < CanonicalLength; index++)
        {
            char character = input[index];
            bool isHyphenSlot = index is 8 or 13 or 18 or 23;
            if (isHyphenSlot)
            {
                if (character != '-')
                {
                    return false;
                }
            }
            else if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}
