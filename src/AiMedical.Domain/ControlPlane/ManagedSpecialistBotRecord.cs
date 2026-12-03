using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents a Telegram Managed Bot registered under the coordinator bot for a specific local <see cref="SpecialistPersonaKind"/>.
/// Bot tokens are never stored in SQLite; the host retrieves them on demand via <c>getManagedBotToken</c>.
/// </summary>
/// <param name="BotRecordId">Canonical UUIDv7 record identifier.</param>
/// <param name="UserId">Owning tenant account UUIDv7 identifier.</param>
/// <param name="OwnerTelegramUserId">Positive Telegram user ID of the owning account.</param>
/// <param name="ManagedBotUserId">Positive Telegram user ID of the managed specialist bot.</param>
/// <param name="BotUsername">Managed bot username without leading <c>@</c>.</param>
/// <param name="BotDisplayName">Display name of the managed bot.</param>
/// <param name="PersonaKind">Assigned local specialist persona.</param>
/// <param name="IsActive">True when the managed bot is active and polled by the host.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
/// <param name="UpdatedAtUtc">UTC last-updated timestamp.</param>
public sealed record ManagedSpecialistBotRecord(
    Guid BotRecordId,
    Guid UserId,
    long OwnerTelegramUserId,
    long ManagedBotUserId,
    string BotUsername,
    string BotDisplayName,
    SpecialistPersonaKind PersonaKind,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);
