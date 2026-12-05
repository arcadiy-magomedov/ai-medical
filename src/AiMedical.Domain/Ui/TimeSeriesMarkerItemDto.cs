using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Medication or RCV timeline marker for <see cref="TimeSeriesChartBlockDto"/>.
/// </summary>
/// <param name="TimestampIso">Marker UTC ISO-8601 timestamp.</param>
/// <param name="Label">Marker label.</param>
/// <param name="Kind">Marker kind (<c>medication_start</c>, <c>medication_stop</c>, <c>rcv_shift</c>).</param>
public sealed record TimeSeriesMarkerItemDto(
    [property: JsonPropertyName("timestampIso")] string TimestampIso,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("kind")] string Kind);
