namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents a longitudinal symptom episode stored in <c>medical.db.symptom_episodes</c>.
/// </summary>
/// <param name="EpisodeId">Canonical UUIDv7 symptom episode identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="SymptomCanonicalEn">Canonical English symptom descriptor.</param>
/// <param name="SymptomRawText">User's verbatim localized symptom description.</param>
/// <param name="BodySystem">Primary organ or physiological body system.</param>
/// <param name="SeverityOneToTen">Optional patient-reported severity score (<c>1..10</c>).</param>
/// <param name="OnsetAtUtc">UTC symptom onset timestamp.</param>
/// <param name="ResolvedAtUtc">UTC resolution timestamp, or <see langword="null"/> if ongoing.</param>
/// <param name="RedFlagScreened">Indicates whether acute red-flag screening was completed.</param>
/// <param name="ContextTags">Normalized clinical/trigger tags (for example, <c>exertional</c>, <c>postprandial</c>).</param>
/// <param name="LinkedRegimenId">Optional linked medication/supplement regimen UUIDv7 identifier.</param>
/// <param name="Notes">Optional additional clinical context notes.</param>
/// <param name="RecordedAtUtc">UTC persistence timestamp.</param>
public sealed record SymptomEpisodeRecord(
    Guid EpisodeId,
    Guid PatientId,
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
