using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Reference interval band segment for <see cref="TimeSeriesChartBlockDto"/>.
/// </summary>
/// <param name="StartIso">Segment start UTC ISO-8601 timestamp.</param>
/// <param name="EndIso">Segment end UTC ISO-8601 timestamp.</param>
/// <param name="LowDecimalText">Optional lower bound decimal string.</param>
/// <param name="HighDecimalText">Optional upper bound decimal string.</param>
/// <param name="Label">Band label.</param>
public sealed record TimeSeriesReferenceBandItemDto(
    [property: JsonPropertyName("startIso")] string StartIso,
    [property: JsonPropertyName("endIso")] string EndIso,
    [property: JsonPropertyName("lowDecimalText")] string? LowDecimalText,
    [property: JsonPropertyName("highDecimalText")] string? HighDecimalText,
    [property: JsonPropertyName("label")] string Label);
