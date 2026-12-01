namespace AiMedical.Domain.Training;

/// <summary>
/// Mandatory pre-prescription training diary analysis produced by <c>TrainingAnalyticsCalculator</c> using exact <see cref="decimal"/> metrics (ADR-009 &amp; ADR-010).
/// </summary>
/// <param name="BasedOnDiaryThroughUtc">Deterministic UTC watermark echoed into <see cref="TrainingRoutineProposalDto.BasedOnDiaryThroughUtc"/> and verified by <c>OnAgentStop</c>.</param>
/// <param name="LookbackDays">Analyzed rolling lookback window in days.</param>
/// <param name="AnalyzedSessionCount">Total logged workout sessions analyzed through <paramref name="BasedOnDiaryThroughUtc"/> (<c>&gt;= 0</c>).</param>
/// <param name="Acute7DayTonnageKg">Rolling 7-day external tonnage in kilograms (<see cref="decimal"/>).</param>
/// <param name="Chronic28DayWeeklyAverageTonnageKg">Rolling 28-day chronic weekly average tonnage in kilograms (<see cref="decimal"/>).</param>
/// <param name="AcuteChronicWorkloadRatio">Coupled 7d:28d <c>ACWR</c> (<see cref="decimal"/>), or <see langword="null"/> under cold-start guard (<c>&lt; 14</c> days / <c>&lt; 4</c> sessions).</param>
/// <param name="WeekOverWeekTonnageDeltaPercent">Week-over-week percentage change in tonnage (<see cref="decimal"/>).</param>
/// <param name="WorkloadRiskZone">Evaluated <see cref="AcwrRiskZone"/>.</param>
/// <param name="WeeklyVolumeSpikeDetected">True when weekly tonnage or hard-set progression exceeds <c>+15.0m%</c> or <c>ACWR &gt; 1.30m</c>.</param>
/// <param name="DeloadRecommended">True when systemic or multi-lift fatigue criteria warrant a deload microcycle.</param>
/// <param name="AdherencePercentage">Capped adherence percentage (<c>0m..100m</c>) against active goal frequency, when an active goal exists.</param>
/// <param name="ExerciseProgressions">Per-exercise progression summaries.</param>
/// <param name="PainRegressionAlerts">Active pain-flag regression alerts requiring unloading or substitution.</param>
/// <param name="CalculationProvenanceIds">Deterministic provenance identifiers bound into <see cref="TrainingRoutineProposalDto.CalculationProvenanceIds"/>.</param>
public sealed record TrainingDiaryAnalysisDto(
    DateTimeOffset BasedOnDiaryThroughUtc,
    int LookbackDays,
    int AnalyzedSessionCount,
    decimal Acute7DayTonnageKg,
    decimal Chronic28DayWeeklyAverageTonnageKg,
    decimal? AcuteChronicWorkloadRatio,
    decimal? WeekOverWeekTonnageDeltaPercent,
    AcwrRiskZone WorkloadRiskZone,
    bool WeeklyVolumeSpikeDetected,
    bool DeloadRecommended,
    decimal? AdherencePercentage,
    IReadOnlyList<ExerciseProgressionSummaryDto> ExerciseProgressions,
    IReadOnlyList<PainRegressionAlertDto> PainRegressionAlerts,
    IReadOnlyList<string> CalculationProvenanceIds);
