using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AiMedical.ClinicalEngine.Provenance;

/// <summary>
/// Generates deterministic SHA-256 calculation provenance identifiers over canonicalized formula keys and inputs.
/// </summary>
public static class CalculationProvenance
{
    private const int PrefixByteCount = 12;

    /// <summary>
    /// Computes a deterministic SHA-256-prefixed provenance identifier (<c>calc-&lt;24-hex&gt;</c>) over a formula identifier and ordered inputs.
    /// </summary>
    /// <param name="formulaId">Canonical identifier of the clinical or exercise-science formula.</param>
    /// <param name="inputs">Ordered key-value input pairs canonicalized with <see cref="CultureInfo.InvariantCulture"/>.</param>
    /// <returns>A deterministic lowercase provenance identifier.</returns>
    public static string ComputeId(string formulaId, params ReadOnlySpan<(string Key, string Value)> inputs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(formulaId);

        var builder = new StringBuilder(128);
        builder.Append("aimed-clinical-engine:v1:");
        builder.Append(formulaId.Trim());

        foreach ((string key, string value) in inputs)
        {
            builder.Append('|');
            builder.Append(key);
            builder.Append('=');
            builder.Append(value);
        }

        byte[] payloadBytes = Encoding.UTF8.GetBytes(builder.ToString());
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(payloadBytes, digest);
        return string.Concat("calc-", Convert.ToHexStringLower(digest[..PrefixByteCount]));
    }

    /// <summary>
    /// Formats a <see cref="decimal"/> canonically using <see cref="CultureInfo.InvariantCulture"/> after stripping trailing fractional zeros.
    /// </summary>
    /// <param name="value">The decimal value to canonicalize.</param>
    /// <returns>The invariant string representation.</returns>
    public static string FormatDecimal(decimal value) =>
        (value / 1.000000000000000000000000000000000m).ToString("G29", CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats an optional <see cref="decimal"/> canonically using <see cref="CultureInfo.InvariantCulture"/>.
    /// </summary>
    /// <param name="value">The nullable decimal value to canonicalize.</param>
    /// <returns>The invariant string representation, or <c>"null"</c> when <paramref name="value"/> is <see langword="null"/>.</returns>
    public static string FormatNullableDecimal(decimal? value) =>
        value.HasValue ? FormatDecimal(value.Value) : "null";
}
