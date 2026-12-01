using System.Diagnostics.CodeAnalysis;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Represents a validated Logical Observation Identifiers Names and Codes (LOINC) identifier (for example, <c>2160-0</c> or <c>6768-6</c>).
/// </summary>
public sealed record LoincCode
{
    private const int MaxDigitsBeforeHyphen = 7;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoincCode"/> record after validating LOINC syntax.
    /// </summary>
    /// <param name="value">The raw LOINC identifier string.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> does not match canonical <c>[0-9]{1,7}-[0-9]</c> syntax.</exception>
    public LoincCode(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.Trim();
        if (!IsValidSyntax(normalized))
        {
            throw new ArgumentException($"Invalid LOINC code format '{value}'. Expected '<digits>-<checkDigit>'.", nameof(value));
        }

        Value = normalized;
    }

    /// <summary>
    /// Gets the canonical LOINC code string.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Parses a LOINC code string into a <see cref="LoincCode"/> instance.
    /// </summary>
    /// <param name="value">The candidate LOINC code string.</param>
    /// <returns>A validated <see cref="LoincCode"/>.</returns>
    public static LoincCode Parse(string value) => new(value);

    /// <summary>
    /// Attempts to parse a candidate string into a validated <see cref="LoincCode"/>.
    /// </summary>
    /// <param name="value">The candidate LOINC code string.</param>
    /// <param name="result">When this method returns <see langword="true"/>, contains the validated <see cref="LoincCode"/>; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is a syntactically valid LOINC code; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? value, [NotNullWhen(true)] out LoincCode? result)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            result = null;
            return false;
        }

        string normalized = value.Trim();
        if (!IsValidSyntax(normalized))
        {
            result = null;
            return false;
        }

        result = new LoincCode(normalized);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => Value;

    private static bool IsValidSyntax(string candidate)
    {
        int hyphenIndex = candidate.IndexOf('-', StringComparison.Ordinal);
        if (hyphenIndex < 1 || hyphenIndex > MaxDigitsBeforeHyphen || hyphenIndex != candidate.Length - 2)
        {
            return false;
        }

        for (int index = 0; index < hyphenIndex; index++)
        {
            if (!char.IsAsciiDigit(candidate[index]))
            {
                return false;
            }
        }

        return char.IsAsciiDigit(candidate[^1]);
    }
}
