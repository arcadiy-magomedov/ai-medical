namespace AiMedical.Domain.Ports;

/// <summary>
/// Reference WHO/CDC percentile curve (<c>P3</c>, <c>P15</c>, <c>P50</c>, <c>P85</c>, <c>P97</c>) overlaid on pediatric growth charts.
/// </summary>
/// <param name="PercentileRank">Integer percentile rank (for example, <c>3</c>, <c>15</c>, <c>50</c>, <c>85</c>, <c>97</c>).</param>
/// <param name="Label">Display label (for example, <c>P50</c>).</param>
/// <param name="CurvePoints">Ordered reference curve points.</param>
public sealed record GrowthPercentileCurveDto(
    int PercentileRank,
    string Label,
    IReadOnlyList<AnthropometricChartPointDto> CurvePoints);
