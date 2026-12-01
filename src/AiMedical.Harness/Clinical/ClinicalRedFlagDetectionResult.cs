namespace AiMedical.Harness.Clinical;

/// <summary>
/// Deterministic acute clinical emergency and critical panic laboratory evaluation result.
/// </summary>
/// <param name="IsEmergencyTriggered">True when either an acute clinical symptom red flag or a critical panic lab threshold fired.</param>
/// <param name="HasAcuteSymptomRedFlag">True when an acute symptom red flag in the user's message requires immediate short-circuit escalation.</param>
/// <param name="HasPanicLabThreshold">True when one or more laboratory observations breached <c>ClinicalPanicThresholds</c>.</param>
/// <param name="TriggerCodes">Ordered machine-readable red-flag and panic trigger codes.</param>
/// <param name="TriggeringObservationIds">UUIDv7 identifiers of laboratory observations that breached panic bounds.</param>
/// <param name="TriggeringProvenanceIds">Deterministic <c>AiMedical.ClinicalEngine</c> provenance IDs for panic evaluations.</param>
public sealed record ClinicalRedFlagDetectionResult(
    bool IsEmergencyTriggered,
    bool HasAcuteSymptomRedFlag,
    bool HasPanicLabThreshold,
    IReadOnlyList<string> TriggerCodes,
    IReadOnlyList<Guid> TriggeringObservationIds,
    IReadOnlyList<string> TriggeringProvenanceIds);
