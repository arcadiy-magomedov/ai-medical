namespace AiMedical.Domain.Training;

/// <summary>
/// Active or historical orthopedic injury and movement restriction projected into <see cref="ReadOnlyMedicalTrainingProfileDto"/>.
/// </summary>
/// <param name="ConstraintId">Canonical UUIDv7 constraint identifier.</param>
/// <param name="ConditionLabel">De-identified clinical/orthopedic condition description (for example, <c>Active right subscapularis &amp; pectoralis strain</c>).</param>
/// <param name="Acuity">Injury acuity level.</param>
/// <param name="AffectedStructures">Anatomical structures involved (for example, <c>subscapularis</c>, <c>pectoralis_major</c>).</param>
/// <param name="ContraindicatedVectorsUnmodified">Biomechanical loading vectors blocked unless safely substituted or modified.</param>
public sealed record OrthopedicConstraintDto(
    Guid ConstraintId,
    string ConditionLabel,
    InjuryAcuity Acuity,
    IReadOnlyList<string> AffectedStructures,
    IReadOnlyList<string> ContraindicatedVectorsUnmodified);
