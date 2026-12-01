namespace AiMedical.Domain.Clinical;

/// <summary>
/// Patient-pinned request contract for recording a symptom episode (contains zero <c>UserId</c>/<c>PatientId</c> fields).
/// </summary>
/// <param name="SymptomCanonicalEn">Canonical English symptom term.</param>
/// <param name="SymptomRawText">User's verbatim localized symptom text.</param>
/// <param name="BodySystem">Primary physiological body system.</param>
/// <param name="SeverityOneToTen">Optional severity score (<c>1..10</c>).</param>
/// <param name="OnsetAtUtc">UTC symptom onset timestamp.</param>
/// <param name="ResolvedAtUtc">Optional UTC resolution timestamp.</param>
/// <param name="RedFlagScreened">Indicates whether acute red-flag screening was completed.</param>
/// <param name="ContextTags">Normalized context tags.</param>
/// <param name="LinkedRegimenId">Optional linked regimen UUIDv7 within the same patient scope.</param>
/// <param name="Notes">Optional additional notes.</param>
/// <param name="RecordedAtUtc">UTC persistence timestamp supplied by <see cref="TimeProvider"/>.</param>
public sealed record RecordSymptomEpisodeRequestDto(
    string SymptomCanonicalEn,
    string SymptomRawText,
    SymptomBodySystem BodySystem,
    int? SeverityOneToTen,
    DateTimeOffset OnsetAtUtc,
    DateTimeOffset? ResolvedAtUtc,
    bool RedFlagScreened,
    IReadOnlyList<string> ContextTags,
    Guid? LinkedRegimenId,
    string? Notes,
    DateTimeOffset RecordedAtUtc);
