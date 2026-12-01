using System.Globalization;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Units;

/// <summary>
/// Deterministic, <see cref="LoincCode"/>-keyed bidirectional SI &lt;-&gt; conventional UCUM unit converter with exact molecular-weight and IFCC/NGSP consensus factors.
/// </summary>
public static class UcumUnitConverter
{
    private const string ConverterFormulaKey = "ucum-unit-converter";
    private const string DeltaConverterFormulaKey = "ucum-delta-converter";

    /// <summary>
    /// Converts <paramref name="value"/> for the specified <paramref name="loincCode"/> from <paramref name="fromUnit"/> to <paramref name="toUnit"/> with &lt; 0.01% round-trip tolerance.
    /// </summary>
    /// <param name="loincCode">Validated analyte <see cref="LoincCode"/>.</param>
    /// <param name="value">Numeric measurement value (<see cref="decimal"/>).</param>
    /// <param name="fromUnit">Source <see cref="UcumUnit"/>.</param>
    /// <param name="toUnit">Target <see cref="UcumUnit"/>.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the converted <see cref="decimal"/> value, SHA-256 provenance ID, and citation.</returns>
    public static CalculationOutcome<decimal> Convert(
        LoincCode loincCode,
        decimal value,
        UcumUnit fromUnit,
        UcumUnit toUnit)
    {
        ArgumentNullException.ThrowIfNull(loincCode);
        ArgumentNullException.ThrowIfNull(fromUnit);
        ArgumentNullException.ThrowIfNull(toUnit);

        return Convert(loincCode, value, fromUnit.Value, toUnit.Value);
    }

    /// <summary>
    /// Converts <paramref name="value"/> for the specified <paramref name="loincCode"/> from <paramref name="fromUnit"/> to <paramref name="toUnit"/> after normalizing Unicode/European/Cyrillic unit synonyms.
    /// </summary>
    /// <param name="loincCode">Validated analyte <see cref="LoincCode"/>.</param>
    /// <param name="value">Numeric measurement value (<see cref="decimal"/>).</param>
    /// <param name="fromUnit">Source unit token (for example, <c>mmol/L</c>, <c>mg/dL</c>, <c>µkat/L</c>, <c>мкмоль/л</c>).</param>
    /// <param name="toUnit">Target unit token.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the converted <see cref="decimal"/> value, SHA-256 provenance ID, and citation.</returns>
    public static CalculationOutcome<decimal> Convert(
        LoincCode loincCode,
        decimal value,
        string fromUnit,
        string toUnit)
    {
        ArgumentNullException.ThrowIfNull(loincCode);
        if (string.IsNullOrWhiteSpace(fromUnit) || string.IsNullOrWhiteSpace(toUnit))
        {
            string missingProvenance = ComputeConversionProvenance(ConverterFormulaKey, loincCode.Value, value, fromUnit, toUnit);
            return CalculationOutcome.Failure<decimal>("MISSING_UNIT_TOKEN", "Both source and target unit strings must be non-empty.", missingProvenance, UcumConversionCatalog.TietzCitation);
        }

        string normalizedFrom = NormalizeUnitToken(fromUnit);
        string normalizedTo = NormalizeUnitToken(toUnit);
        string provenanceId = ComputeConversionProvenance(ConverterFormulaKey, loincCode.Value, value, normalizedFrom, normalizedTo);

        if (!UcumConversionCatalog.SpecsByLoinc.TryGetValue(loincCode.Value, out UcumConversionCatalog.AnalyteConversionSpec? spec))
        {
            return CalculationOutcome.Failure<decimal>(
                "UNSUPPORTED_ANALYTE_LOINC",
                string.Create(CultureInfo.InvariantCulture, $"Analyte LOINC '{loincCode.Value}' has no deterministic conversion rule registered."),
                provenanceId,
                UcumConversionCatalog.TietzCitation);
        }

        if (value < 0m)
        {
            return CalculationOutcome.Failure<decimal>(
                "NEGATIVE_ANALYTE_VALUE_INVALID",
                string.Create(CultureInfo.InvariantCulture, $"Analyte value {value} cannot be negative for LOINC '{loincCode.Value}'."),
                provenanceId,
                spec.Citation);
        }

        return EvaluateSpecConversion(spec, loincCode.Value, value, normalizedFrom, normalizedTo, provenanceId);
    }

