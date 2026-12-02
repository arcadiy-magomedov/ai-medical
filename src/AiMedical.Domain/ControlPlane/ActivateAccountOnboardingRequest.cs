namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Request contract for activating an onboarded account and binding its initial clinical topic route (<c>MessageThreadId &gt; 0</c> for a dedicated Generalist Forum Topic, or <c>0</c> for legacy root threads) to the newly created <c>Self</c> patient.
/// </summary>
/// <param name="UserId">Provisioned account UUIDv7 identifier.</param>
/// <param name="SelfPatientId">Newly created <c>Self</c> patient UUIDv7 identifier in <c>medical.db.patients</c>.</param>
/// <param name="GeneralRouteId">UUIDv7 route identifier for <c>(TelegramChatId, ClinicalMessageThreadId, TopicPurpose.Clinical)</c>.</param>
/// <param name="TelegramChatId">Bound positive private Telegram chat ID.</param>
/// <param name="PreferredLanguageTag">Confirmed BCP-47 user language tag.</param>
/// <param name="ActivatedAtUtc">UTC activation timestamp.</param>
/// <param name="ClinicalMessageThreadId">Normalized Telegram thread ID for the primary <c>Self</c> Generalist clinical route (<c>&gt; 0</c> for a dedicated Forum Topic; defaults to <c>0</c> for backward compatibility).</param>
public sealed record ActivateAccountOnboardingRequest(
    Guid UserId,
    Guid SelfPatientId,
    Guid GeneralRouteId,
    long TelegramChatId,
    string PreferredLanguageTag,
    DateTimeOffset ActivatedAtUtc,
    int ClinicalMessageThreadId = 0);
