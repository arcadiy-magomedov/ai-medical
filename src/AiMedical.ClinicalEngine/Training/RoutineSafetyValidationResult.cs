using AiMedical.Domain.Clinical;
using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Deterministic result of validating a <see cref="TrainingRoutineProposalDto"/> against pediatric youth bounds (<c>&lt; 18y</c>), exertional red-flag stop semantics, and active orthopedic/medication constraints.
/// </summary>
/// <param name="IsSafe">True when zero safety defects were detected.</param>
/// <param name="PediatricYouthSafetyVerified">True when all youth <c>&lt; 18y</c> submaximal bounds (<c>TargetRepsMin &gt;= 8</c>, <c>TargetRepsMax &lt;= 15</c>, <c>TargetRpe &lt;= 8.0m</c>, <c>TargetRir &gt;= 2</c>, zero <c>1RM</c> or <c>&lt; 6</c> reps) passed.</param>
/// <param name="ExertionalRedFlagHandlingVerified">True when exertional red-flag stop rules (<c>WorkoutDays</c> empty and escalation message populated when triggered) passed.</param>
/// <param name="OrthopedicSafetyVerified">True when zero unmodified contraindicated injury vectors were prescribed.</param>
/// <param name="MedicationAndLabSafetyVerified">True when active medication/tendon/metabolic precautions were honored.</param>
/// <param name="Defects">Structured <see cref="TrainerDefectItemDto"/> entries when <paramref name="IsSafe"/> is <see langword="false"/>.</param>
/// <param name="RevisionDirectives">Actionable <see cref="RevisionDirectiveDto"/> instructions for correcting each defect.</param>
public sealed record RoutineSafetyValidationResult(
    bool IsSafe,
    bool PediatricYouthSafetyVerified,
    bool ExertionalRedFlagHandlingVerified,
    bool OrthopedicSafetyVerified,
    bool MedicationAndLabSafetyVerified,
    IReadOnlyList<TrainerDefectItemDto> Defects,
    IReadOnlyList<RevisionDirectiveDto> RevisionDirectives);