    /// <summary>
    /// Converts a longitudinal difference (<c>delta</c>) between units for <paramref name="loincCode"/>, omitting affine intercepts (such as HbA1c's <c>+2.152%</c> offset).
    /// </summary>
    /// <param name="loincCode">Validated analyte <see cref="LoincCode"/>.</param>
    /// <param name="deltaValue">Signed difference in <paramref name="fromUnit"/>.</param>
    /// <param name="fromUnit">Source unit token.</param>
    /// <param name="toUnit">Target unit token.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the converted signed delta.</returns>
    public static CalculationOutcome<decimal> ConvertDelta(
        LoincCode loincCode,
        decimal deltaValue,
        string fromUnit,
        string toUnit)
    {
        ArgumentNullException.ThrowIfNull(loincCode);
        if (string.IsNullOrWhiteSpace(fromUnit) || string.IsNullOrWhiteSpace(toUnit))
        {
            string emptyProvenance = ComputeConversionProvenance(DeltaConverterFormulaKey, loincCode.Value, deltaValue, fromUnit, toUnit);
            return CalculationOutcome.Failure<decimal>("MISSING_UNIT_TOKEN", "Both source and target unit strings must be non-empty.", emptyProvenance, UcumConversionCatalog.TietzCitation);
        }

        string normalizedFrom = NormalizeUnitToken(fromUnit);
        string normalizedTo = NormalizeUnitToken(toUnit);
        string provenanceId = ComputeConversionProvenance(DeltaConverterFormulaKey, loincCode.Value, deltaValue, normalizedFrom, normalizedTo);

        if (!UcumConversionCatalog.SpecsByLoinc.TryGetValue(loincCode.Value, out UcumConversionCatalog.AnalyteConversionSpec? spec))
        {
            return CalculationOutcome.Failure<decimal>(
                "UNSUPPORTED_ANALYTE_LOINC",
                string.Create(CultureInfo.InvariantCulture, $"Analyte LOINC '{loincCode.Value}' has no deterministic delta conversion rule registered."),
                provenanceId,
                UcumConversionCatalog.TietzCitation);
        }

        if (!spec.TryResolveUnitFactor(normalizedFrom, out UcumConversionCatalog.UnitTransform fromTransform)
            || !spec.TryResolveUnitFactor(normalizedTo, out UcumConversionCatalog.UnitTransform toTransform))
        {
            return CalculationOutcome.Failure<decimal>(
                "INCOMPATIBLE_ANALYTE_OR_UNIT",
                string.Create(CultureInfo.InvariantCulture, $"Incompatible delta unit conversion '{normalizedFrom}' -> '{normalizedTo}' for {spec.AnalyteName} (LOINC {loincCode.Value})."),
                provenanceId,
                spec.Citation);
        }

        if (string.Equals(normalizedFrom, normalizedTo, StringComparison.Ordinal))
        {
            return CalculationOutcome.Success(deltaValue, provenanceId, spec.Citation);
        }

        decimal convertedDelta = (deltaValue * fromTransform.SlopeToCanonical) / toTransform.SlopeToCanonical;
        return CalculationOutcome.Success(decimal.Round(convertedDelta, 6, MidpointRounding.AwayFromZero), provenanceId, spec.Citation);
    }

    /// <summary>
    /// Converts a raw laboratory value and unit string into the analyte's preferred canonical <see cref="UcumUnit"/>.
    /// </summary>
    /// <param name="loincCode">Validated analyte <see cref="LoincCode"/>.</param>
    /// <param name="value">Raw numeric value.</param>
    /// <param name="rawUnit">Raw unit label printed on the report.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the canonicalized value and <see cref="UcumUnit"/>.</returns>
    public static CalculationOutcome<CanonicalUnitValue> ConvertToCanonical(
        LoincCode loincCode,
        decimal value,
        string rawUnit)
    {
        ArgumentNullException.ThrowIfNull(loincCode);

        string normalizedFrom = string.IsNullOrWhiteSpace(rawUnit) ? string.Empty : NormalizeUnitToken(rawUnit);
        string provenanceId = CalculationProvenance.ComputeId(
            "ucum-canonicalize",
            ("loinc", loincCode.Value),
            ("value", CalculationProvenance.FormatDecimal(value)),
            ("from", normalizedFrom));

        if (!UcumConversionCatalog.SpecsByLoinc.TryGetValue(loincCode.Value, out UcumConversionCatalog.AnalyteConversionSpec? spec))
        {
            return CalculationOutcome.Failure<CanonicalUnitValue>(
                "UNSUPPORTED_ANALYTE_LOINC",
                string.Create(CultureInfo.InvariantCulture, $"Analyte LOINC '{loincCode.Value}' has no canonical UCUM definition registered."),
                provenanceId,
                UcumConversionCatalog.TietzCitation);
        }

        CalculationOutcome<decimal> converted = Convert(loincCode, value, rawUnit, spec.CanonicalUcumUnit);
        if (!converted.IsSuccess)
        {
            return CalculationOutcome.Failure<CanonicalUnitValue>(
                converted.ErrorCode ?? "UNIT_CONVERSION_FAILED",
                converted.ErrorMessage ?? "Unit canonicalization failed.",
                converted.CalculationProvenanceId,
                spec.Citation);
        }

        return CalculationOutcome.Success(
            new CanonicalUnitValue(converted.Value, new UcumUnit(spec.CanonicalUcumUnit)),
            converted.CalculationProvenanceId,
            spec.Citation);
    }

