namespace AiMedical.Domain.Ports;

/// <summary>
/// Single workout exposure point for Personal Trainer progression charting (100% <see cref="decimal"/> metrics).
/// </summary>
/// <param name="PerformedAtUtc">Session UTC timestamp.</param>
/// <param name="TonnageKg">Session or exercise tonnage in kilograms (<see cref="decimal"/>).</param>
/// <param name="EstimatedOneRepMaxKg">Consensus Epley/Brzycki <c>e1RM</c> in kilograms (<see langword="null"/> when <c>Age &lt; 18</c> or <c>Reps &gt; 12</c>).</param>
/// <param name="TopSetLoadKg">Optional top-set external load in kilograms (<see cref="decimal"/>).</param>
/// <param name="TopSetReps">Optional top-set repetitions.</param>
/// <param name="BodyweightKg">Optional recorded bodyweight in kilograms (<see cref="decimal"/>).</param>
/// <param name="MeanWorkingRpe">Optional mean working-set RPE (<see cref="decimal"/>).</param>
/// <param name="HasPainFlag">Marks sessions where <c>pain_flag == true</c>.</param>
/// <param name="IsDeloadSession">Marks planned deload sessions.</param>
public sealed record TrainingProgressionPointDto(
    DateTimeOffset PerformedAtUtc,
    decimal TonnageKg,
    decimal? EstimatedOneRepMaxKg,
    decimal? TopSetLoadKg,
    int? TopSetReps,
    decimal? BodyweightKg,
    decimal? MeanWorkingRpe,
    bool HasPainFlag,
    bool IsDeloadSession = false);
