namespace AiMedical.Domain.Ports;

/// <summary>
/// Age- and sex-adjusted reference interval band segment shaded behind a longitudinal biomarker chart.
/// </summary>
/// <param name="FromUtc">Segment start UTC timestamp.</param>
/// <param name="ToUtc">Segment end UTC timestamp.</param>
/// <param name="Low">Optional lower normal bound (<see cref="decimal"/>).</param>
/// <param name="High">Optional upper normal bound (<see cref="decimal"/>).</param>
/// <param name="BandLabelLocalized">Optional localized annotation (for example, pediatric age-stepped range label).</param>
public sealed record ClinicalReferenceBandSegmentDto(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    decimal? Low,
    decimal? High,
    string? BandLabelLocalized = null);