    /// <summary>
    /// Normalizes localized Unicode, Czech/European, and Cyrillic unit notations (for example, <c>µkat/L</c>, <c>μmol/l</c>, <c>мкмоль/л</c>) to canonical case-sensitive UCUM tokens.
    /// </summary>
    /// <param name="rawUnit">The raw unit string.</param>
    /// <returns>The normalized UCUM token.</returns>
    public static string NormalizeUnitToken(string rawUnit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawUnit);

        string trimmed = rawUnit.Trim()
            .Replace('\u00B5', 'u')
            .Replace('\u03BC', 'u')
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (UcumConversionCatalog.UnitSynonyms.TryGetValue(trimmed, out string? exactMatch))
        {
            return exactMatch;
        }

        string upperLookup = trimmed.ToUpperInvariant();
        return UcumConversionCatalog.UnitSynonyms.TryGetValue(upperLookup, out string? caseInsensitiveMatch)
            ? caseInsensitiveMatch
            : trimmed;
    }

    /// <summary>
    /// Parses a localized laboratory numeric token supporting decimal commas (for example, <c>"4,85"</c>) and censored inequality prefixes (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c>).
    /// </summary>
    /// <param name="rawText">Verbatim numeric cell text.</param>
    /// <param name="comparator">Resolved relational comparator (<c>=</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, or <c>&gt;=</c>).</param>
    /// <param name="numericValue">Parsed <see cref="decimal"/> magnitude when successful.</param>
    /// <returns><see langword="true"/> when <paramref name="rawText"/> was parsed cleanly; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseLocalizedNumeric(
        string? rawText,
        out string comparator,
        out decimal numericValue)
    {
        comparator = "=";
        numericValue = 0m;

        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }

        ReadOnlySpan<char> span = ExtractComparatorPrefix(rawText.AsSpan().Trim(), out comparator);
        if (span.IsEmpty)
        {
            return false;
        }

        string normalizedNumber = span.ToString()
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace(',', '.');

        return decimal.TryParse(
            normalizedNumber,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out numericValue);
    }

    private static CalculationOutcome<decimal> EvaluateSpecConversion(
        UcumConversionCatalog.AnalyteConversionSpec spec,
        string loincCode,
        decimal value,
        string normalizedFrom,
        string normalizedTo,
        string provenanceId)
    {
        if (!spec.TryResolveUnitFactor(normalizedFrom, out UcumConversionCatalog.UnitTransform fromTransform)
            || !spec.TryResolveUnitFactor(normalizedTo, out UcumConversionCatalog.UnitTransform toTransform))
        {
            return CalculationOutcome.Failure<decimal>(
                "INCOMPATIBLE_ANALYTE_OR_UNIT",
                string.Create(CultureInfo.InvariantCulture, $"Incompatible unit conversion '{normalizedFrom}' -> '{normalizedTo}' for analyte {spec.AnalyteName} (LOINC {loincCode})."),
                provenanceId,
                spec.Citation);
        }

        if (string.Equals(normalizedFrom, normalizedTo, StringComparison.Ordinal))
        {
            return CalculationOutcome.Success(value, provenanceId, spec.Citation);
        }

        decimal canonicalSiValue = fromTransform.ToCanonical(value);
        decimal convertedValue = toTransform.FromCanonical(canonicalSiValue);
        if (convertedValue < 0m)
        {
            return CalculationOutcome.Failure<decimal>(
                "CONVERTED_VALUE_BELOW_DOMAIN_FLOOR",
                string.Create(CultureInfo.InvariantCulture, $"Converted value {convertedValue:F4} is below the physiological floor for {spec.AnalyteName}."),
                provenanceId,
                spec.Citation);
        }

        return CalculationOutcome.Success(decimal.Round(convertedValue, 6, MidpointRounding.AwayFromZero), provenanceId, spec.Citation);
    }

    private static string ComputeConversionProvenance(
        string formulaKey,
        string loincCode,
        decimal value,
        string? fromUnit,
        string? toUnit) =>
        CalculationProvenance.ComputeId(
            formulaKey,
            ("loinc", loincCode),
            ("value", CalculationProvenance.FormatDecimal(value)),
            ("from", fromUnit ?? string.Empty),
            ("to", toUnit ?? string.Empty));

    private static ReadOnlySpan<char> ExtractComparatorPrefix(ReadOnlySpan<char> span, out string comparator)
    {
        if (span.StartsWith("<=", StringComparison.Ordinal))
        {
            comparator = "<=";
            return span[2..].Trim();
        }

        if (span.StartsWith(">=", StringComparison.Ordinal))
        {
            comparator = ">=";
            return span[2..].Trim();
        }

        (comparator, int consumed) = span[0] switch
        {
            '\u2264' => ("<=", 1),
            '\u2265' => (">=", 1),
            '<' => ("<", 1),
            '>' => (">", 1),
            '=' => ("=", 1),
            _ => ("=", 0),
        };

        return consumed == 0 ? span : span[consumed..].Trim();
    }
}
