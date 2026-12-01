using AiMedical.Domain.Clinical;

namespace AiMedical.Domain.Ports;

/// <summary>
/// Single harmonized biomarker data point for in-memory longitudinal clinical chart rendering (uses exact <see cref="decimal"/>).
/// </summary>
/// <param name="ObservedAtUtc">Specimen collection UTC timestamp.</param>
/// <param name="Value">Harmonized numeric value in the chart's canonical UCUM unit (<see cref="decimal"/>).</param>
/// <param name="AbnormalClassification">Evaluated <see cref="LabAbnormalityClassification"/>.</param>
/// <param name="SeriesSegmentIndex">Segment index separating non-comparable assay methodologies without connecting across method shifts.</param>
public sealed record ClinicalBiomarkerChartPointDto(
    DateTimeOffset ObservedAtUtc,
    decimal Value,
    LabAbnormalityClassification AbnormalClassification,
    int SeriesSegmentIndex = 0);
