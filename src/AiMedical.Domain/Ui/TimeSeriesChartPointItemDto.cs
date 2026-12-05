using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Exact decimal data point for <see cref="TimeSeriesChartBlockDto"/>.
/// </summary>
/// <param name="TimestampIso">UTC ISO-8601 observation timestamp.</param>
/// <param name="ValueDecimalText">Exact base-10 decimal value string.</param>
/// <param name="FlagCode">Abnormality classification code.</param>
/// <param name="SegmentIndex">Method-equivalence segment index.</param>
public sealed record TimeSeriesChartPointItemDto(
    [property: JsonPropertyName("timestampIso")] string TimestampIso,
    [property: JsonPropertyName("valueDecimalText")] string ValueDecimalText,
    [property: JsonPropertyName("flagCode")] string FlagCode,
    [property: JsonPropertyName("segmentIndex")] int SegmentIndex = 0);
