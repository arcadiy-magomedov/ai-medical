using System.Diagnostics.CodeAnalysis;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Represents a case-sensitive Unified Code for Units of Measure (UCUM) unit expression (for example, <c>umol/L</c>, <c>mmol/L</c>, <c>U/L</c>, or <c>10*9/L</c>).
/// </summary>
public sealed record UcumUnit
{
    private const int MaxLength = 32;

    /// <summary>
    /// Initializes a new instance of the <see cref="UcumUnit"/> record, preserving exact UCUM case sensitivity.
    /// </summary>
    /// <param name="value">The case-sensitive UCUM unit string.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is blank, exceeds length bounds, or contains non-printable/whitespace characters.</exception>
    public UcumUnit(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.Trim();
        if (!IsValidSyntax(normalized))
        {
            throw new ArgumentException($"Invalid UCUM unit '{value}'. Expected 1 to {MaxLength} printable non-whitespace ASCII characters.", nameof(value));
        }

        Value = normalized;
    }

    /// <summary>
    /// Gets the case-sensitive canonical UCUM unit string.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Parses a candidate string into a validated <see cref="UcumUnit"/>.
    /// </summary>
    /// <param name="value">The candidate UCUM unit string.</param>
    /// <returns>A validated <see cref="UcumUnit"/>.</returns>
    public static UcumUnit Parse(string value) => new(value);

    /// <summary>
    /// Attempts to parse a candidate string into a validated <see cref="UcumUnit"/>.
    /// </summary>
    /// <param name="value">The candidate UCUM unit string.</param>
    /// <param name="result">When this method returns <see langword="true"/>, contains the validated <see cref="UcumUnit"/>; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is a valid UCUM unit token; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? value, [NotNullWhen(true)] out UcumUnit? result)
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

        result = new UcumUnit(normalized);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => Value;

    private static bool IsValidSyntax(string candidate) =>
        candidate.Length is >= 1 and <= MaxLength
        && candidate.All(static character => character is >= '!' and <= '~');
}
