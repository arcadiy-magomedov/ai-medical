using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Interactive longitudinal biomarker or training progression explorer block (<c>SPEC-13</c> Section 4.2).
/// </summary>
/// <param name="BlockId">Deterministic block identifier.</param>
/// <param name="SeriesKey">LOINC code or exercise slug.</param>
/// <param name="TitleLocalized">Localized chart title.</param>
/// <param name="SubtitleLocalized">Localized subtitle.</param>
/// <param name="XAxisLabelLocalized">Localized X-axis label.</param>
/// <param name="YAxisLabelLocalized">Localized Y-axis label.</param>
/// <param name="UnitLabel">Canonical unit label.</param>
/// <param name="Points">Chronological exact-decimal points.</param>
/// <param name="ReferenceBands">Reference interval bands.</param>
/// <param name="SetpointDecimalText">Optional personal homeostatic setpoint decimal string.</param>
/// <param name="PrRiLowDecimalText">Optional personal reference interval lower bound.</param>
/// <param name="PrRiHighDecimalText">Optional personal reference interval upper bound.</param>
/// <param name="Markers">Optional medication/RCV markers.</param>
public sealed record TimeSeriesChartBlockDto(
    [property: JsonPropertyName("blockId")] string BlockId,
    [property: JsonPropertyName("seriesKey")] string SeriesKey,
    [property: JsonPropertyName("titleLocalized")] string TitleLocalized,
    [property: JsonPropertyName("subtitleLocalized")] string SubtitleLocalized,
    [property: JsonPropertyName("xAxisLabelLocalized")] string XAxisLabelLocalized,
    [property: JsonPropertyName("yAxisLabelLocalized")] string YAxisLabelLocalized,
    [property: JsonPropertyName("unitLabel")] string UnitLabel,
    [property: JsonPropertyName("points")] IReadOnlyList<TimeSeriesChartPointItemDto> Points,
    [property: JsonPropertyName("referenceBands")] IReadOnlyList<TimeSeriesReferenceBandItemDto> ReferenceBands,
    [property: JsonPropertyName("setpointDecimalText")] string? SetpointDecimalText = null,
    [property: JsonPropertyName("prRiLowDecimalText")] string? PrRiLowDecimalText = null,
    [property: JsonPropertyName("prRiHighDecimalText")] string? PrRiHighDecimalText = null,
    [property: JsonPropertyName("markers")] IReadOnlyList<TimeSeriesMarkerItemDto>? Markers = null);
