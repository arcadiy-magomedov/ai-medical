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
/// <param name="IsDemographicsConfirmed">Indicates whether <paramref name="DateOfBirth"/> and <paramref name="SexAtBirth"/> have been confirmed via user input or verified clinical document extraction (<see langword="false"/> for instant onboarding placeholders).</param>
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
    DateTimeOffset UpdatedAtUtc,
    bool IsDemographicsConfirmed = true)
{
    /// <summary>
    /// Neutral adult placeholder birth date used when a primary <see cref="PatientRelationship.Self"/> profile is provisioned
    /// instantly on <c>/start &lt;token&gt;</c> before date of birth is extracted from a PDF or supplied in conversation (ADR-012).
    /// </summary>
    public static readonly DateOnly UnconfirmedPlaceholderDateOfBirth = new(1990, 1, 1);

    /// <summary>
    /// Creates an instantly provisioned primary <see cref="PatientRelationship.Self"/> profile with unconfirmed demographics
    /// (<see cref="IsDemographicsConfirmed"/> = <see langword="false"/>) ready for conversational or PDF-driven demographic population.
    /// </summary>
    /// <param name="patientId">Canonical UUIDv7 patient identifier.</param>
    /// <param name="displayName">Display name from the provisioned account.</param>
    /// <param name="nowUtc">UTC creation timestamp.</param>
    /// <param name="defaultSexAtBirth">Temporary default biological sex until confirmed.</param>
    /// <param name="placeholderDateOfBirth">Optional placeholder birth date (defaults to <see cref="UnconfirmedPlaceholderDateOfBirth"/>).</param>
    /// <returns>An unconfirmed <see cref="PatientProfile"/> for <see cref="PatientRelationship.Self"/>.</returns>
    public static PatientProfile CreateUnconfirmedSelf(
        Guid patientId,
        string displayName,
        DateTimeOffset nowUtc,
        SexAtBirth defaultSexAtBirth = SexAtBirth.Male,
        DateOnly? placeholderDateOfBirth = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        string trimmed = displayName.Trim();
        return new PatientProfile(
            PatientId: patientId,
            Relationship: PatientRelationship.Self,
            DisplayName: trimmed,
            LegalFullName: trimmed,
            VerifiedNameAliases: [],
            SexAtBirth: defaultSexAtBirth,
            DateOfBirth: placeholderDateOfBirth ?? UnconfirmedPlaceholderDateOfBirth,
            GestationalAgeAtBirthWeeks: null,
            KnownAllergies: [],
            ChronicConditions: [],
            IsArchived: false,
            CreatedAtUtc: nowUtc,
            UpdatedAtUtc: nowUtc,
            IsDemographicsConfirmed: false);
    }

    /// <summary>
    /// Computes the patient's exact chronological age on <paramref name="observationDate"/>.
    /// </summary>
    /// <param name="observationDate">The target evaluation or specimen collection date.</param>
    /// <returns>The deterministic <see cref="ExactClinicalAge"/>.</returns>
    public ExactClinicalAge GetAgeAt(DateOnly observationDate)
    {
        if (!IsDemographicsConfirmed && observationDate < DateOfBirth)
        {
            return new ExactClinicalAge(30, 0, 0, 10957, PediatricStratum.Adult);
        }

        return ExactClinicalAge.FromBirthDate(DateOfBirth, observationDate);
    }

    /// <summary>
    /// Computes the patient's current chronological age using the injected <see cref="TimeProvider"/>.
    /// </summary>
    /// <param name="timeProvider">The deterministic clock source.</param>
    /// <returns>The current <see cref="ExactClinicalAge"/>.</returns>
    public ExactClinicalAge GetCurrentAge(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        DateOnly todayUtc = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        return GetAgeAt(todayUtc);
    }
}
