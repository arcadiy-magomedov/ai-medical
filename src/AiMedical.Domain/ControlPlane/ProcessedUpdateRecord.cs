namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents an idempotency watermark row in <c>control.db.processed_updates</c> deduplicating retried Telegram <c>update_id</c> deliveries.
/// </summary>
/// <param name="UpdateId">Telegram <c>update_id</c> identifier.</param>
/// <param name="TelegramChatId">Private Telegram chat ID associated with the update.</param>
/// <param name="ReceivedAtUtc">UTC timestamp when the update was recorded.</param>
public sealed record ProcessedUpdateRecord(
    long UpdateId,
    long TelegramChatId,
    DateTimeOffset ReceivedAtUtc);
