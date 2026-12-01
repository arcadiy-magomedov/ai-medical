namespace AiMedical.Domain.Training;

/// <summary>
/// Individual safety or metric defect detected by <c>PersonalTrainerStopGate</c> (<c>OnAgentStop</c>).
/// </summary>
/// <param name="DefectCode">Machine-readable defect code (for example, <c>MISSING_DIARY_OR_MEDICAL_PREREQUISITE</c>, <c>DIARY_METRIC_CONTRADICTION</c>, <c>UNMODIFIED_INJURED_STRUCTURE_LOAD</c>, <c>PEDIATRIC_MAX_LOAD_VIOLATION</c>).</param>
/// <param name="TargetReference">Exercise code or field path associated with the defect.</param>
/// <param name="Rationale">Diagnostic explanation.</param>
public sealed record TrainerDefectItemDto(
    string DefectCode,
    string TargetReference,
    string Rationale);
