using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Immutable server-resolved clinical tenant and patient execution scope bound exclusively inside <c>AiMedical.Bot.Host</c>
/// for <c>topic_purpose = 'clinical'</c> threads (dedicated Generalist Forum Topic <c>&gt; 0</c> or legacy <c>0</c> for <c>Self</c>; <c>&gt; 0</c> for dependants).
/// </summary>
public sealed record PatientExecutionScope
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PatientExecutionScope"/> record and validates clinical thread-isolation invariants.
    /// </summary>
    /// <param name="userId">Verified tenant UUIDv7 identifier from <c>control.db.telegram_bindings</c>.</param>
    /// <param name="patientId">Verified patient UUIDv7 identifier from <c>control.db.topic_patient_routes</c>.</param>
    /// <param name="relationship">Patient's household relationship (<c>Self</c> uses a dedicated Generalist topic <c>&gt; 0</c> or legacy <c>0</c>; dependants require <c>&gt; 0</c>).</param>
    /// <param name="telegramChatId">Allowlisted positive private Telegram chat ID.</param>
    /// <param name="messageThreadId">Normalized Telegram message thread ID.</param>
    /// <param name="dateOfBirth">Patient's verified (or temporary placeholder) calendar date of birth.</param>
    /// <param name="sexAtBirth">Patient's biological sex recorded at birth.</param>
    /// <param name="detectedTurnLanguage">Per-turn BCP-47 user language tag for ADR-005 same-language mirroring.</param>
    /// <param name="isDemographicsConfirmed">Whether <paramref name="dateOfBirth"/> and <paramref name="sexAtBirth"/> have been confirmed.</param>
    public PatientExecutionScope(
        Guid userId,
        Guid patientId,
        PatientRelationship relationship,
        long telegramChatId,
        int messageThreadId,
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

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(telegramChatId, 0);
        ArgumentException.ThrowIfNullOrWhiteSpace(detectedTurnLanguage);
        TopicPatientRouteRecord.ValidateThreadAssignment(messageThreadId, TopicPurpose.Clinical, relationship);

        UserId = userId;
        PatientId = patientId;
        Relationship = relationship;
        TelegramChatId = telegramChatId;
        MessageThreadId = messageThreadId;
        TopicPurpose = TopicPurpose.Clinical;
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
    /// Gets the allowlisted positive private Telegram chat ID.
    /// </summary>
    public long TelegramChatId { get; }

    /// <summary>
    /// Gets the normalized Telegram message thread ID (<c>&gt; 0</c> for dedicated Forum Topics; <c>0</c> for legacy <c>Self</c> routes).
    /// </summary>
    public int MessageThreadId { get; }

    /// <summary>
    /// Gets the fixed capability purpose (<see cref="TopicPurpose.Clinical"/>).
    /// </summary>
    public TopicPurpose TopicPurpose { get; }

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
