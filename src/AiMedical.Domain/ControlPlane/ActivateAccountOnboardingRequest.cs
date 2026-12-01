namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Request contract for activating an onboarded account and binding its General clinical topic route (<c>MessageThreadId == 0</c>) to the newly created <c>Self</c> patient.
/// </summary>
/// <param name="UserId">Provisioned account UUIDv7 identifier.</param>
/// <param name="SelfPatientId">Newly created <c>Self</c> patient UUIDv7 identifier in <c>medical.db.patients</c>.</param>
/// <param name="GeneralRouteId">UUIDv7 route identifier for <c>(TelegramChatId, MessageThreadId = 0, TopicPurpose.Clinical)</c>.</param>
/// <param name="TelegramChatId">Bound positive private Telegram chat ID.</param>
/// <param name="PreferredLanguageTag">Confirmed BCP-47 user language tag.</param>
/// <param name="ActivatedAtUtc">UTC activation timestamp.</param>
public sealed record ActivateAccountOnboardingRequest(
    Guid UserId,
    Guid SelfPatientId,
    Guid GeneralRouteId,
    long TelegramChatId,
    string PreferredLanguageTag,
    DateTimeOffset ActivatedAtUtc);
