namespace AiMedical.Domain.Ports;

/// <summary>
/// Complete localized specification for rendering an adult weight/BMI trajectory or pediatric WHO/CDC growth chart PNG strictly in memory.
/// </summary>
/// <param name="TitleLocalized">Localized chart title.</param>
/// <param name="SubtitleLocalized">Localized context subtitle.</param>
/// <param name="XAxisLabelLocalized">Localized X-axis label.</param>
/// <param name="YAxisLabelLocalized">Localized Y-axis label.</param>
/// <param name="MetricUnit">Display unit (<c>kg</c>, <c>cm</c>, or <c>kg/m^2</c>).</param>
/// <param name="LocaleTag">BCP-47 locale tag.</param>
/// <param name="IsPediatricGrowthChart">True when overlaying WHO/CDC pediatric percentile curves (<c>Age &lt; 18</c>).</param>
/// <param name="PatientPoints">Measured patient points.</param>
/// <param name="ReferencePercentileCurves">Optional WHO/CDC percentile reference curves.</param>
/// <param name="WidthPixels">Target pixel width (defaults to <c>1200</c>).</param>
/// <param name="HeightPixels">Target pixel height (defaults to <c>720</c>).</param>
public sealed record ClinicalAnthropometricChartSpecDto(
    string TitleLocalized,
    string SubtitleLocalized,
    string XAxisLabelLocalized,
    string YAxisLabelLocalized,
    string MetricUnit,
    string LocaleTag,
    bool IsPediatricGrowthChart,
    IReadOnlyList<AnthropometricChartPointDto> PatientPoints,
    IReadOnlyList<GrowthPercentileCurveDto> ReferencePercentileCurves,
    int WidthPixels = 1200,
    int HeightPixels = 720);
