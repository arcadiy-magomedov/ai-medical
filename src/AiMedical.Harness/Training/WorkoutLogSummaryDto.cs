using AiMedical.ClinicalEngine.Training;
using AiMedical.Domain.Training;

namespace AiMedical.Harness.Training;

/// <summary>
/// Deterministic <see cref="decimal"/> workout logging summary produced from natural-language workout feedback
/// via <see cref="WorkoutFeedbackParser"/>, <see cref="TrainingAnalyticsCalculator"/>, and <see cref="ITrainerPatientScope.LogWorkoutSessionAsync"/>.
/// </summary>
/// <param name="LoggedSession">Persisted workout session confirmation.</param>
/// <param name="SetMetrics">Deterministic per-set tonnage and rep-capped Epley/Brzycki <c>e1RM</c> metrics.</param>
/// <param name="TotalSessionTonnageKg">Exact <see cref="decimal"/> total session external tonnage in kilograms.</param>
/// <param name="TopConsensusE1RmKg">Highest valid consensus <c>e1RM</c> across logged sets (<see langword="null"/> for youth <c>&lt; 18y</c> or sets <c>&gt; 12</c> reps).</param>
/// <param name="CalculationProvenanceIds">Deterministic <c>TrainingAnalyticsCalculator</c> provenance IDs.</param>
/// <param name="LocalizedSummaryMessage">Localized confirmation summary in the user's detected language.</param>
/// <param name="DisclaimerText">Localized non-rehabilitative Personal Trainer safety disclaimer.</param>
public sealed record WorkoutLogSummaryDto(
    WorkoutSessionLoggedDto LoggedSession,
    IReadOnlyList<SetStrengthMetrics> SetMetrics,
    decimal TotalSessionTonnageKg,
    decimal? TopConsensusE1RmKg,
    IReadOnlyList<string> CalculationProvenanceIds,
    string LocalizedSummaryMessage,
    string DisclaimerText);
