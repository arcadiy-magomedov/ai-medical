namespace AiMedical.Domain.Jobs;

/// <summary>
/// Identifies the durable asynchronous workload category persisted in <c>medical.db.background_jobs</c> (<c>SPEC-11</c> Part C).
/// </summary>
public enum BackgroundJobKind
{
    /// <summary>
    /// Clinical consultation turn.
    /// </summary>
    ClinicalConsultation = 0,

    /// <summary>
    /// Hybrid born-digital + Vision-LLM document and prose ingestion.
    /// </summary>
    DocumentMultimodalIngest = 2,

    /// <summary>
    /// Asynchronous recomputation of the <c>Steward 2.0</c> clinical state passport.
    /// </summary>
    StewardRebuild = 3,
}
