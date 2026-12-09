namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Structured result returned by <c>present_intake_form</c>.
/// </summary>
/// <param name="Status">Outcome status (<c>awaiting_submission</c>, <c>submitted</c>, <c>rejected_invalid_template_id</c>, <c>rejected_max_one_per_turn</c>).</param>
/// <param name="ErrorCode">Optional deterministic rejection error code.</param>
/// <param name="TemplateIds">Accepted catalog template identifiers.</param>
/// <param name="FieldCount">Number of expanded catalog form fields.</param>
/// <param name="IncludesBodyMap">Whether the anatomical body-map selector was included.</param>
/// <param name="SubmissionProvenanceId">Canonical <c>intake-&lt;uuid&gt;</c> provenance ID when resolved synchronously.</param>
public sealed record PresentIntakeFormToolResultDto(
    string Status,
    string? ErrorCode,
    IReadOnlyList<string> TemplateIds,
    int FieldCount,
    bool IncludesBodyMap,
    string? SubmissionProvenanceId);
