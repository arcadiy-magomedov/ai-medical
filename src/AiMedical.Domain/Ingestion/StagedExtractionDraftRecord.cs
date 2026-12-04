namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Staged multimodal extraction draft persisted in <c>medical.db.extractions</c> awaiting HITL confirmation or committed (<c>SPEC-10</c> Section 2.3).
/// </summary>
/// <param name="ExtractionId">Canonical UUIDv7 extraction identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="SourceDocumentId">Optional source document UUIDv7 identifier.</param>
/// <param name="SourceKind">Extractor provenance (<c>rules:table@v2</c>, <c>vlm:page@v2</c>, <c>llm:prose@v2</c>).</param>
/// <param name="Status">Lifecycle status (<c>awaiting_user_confirmation</c>, <c>committed</c>, <c>discarded</c>).</param>
/// <param name="RequiresHitlConfirmation">Whether Vision-LLM digits or <c>needs_input</c> rows require user confirmation.</param>
/// <param name="TableReadings">Extracted structured readings.</param>
/// <param name="ProseFacts">Extracted narrative facts.</param>
/// <param name="CreatedAtUtc">Creation UTC timestamp.</param>
public sealed record StagedExtractionDraftRecord(
    Guid ExtractionId,
    Guid PatientId,
    Guid? SourceDocumentId,
    string SourceKind,
    string Status,
    bool RequiresHitlConfirmation,
    IReadOnlyList<TableExtractedReadingDraft> TableReadings,
    IReadOnlyList<ProseExtractedFactDraft> ProseFacts,
    DateTimeOffset CreatedAtUtc);
