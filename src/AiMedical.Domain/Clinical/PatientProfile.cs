using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents a household patient profile stored in per-user <c>medical.db.patients</c>.
/// </summary>
/// <param name="PatientId">Canonical UUIDv7 patient identifier.</param>
/// <param name="Relationship">Household relationship (<see cref="PatientRelationship.Self"/>, <see cref="PatientRelationship.Child"/>, or <see cref="PatientRelationship.Dependant"/>).</param>
/// <param name="DisplayName">Short display name used in localized Telegram Topic headers (stripped before external LLM prompts).</param>
/// <param name="LegalFullName">Full legal name used solely for deterministic local PDF header matching (never sent to external LLMs).</param>
/// <param name="VerifiedNameAliases">Normalized alias tokens confirmed for deterministic PDF header matching.</param>
/// <param name="SexAtBirth">Biological sex recorded at birth (mandatory).</param>
/// <param name="DateOfBirth">Verified calendar date of birth (mandatory).</param>
/// <param name="GestationalAgeAtBirthWeeks">Optional gestational age at birth in weeks (<c>22.0m..44.0m</c>) for neonatal/infant interpretation.</param>
/// <param name="KnownAllergies">Documented drug, food, or environmental allergies.</param>
/// <param name="ChronicConditions">Documented chronic diagnoses or conditions.</param>
/// <param name="IsArchived">Indicates whether the patient profile is archived.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
/// <param name="UpdatedAtUtc">UTC last-updated timestamp.</param>
public sealed record PatientProfile(
    Guid PatientId,
    PatientRelationship Relationship,
    string DisplayName,
    string LegalFullName,
    IReadOnlyList<string> VerifiedNameAliases,
    SexAtBirth SexAtBirth,
    DateOnly DateOfBirth,
    decimal? GestationalAgeAtBirthWeeks,
    IReadOnlyList<string> KnownAllergies,
    IReadOnlyList<string> ChronicConditions,
    bool IsArchived,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    /// <summary>
    /// Computes the patient's exact chronological age on <paramref name="observationDate"/>.
    /// </summary>
    /// <param name="observationDate">The target evaluation or specimen collection date.</param>
    /// <returns>The deterministic <see cref="ExactClinicalAge"/>.</returns>
    public ExactClinicalAge GetAgeAt(DateOnly observationDate) =>
        ExactClinicalAge.FromBirthDate(DateOfBirth, observationDate);

    /// <summary>
    /// Computes the patient's current chronological age using the injected <see cref="TimeProvider"/>.
    /// </summary>
    /// <param name="timeProvider">The deterministic clock source.</param>
    /// <returns>The current <see cref="ExactClinicalAge"/>.</returns>
    public ExactClinicalAge GetCurrentAge(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ExactClinicalAge.FromBirthDate(DateOfBirth, timeProvider.GetUtcNow());
    }
}
