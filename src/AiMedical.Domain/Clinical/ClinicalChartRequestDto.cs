using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Declarative specification for an in-memory longitudinal biomarker or growth chart requested alongside clinical advice.
/// </summary>
/// <param name="ChartId">UUIDv7 chart specification identifier.</param>
/// <param name="LoincCode">Optional <see cref="Primitives.LoincCode"/> when plotting a biomarker trend; <see langword="null"/> for anthropometric growth charts.</param>
/// <param name="TitleLocalized">Localized chart title in <c>DetectedLocale</c>.</param>
/// <param name="XAxisLabelLocalized">Localized calendar date X-axis label.</param>
/// <param name="YAxisLabelLocalized">Localized unit-qualified Y-axis label.</param>
public sealed record ClinicalChartRequestDto(
    Guid ChartId,
    LoincCode? LoincCode,
    string TitleLocalized,
    string XAxisLabelLocalized,
    string YAxisLabelLocalized);
