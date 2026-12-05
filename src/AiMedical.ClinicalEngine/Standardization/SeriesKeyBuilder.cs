using AiMedical.ClinicalEngine.Terminology;

namespace AiMedical.ClinicalEngine.Standardization;

/// <summary>
/// Constructs canonical longitudinal <c>series_id</c> keys and assay comparability group keys ported from
/// <c>mirobody/standardize/series.py</c> (<c>SPEC-09</c> Section 3 &amp; <c>SPEC-10</c> H19).
/// </summary>
public static class SeriesKeyBuilder
{
    /// <summary>
    /// Prefix for standardized LOINC series.
    /// </summary>
    public const string LoincPrefix = "loinc:";

    /// <summary>
    /// Prefix for standardized ICPC-3 symptom/condition series.
    /// </summary>
    public const string Icpc3Prefix = "icpc3:";

    /// <summary>
    /// Prefix for isolated uncoded local series.
    /// </summary>
    public const string LocalPrefix = "local:";

    private static readonly HashSet<string> _massMolarPropertyStems = new(StringComparer.Ordinal)
    {
        "Cnc", "Cnt", "Rat", "Fr", "Crto", "Rto", "CncDiff", "CntDiff",
    };

    /// <summary>
    /// Folds mass (<c>M*</c>) and substance/molar (<c>S*</c>) LOINC property codes onto one dimension (<c>Q*</c>)
    /// so mass and molar codes of the same analyte share one <c>series_id</c>.
    /// </summary>
    /// <param name="property">LOINC PROPERTY axis token.</param>
    /// <returns>Dimension-folded property token.</returns>
    public static string PropertyDimension(string? property)
    {
        string p = (property ?? string.Empty).Trim();
        if (p.Length > 1 && (p[0] == 'M' || p[0] == 'S') && _massMolarPropertyStems.Contains(p[1..]))
        {
            return "Q" + p[1..];
        }

        return p;
    }

    /// <summary>
    /// Builds the unified LOINC series key <c>loinc:COMPONENT|SYSTEM|TIME|SCALE|dim(PROPERTY)</c>.
    /// </summary>
    /// <param name="axis">Resolved LOINC axis metadata.</param>
    /// <returns>Canonical LOINC <c>series_id</c>.</returns>
    public static string BuildLoincSeriesId(LoincAxisEntry axis)
    {
        string sys = NormalizeSystemGroup(axis.System);
        return $"{LoincPrefix}{axis.Component.Trim()}|{sys}|{axis.TimeAspect.Trim()}|{axis.Scale.Trim()}|{PropertyDimension(axis.Property)}";
    }

    /// <summary>
    /// Builds the statistical assay method comparability key (<c>SPEC-10</c> H19) preventing non-standardized
    /// immunoassay shifts from being pooled silently across incompatible methods.
    /// </summary>
    /// <param name="axis">Resolved LOINC axis metadata.</param>
    /// <returns>Method comparability key.</returns>
    public static string BuildMethodEquivalenceKey(LoincAxisEntry axis) =>
        string.IsNullOrWhiteSpace(axis.Method) ? "methodless_or_standard" : NameKeyFolder.ToLowerInvariantFast(axis.Method.Trim());

    /// <summary>
    /// Builds an <c>ICPC-3</c> series key.
    /// </summary>
    /// <param name="icpc3Code">Verbatim ICPC-3 code.</param>
    /// <returns>Canonical <c>icpc3:</c> series key.</returns>
    public static string BuildIcpc3SeriesId(string icpc3Code)
    {
        ArgumentNullException.ThrowIfNull(icpc3Code);
        return $"{Icpc3Prefix}{icpc3Code.Trim()}";
    }

    /// <summary>
    /// Builds an isolated uncoded local series key <c>local:name_key|unit</c>.
    /// </summary>
    /// <param name="nameKey">Folded indicator name key.</param>
    /// <param name="unitUcum">Normalized or raw unit token.</param>
    /// <returns>Isolated <c>local:</c> series key.</returns>
    public static string BuildLocalSeriesId(string nameKey, string unitUcum) =>
        $"{LocalPrefix}{nameKey}|{unitUcum}";

    private static string NormalizeSystemGroup(string system)
    {
        string trimmed = system.Trim();
        return trimmed is "Ser" or "Plas" ? "Ser/Plas" : trimmed;
    }
}
