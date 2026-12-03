using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Request contract for inserting or updating a <see cref="ManagedSpecialistBotRecord"/> in <c>control.db</c>.
/// </summary>
/// <param name="BotRecordId">Canonical UUIDv7 record identifier.</param>
/// <param name="UserId">Owning tenant account UUIDv7 identifier.</param>
/// <param name="OwnerTelegramUserId">Positive Telegram user ID of the owning account.</param>
/// <param name="ManagedBotUserId">Positive Telegram user ID of the managed specialist bot.</param>
/// <param name="BotUsername">Managed bot username without leading <c>@</c>.</param>
/// <param name="BotDisplayName">Display name of the managed bot.</param>
/// <param name="PersonaKind">Assigned local specialist persona.</param>
/// <param name="TimestampUtc">UTC operation timestamp.</param>
public sealed record UpsertManagedSpecialistBotRequest(
    Guid BotRecordId,
    Guid UserId,
    long OwnerTelegramUserId,
    long ManagedBotUserId,
    string BotUsername,
    string BotDisplayName,
    SpecialistPersonaKind PersonaKind,
    DateTimeOffset TimestampUtc);
