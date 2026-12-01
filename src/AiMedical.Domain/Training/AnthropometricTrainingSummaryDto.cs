namespace AiMedical.Domain.Training;

/// <summary>
/// Read-only anthropometric and weight-trend summary projected for safe Personal Trainer programming (100% <see cref="decimal"/> metrics).
/// </summary>
/// <param name="LatestWeightKg">Latest recorded weight in kilograms (<see cref="decimal"/>).</param>
/// <param name="LatestHeightCm">Latest recorded height in centimeters (<see cref="decimal"/>).</param>
/// <param name="LatestBmiKgPerM2">Latest computed BMI in <c>kg/m^2</c> (<see cref="decimal"/>).</param>
/// <param name="WeightChange30DayKg">30-day weight delta in kilograms (<see cref="decimal"/>).</param>
/// <param name="WeightChange90DayKg">90-day weight delta in kilograms (<see cref="decimal"/>).</param>
/// <param name="PediatricBmiForAgeZScore">WHO/CDC BMI-for-age Z-score when <c>Age &lt; 18</c> (<see cref="decimal"/>).</param>
/// <param name="LatestMeasuredAtUtc">Timestamp of the latest anthropometric observation, if any.</param>
public sealed record AnthropometricTrainingSummaryDto(
    decimal? LatestWeightKg,
    decimal? LatestHeightCm,
    decimal? LatestBmiKgPerM2,
    decimal? WeightChange30DayKg,
    decimal? WeightChange90DayKg,
    decimal? PediatricBmiForAgeZScore,
    DateTimeOffset? LatestMeasuredAtUtc);
