using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Phase 2 surface release or opaque authorization rejection written by <c>Bot.Host</c> to <c>PUT /v1/mailboxes/{mailboxId}/surface/{launchNonceB64}</c>.
/// </summary>
/// <param name="Authorized">True when Telegram <c>initData</c>, binding, and revocation checks succeeded.</param>
/// <param name="SurfaceFrame">Encrypted <see cref="SurfaceFrameDto"/> when <paramref name="Authorized"/> is <see langword="true"/>; <see langword="null"/> on <c>403</c> rejection.</param>
public sealed record RelaySurfacePublishRequestDto(
    [property: JsonPropertyName("authorized")] bool Authorized,
    [property: JsonPropertyName("surfaceFrame")] SurfaceFrameDto? SurfaceFrame = null);
