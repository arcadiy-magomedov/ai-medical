namespace AiMedical.Domain.Longitudinal;

/// <summary>
/// Represents a single chronologically ordered biomarker point fed into longitudinal dynamics calculators.
/// </summary>
/// <param name="ObservationRid">Citation handle (<c>obs:&lt;uuid&gt;</c>).</param>
/// <param name="LocalDate">Specimen collection local calendar date.</param>
/// <param name="ObservedAtUtc">UTC timestamp.</param>
/// <param name="CanonicalValue">Numeric value in canonical series UCUM units.</param>
/// <param name="CanonicalUnitUcum">Canonical series UCUM unit.</param>
/// <param name="Comparator">Inequality comparator (<c>""</c> when uncensored).</param>
/// <param name="CanonicalRefLow">Optional normalized lower lab reference limit.</param>
/// <param name="CanonicalRefHigh">Optional normalized upper lab reference limit.</param>
/// <param name="MethodEquivalenceKey">Assay comparability key (<c>SPEC-10</c> H19).</param>
/// <param name="IsAcuteEpisodeExcluded">Whether an acute illness/inflammation marker (e.g., CRP &gt; 10 mg/L) excludes this date from baseline pooling.</param>
/// <param name="SourceUnitText">Original printed unit before conversion.</param>
public sealed record SeriesDataPoint(
    string ObservationRid,
    DateOnly LocalDate,
    DateTimeOffset ObservedAtUtc,
    decimal CanonicalValue,
    string CanonicalUnitUcum,
    string Comparator = "",
    decimal? CanonicalRefLow = null,
    decimal? CanonicalRefHigh = null,
    string MethodEquivalenceKey = "methodless_or_standard",
    bool IsAcuteEpisodeExcluded = false,
    string SourceUnitText = "");
