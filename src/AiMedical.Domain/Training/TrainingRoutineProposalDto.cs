using AiMedical.Domain.Clinical;

namespace AiMedical.Domain.Training;

/// <summary>
/// Verbatim <c>specs/02</c> Section 3.1 structured <c>ResponseSchema</c> contract for a diary-grounded, medically constrained Personal Trainer routine proposal (ADR-009 &amp; ADR-010).
/// </summary>
/// <param name="RoutineId">Canonical UUIDv7 identifier mapped to <c>training_routines.routine_id</c>.</param>
/// <param name="GoalId">Canonical UUIDv7 identifier mapped to <c>training_routines.goal_id</c>.</param>
/// <param name="Title">Localized routine title.</param>
/// <param name="BasedOnDiaryThroughUtc">Deterministic UTC watermark matching the in-turn <see cref="ITrainerPatientScope.GetTrainingDiaryAnalysisAsync"/> call.</param>
/// <param name="AnalyzedSessionCount">Number of logged workout sessions analyzed through <paramref name="BasedOnDiaryThroughUtc"/> (<c>&gt;= 0</c>).</param>
/// <param name="ExertionalRedFlagStopTriggered">True on chest pain, syncope, acute tear/pop, or radicular deficit; forces empty <paramref name="WorkoutDays"/>.</param>
/// <param name="ExertionalRedFlagEscalationMessage">Localized urgent stop-exertion and medical evaluation directive when <paramref name="ExertionalRedFlagStopTriggered"/> is <see langword="true"/>.</param>
/// <param name="AppliedMedicalConstraintNotes">Localized injury, chronic-condition, medication/lab, or youth <c>&lt; 18y</c> accommodations applied to this routine.</param>
/// <param name="WorkoutDays">Prescribed training days (must be empty whenever <paramref name="ExertionalRedFlagStopTriggered"/> is <see langword="true"/>).</param>
/// <param name="CalculationProvenanceIds">Bound <c>TrainingAnalyticsCalculator</c> provenance identifiers.</param>
/// <param name="EvidenceCitations">Bound sports-medicine / consensus <see cref="EvidenceCitationDto"/> entries.</param>
/// <param name="UserLanguageTag">Target BCP-47 user language tag for ADR-005 same-language mirroring.</param>
public sealed record TrainingRoutineProposalDto(
    Guid RoutineId,
    Guid GoalId,
    string Title,
    DateTimeOffset BasedOnDiaryThroughUtc,
    int AnalyzedSessionCount,
    bool ExertionalRedFlagStopTriggered,
    string? ExertionalRedFlagEscalationMessage,
    IReadOnlyList<string> AppliedMedicalConstraintNotes,
    IReadOnlyList<PrescribedWorkoutDayDto> WorkoutDays,
    IReadOnlyList<string> CalculationProvenanceIds,
    IReadOnlyList<EvidenceCitationDto> EvidenceCitations,
    string UserLanguageTag);
