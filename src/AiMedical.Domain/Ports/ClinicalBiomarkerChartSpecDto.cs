using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ports;

/// <summary>
/// Complete localized specification for rendering a longitudinal biomarker trend PNG strictly in memory.
/// </summary>
/// <param name="LoincCode">Canonical <see cref="Primitives.LoincCode"/> plotted on the chart.</param>
/// <param name="CanonicalUnit">Harmonized <see cref="UcumUnit"/>.</param>
/// <param name="TitleLocalized">Localized chart title.</param>
/// <param name="SubtitleLocalized">Localized context subtitle.</param>
/// <param name="XAxisLabelLocalized">Localized calendar X-axis label.</param>
/// <param name="YAxisLabelLocalized">Localized unit-qualified Y-axis label.</param>
/// <param name="LocaleTag">BCP-47 locale tag governing Latin/Cyrillic typography and date formatting.</param>
/// <param name="Points">Chronological biomarker observations.</param>
/// <param name="ReferenceBands">Shaded reference-interval band segments.</param>
/// <param name="WidthPixels">Target pixel width (defaults to <c>1200</c>).</param>
/// <param name="HeightPixels">Target pixel height (defaults to <c>720</c>).</param>
public sealed record ClinicalBiomarkerChartSpecDto(
    LoincCode LoincCode,
    UcumUnit CanonicalUnit,
    string TitleLocalized,
    string SubtitleLocalized,
    string XAxisLabelLocalized,
    string YAxisLabelLocalized,
    string LocaleTag,
    IReadOnlyList<ClinicalBiomarkerChartPointDto> Points,
    IReadOnlyList<ClinicalReferenceBandSegmentDto> ReferenceBands,
    int WidthPixels = 1200,
    int HeightPixels = 720);
