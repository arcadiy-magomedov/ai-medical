using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Training;

/// <summary>
/// Immutable server-resolved Personal Trainer execution scope bound exclusively inside <c>AiMedical.Bot.Host</c>
/// for dedicated <c>topic_purpose = 'personal_trainer'</c> Forum Topics (<c>MessageThreadId &gt; 0</c>, including for <c>Self</c>).
/// </summary>
public sealed record TrainerExecutionScope
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TrainerExecutionScope"/> record and enforces <c>MessageThreadId &gt; 0</c> isolation invariants.
    /// </summary>
    /// <param name="userId">Verified tenant UUIDv7 identifier.</param>
    /// <param name="patientId">Verified patient UUIDv7 identifier.</param>
    /// <param name="relationship">Patient's household relationship.</param>
    /// <param name="telegramChatId">Allowlisted positive private Telegram chat ID.</param>
    /// <param name="messageThreadId">Dedicated Forum Topic thread ID (must be strictly <c>&gt; 0</c>, even for <c>Self</c>).</param>
    /// <param name="dateOfBirth">Patient's verified (or temporary placeholder) calendar date of birth.</param>
    /// <param name="sexAtBirth">Patient's biological sex recorded at birth.</param>
    /// <param name="detectedTurnLanguage">Per-turn BCP-47 user language tag for ADR-005 same-language mirroring.</param>
    /// <param name="isDemographicsConfirmed">Whether <paramref name="dateOfBirth"/> and <paramref name="sexAtBirth"/> have been confirmed.</param>
    public TrainerExecutionScope(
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
        TopicPatientRouteRecord.ValidateThreadAssignment(messageThreadId, TopicPurpose.PersonalTrainer, relationship);

        UserId = userId;
        PatientId = patientId;
        Relationship = relationship;
        TelegramChatId = telegramChatId;
        MessageThreadId = messageThreadId;
        TopicPurpose = TopicPurpose.PersonalTrainer;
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
    /// Gets the dedicated Forum Topic thread ID (strictly <c>&gt; 0</c>).
    /// </summary>
    public int MessageThreadId { get; }

    /// <summary>
    /// Gets the fixed capability purpose (<see cref="TopicPurpose.PersonalTrainer"/>).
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
    /// Computes the patient's <see cref="ExactClinicalAge"/> on a specific evaluation date.
    /// </summary>
    /// <param name="evaluationDate">The evaluation date.</param>
    /// <returns>The exact chronological age and pediatric/adult mode.</returns>
    public ExactClinicalAge ResolveAgeAt(DateOnly evaluationDate) =>
        !IsDemographicsConfirmed && evaluationDate < DateOfBirth
            ? new ExactClinicalAge(30, 0, 0, 10957, PediatricStratum.Adult)
            : ExactClinicalAge.FromBirthDate(DateOfBirth, evaluationDate);
}
