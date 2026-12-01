using System.Diagnostics.CodeAnalysis;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Represents a validated RxNorm Concept Unique Identifier (RxCUI) composed of ASCII digits.
/// </summary>
public sealed record RxCui
{
    private const int MaxLength = 12;

    /// <summary>
    /// Initializes a new instance of the <see cref="RxCui"/> record after validating numeric RxCUI syntax.
    /// </summary>
    /// <param name="value">The raw RxCUI numeric identifier.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is empty or contains non-digit characters.</exception>
    public RxCui(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.Trim();
        if (!IsValidSyntax(normalized))
        {
            throw new ArgumentException($"Invalid RxCUI '{value}'. Expected 1 to {MaxLength} ASCII digits.", nameof(value));
        }

        Value = normalized;
    }

    /// <summary>
    /// Gets the canonical numeric RxCUI string.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Parses a candidate string into a validated <see cref="RxCui"/>.
    /// </summary>
    /// <param name="value">The candidate RxCUI string.</param>
    /// <returns>A validated <see cref="RxCui"/>.</returns>
    public static RxCui Parse(string value) => new(value);

    /// <summary>
    /// Attempts to parse a candidate string into a validated <see cref="RxCui"/>.
    /// </summary>
    /// <param name="value">The candidate RxCUI string.</param>
    /// <param name="result">When this method returns <see langword="true"/>, contains the validated <see cref="RxCui"/>; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is a valid RxCUI; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? value, [NotNullWhen(true)] out RxCui? result)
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

        result = new RxCui(normalized);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => Value;

    private static bool IsValidSyntax(string candidate) =>
        candidate.Length is >= 1 and <= MaxLength && candidate.All(char.IsAsciiDigit);
}
