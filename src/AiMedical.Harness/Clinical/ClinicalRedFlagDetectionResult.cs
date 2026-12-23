using AiMedical.Harness.Localization;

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
    IReadOnlyList<string> TriggeringProvenanceIds)
{
    /// <summary>Previously delivered alerts not resolved by a later comparable normal result.</summary>
    public IReadOnlyList<Guid> PreviouslyFlaggedIds { get; init; } = [];

    /// <summary>Active critical values not previously flagged in this conversation.</summary>
    public IEnumerable<Guid> NewCriticalIds => TriggeringObservationIds.Except(PreviouslyFlaggedIds);

    /// <summary>Historical alerts followed by a strictly newer, comparable normal measurement.</summary>
    public IReadOnlyList<Guid> SupersededCriticalIds { get; init; } = [];

    internal ClinicalRedFlagDetectionResult WithHistory(ClinicalConversationState? previous) =>
        previous is null || previous.OpenCriticalLabIds.Count == 0
            ? this
            : this with { PreviouslyFlaggedIds = [.. previous.OpenCriticalLabIds.Except(SupersededCriticalIds)] };

    internal string RequiredBanner(string locale) =>
        HasPanicLabThreshold && !HasAcuteSymptomRedFlag && !NewCriticalIds.Any()
            ? SafetyDisclaimers.GetOngoingCriticalLabReminder(locale)
            : SafetyDisclaimers.GetEmergencyClinicalBanner(locale, TriggerCodes);
}
