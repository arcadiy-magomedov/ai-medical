namespace AiMedical.Domain.Clinical;

/// <summary>
/// Tracks which primary clinical domains hold non-zero rows for the bound patient so flat query tools are data-gated (<c>SPEC-11</c> Part B.1).
/// </summary>
/// <param name="HasHealthIndicators">True when <c>v_active_observations</c> or <c>lab_observations</c>/<c>symptom_episodes</c> has rows.</param>
/// <param name="HasMedications">True when <c>medication_plans</c> or <c>medication_regimens</c> has rows.</param>
/// <param name="HasTimelineEvents">True when <c>clinical_timeline_events</c> has rows.</param>
/// <param name="HasClinicalDocuments">True when <c>clinical_documents</c> has rows.</param>
public sealed record ClinicalDataDomainAvailability(
    bool HasHealthIndicators,
    bool HasMedications,
    bool HasTimelineEvents,
    bool HasClinicalDocuments);
