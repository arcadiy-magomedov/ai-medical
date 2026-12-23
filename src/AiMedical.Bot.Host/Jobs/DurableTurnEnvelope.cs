using AiMedical.Domain.Primitives;

namespace AiMedical.Bot.Host.Jobs;

/// <summary>
/// Immutable input envelope persisted across <c>control.db.inbound_update_inbox</c> and <c>medical.db.background_jobs</c> (<c>SPEC-11</c> H13).
/// </summary>
/// <param name="SourceUpdateId">Originating Telegram <c>update_id</c>.</param>
/// <param name="UserId">Owning account UUIDv7 identifier.</param>
/// <param name="PatientId">Target patient UUIDv7 identifier.</param>
/// <param name="SenderUserId">Initiating Telegram user ID.</param>
/// <param name="TelegramChatId">Private Telegram chat ID.</param>
/// <param name="MessageThreadId">Forum Topic thread ID.</param>
/// <param name="RouteId">Optional bound route UUIDv7 identifier.</param>
/// <param name="TopicPurpose">Bound <see cref="TopicPurpose"/>.</param>
/// <param name="ActivePersona">Active <see cref="SpecialistPersonaKind"/>.</param>
/// <param name="DetectedLocale">Detected BCP-47 turn locale.</param>
/// <param name="PromptText">User turn prompt text.</param>
/// <param name="ReceivedAtUtc">UTC acceptance timestamp.</param>
/// <param name="AttachedBlobId">Optional encrypted vault blob ID when replaying a multimodal image consultation.</param>
/// <param name="AttachedBlobSha256Hex">Optional SHA-256 hex digest of the sanitized attached image blob.</param>
/// <param name="AttachedBlobMimeType">Optional MIME type of the sanitized attached image blob.</param>
internal sealed record DurableTurnEnvelope(
    long SourceUpdateId,
    Guid UserId,
    Guid PatientId,
    long SenderUserId,
    long TelegramChatId,
    int MessageThreadId,
    Guid? RouteId,
    TopicPurpose TopicPurpose,
    SpecialistPersonaKind ActivePersona,
    string DetectedLocale,
    string PromptText,
    DateTimeOffset ReceivedAtUtc,
    Guid? AttachedBlobId = null,
    string? AttachedBlobSha256Hex = null,
    string? AttachedBlobMimeType = null)
{
    /// <summary>Verified uploads the question was waiting for, including when replayed after a restart.</summary>
    public IReadOnlyList<Guid> FocusDocumentIds { get; init; } = [];
}
