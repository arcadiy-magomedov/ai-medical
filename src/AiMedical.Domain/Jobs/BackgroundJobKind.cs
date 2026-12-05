namespace AiMedical.Domain.Jobs;

/// <summary>
/// Identifies the durable asynchronous workload category persisted in <c>medical.db.background_jobs</c> (<c>SPEC-11</c> Part C).
/// </summary>
public enum BackgroundJobKind
{
    /// <summary>
    /// Multi-stage clinical or specialty persona consultation.
    /// </summary>
    ClinicalConsultation = 0,

    /// <summary>
    /// Personal Trainer coaching and routine prescription turn.
    /// </summary>
    TrainerCoaching = 1,

    /// <summary>
    /// Hybrid born-digital + Vision-LLM document and prose ingestion.
    /// </summary>
    DocumentMultimodalIngest = 2,

    /// <summary>
    /// Asynchronous recomputation of the <c>Steward 2.0</c> clinical state passport.
    /// </summary>
    StewardRebuild = 3,
}
