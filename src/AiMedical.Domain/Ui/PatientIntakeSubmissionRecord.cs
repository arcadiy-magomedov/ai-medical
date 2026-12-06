using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Immutable persisted patient intake submission record with canonical <c>intake-&lt;uuid&gt;</c> ledger provenance (<c>SPEC-13</c> Section 5.3, <c>F7</c>).
/// </summary>
/// <param name="SubmissionId">Canonical UUIDv7 submission identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="UiSessionId">Optional originating <c>ui_sessions.ui_session_id</c>.</param>
/// <param name="SourceChannel">Winning channel (<c>mini_app_form</c> or <c>chat_fallback</c>).</param>
/// <param name="Payload">Parsed validated payload.</param>
/// <param name="ValidatedAnswersJson">Canonical JSON stored in SQLCipher.</param>
/// <param name="SubmittedAtUtc">UTC submission timestamp.</param>
public sealed record PatientIntakeSubmissionRecord(
    Guid SubmissionId,
    Guid PatientId,
    Guid? UiSessionId,
    IntakeSubmissionSourceChannel SourceChannel,
    ValidatedIntakePayloadDto Payload,
    string ValidatedAnswersJson,
    DateTimeOffset SubmittedAtUtc)
{
    /// <summary>
    /// Canonical provenance prefix accepted by <c>ClinicalEntailmentGate</c> strictly for <c>PatientObservation</c> claims.
    /// </summary>
    public const string ProvenancePrefix = "intake-";

    /// <summary>
    /// Gets the canonical <c>intake-&lt;uuid&gt;</c> provenance identifier.
    /// </summary>
    public string ProvenanceId => FormatProvenanceId(SubmissionId);

    /// <summary>
    /// Formats the canonical <c>intake-&lt;uuid&gt;</c> provenance identifier for a submission UUID.
    /// </summary>
    /// <param name="submissionId">Submission UUIDv7.</param>
    /// <returns>Canonical <c>intake-&lt;uuid&gt;</c> string.</returns>
    public static string FormatProvenanceId(Guid submissionId) =>
        $"{ProvenancePrefix}{UuidV7.FormatCanonical(submissionId)}";

    /// <summary>
    /// Checks whether a provenance identifier uses the <c>intake-&lt;uuid&gt;</c> namespace and extracts its UUID.
    /// </summary>
    /// <param name="candidateId">Candidate provenance ID.</param>
    /// <param name="submissionId">Parsed submission UUID when valid.</param>
    /// <returns><see langword="true"/> when <paramref name="candidateId"/> is a well-formed <c>intake-&lt;uuid&gt;</c> token.</returns>
    public static bool TryParseProvenanceId(string? candidateId, out Guid submissionId)
    {
        submissionId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(candidateId)
            || !candidateId.StartsWith(ProvenancePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        return Guid.TryParseExact(candidateId.AsSpan(ProvenancePrefix.Length), "D", out submissionId)
            && submissionId != Guid.Empty;
    }
}
