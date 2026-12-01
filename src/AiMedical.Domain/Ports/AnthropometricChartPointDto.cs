namespace AiMedical.Domain.Ports;

/// <summary>
/// Single anthropometric measurement or reference curve point for weight, BMI, or pediatric WHO/CDC growth charts (<see cref="decimal"/>).
/// </summary>
/// <param name="MeasuredAtUtc">Measurement UTC timestamp.</param>
/// <param name="Value">Metric value (<c>kg</c>, <c>cm</c>, or <c>kg/m^2</c> as <see cref="decimal"/>).</param>
/// <param name="ZScore">Optional pediatric Z-score (<see cref="decimal"/>).</param>
/// <param name="Percentile">Optional pediatric percentile (<see cref="decimal"/>).</param>
public sealed record AnthropometricChartPointDto(
    DateTimeOffset MeasuredAtUtc,
    decimal Value,
    decimal? ZScore = null,
    decimal? Percentile = null);
