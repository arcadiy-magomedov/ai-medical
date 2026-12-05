using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Compact client-only URL <c>#p=</c> fragment envelope unpacked locally inside the static Mini App (<c>SPEC-13</c> Section 2).
/// </summary>
/// <param name="Version">Wire schema version (<c>1</c>).</param>
/// <param name="UiSessionId">Canonical <c>ui_sessions.ui_session_id</c> UUIDv7.</param>
/// <param name="SessionNonce">Per-session 128-bit CSPRNG base64url anti-forgery token.</param>
/// <param name="Envelope">Projected localized surface envelope.</param>
public sealed record MiniAppFragmentPayloadDto(
    [property: JsonPropertyName("v")] int Version,
    [property: JsonPropertyName("sid")] Guid UiSessionId,
    [property: JsonPropertyName("nonce")] string SessionNonce,
    [property: JsonPropertyName("env")] UiSurfaceEnvelopeDto Envelope);
