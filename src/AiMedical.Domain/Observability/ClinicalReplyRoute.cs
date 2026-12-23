namespace AiMedical.Domain.Observability;

/// <summary>Fixed, non-identifying response categories for latency measurements.</summary>
public enum ClinicalReplyRoute
{
    /// <summary>Routine dialogue.</summary>
    Dialogue,
    /// <summary>Continuation of an existing conversation.</summary>
    FollowUp,
    /// <summary>Direct retrieval from the verified patient record.</summary>
    LabLookup,
    /// <summary>Clinical management reasoning.</summary>
    ClinicalReview,
    /// <summary>Explicit live literature question.</summary>
    Research,
    /// <summary>Emergency escalation.</summary>
    Emergency,
    /// <summary>Safe fallback after failed verification.</summary>
    Fallback,
    /// <summary>Local greeting or acknowledgement.</summary>
    Social,
}
