using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Immutable clinical identity established by an authenticated host. Transport routing stays in the host.
/// </summary>
public sealed record PatientExecutionScope
{
    /// <summary>
    /// Creates a clinical scope for an authorized patient without requiring a messaging account.
    /// </summary>
    /// <param name="userId">Verified tenant identifier.</param>
    /// <param name="patientId">Verified patient identifier.</param>
    /// <param name="relationship">Patient's household relationship.</param>
    /// <param name="dateOfBirth">Patient's verified (or temporary placeholder) calendar date of birth.</param>
    /// <param name="sexAtBirth">Patient's biological sex recorded at birth.</param>
    /// <param name="detectedTurnLanguage">Per-turn BCP-47 user language tag for ADR-005 same-language mirroring.</param>
    /// <param name="isDemographicsConfirmed">Whether <paramref name="dateOfBirth"/> and <paramref name="sexAtBirth"/> have been confirmed.</param>
    public PatientExecutionScope(
        Guid userId,
        Guid patientId,
        PatientRelationship relationship,
        DateOnly dateOfBirth,
        SexAtBirth sexAtBirth,
        string detectedTurnLanguage,
        bool isDemographicsConfirmed = true)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("UserId must not be empty.", nameof(userId));
        }

        if (patientId == Guid.Empty)
        {
            throw new ArgumentException("PatientId must not be empty.", nameof(patientId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(detectedTurnLanguage);

        UserId = userId;
        PatientId = patientId;
        Relationship = relationship;
        DateOfBirth = dateOfBirth;
        SexAtBirth = sexAtBirth;
        DetectedTurnLanguage = detectedTurnLanguage.Trim();
        IsDemographicsConfirmed = isDemographicsConfirmed;
    }

    /// <summary>
    /// Gets the verified tenant UUIDv7 identifier.
    /// </summary>
    public Guid UserId { get; }

    /// <summary>
    /// Gets the verified patient UUIDv7 identifier.
    /// </summary>
    public Guid PatientId { get; }

    /// <summary>
    /// Gets the patient's household relationship.
    /// </summary>
    public PatientRelationship Relationship { get; }

    /// <summary>
    /// Gets the patient's verified calendar date of birth.
    /// </summary>
    public DateOnly DateOfBirth { get; }

    /// <summary>
    /// Gets the patient's biological sex recorded at birth.
    /// </summary>
    public SexAtBirth SexAtBirth { get; }

    /// <summary>
    /// Gets the detected BCP-47 language tag for the active user turn.
    /// </summary>
    public string DetectedTurnLanguage { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="DateOfBirth"/> and <see cref="SexAtBirth"/> have been confirmed.
    /// </summary>
    public bool IsDemographicsConfirmed { get; }

    /// <summary>
    /// Computes the patient's <see cref="ExactClinicalAge"/> on a specific specimen or measurement date.
    /// </summary>
    /// <param name="observationDate">The specimen collection or measurement date.</param>
    /// <returns>The exact chronological age and pediatric/adult mode on <paramref name="observationDate"/>.</returns>
    public ExactClinicalAge ResolveAgeAt(DateOnly observationDate) =>
        !IsDemographicsConfirmed && observationDate < DateOfBirth
            ? new ExactClinicalAge(30, 0, 0, 10957, PediatricStratum.Adult)
            : ExactClinicalAge.FromBirthDate(DateOfBirth, observationDate);
}
