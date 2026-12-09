using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Projected surface payload encoded inside the static Mini App <c>#p=</c> URL fragment (<c>SPEC-13</c> Sections 2 &amp; 3).
/// </summary>
/// <param name="UiSessionId">Canonical <c>ui_sessions.ui_session_id</c>.</param>
/// <param name="HeaderBadge">Server-injected patient and persona banner.</param>
/// <param name="SurfaceSpec">Declarative surface specification.</param>
/// <param name="CurrentStateJson">Latest serialized session state JSON.</param>
/// <param name="Status">Current <see cref="UiSessionStatus"/>.</param>
public sealed record UiSurfaceEnvelopeDto(
    [property: JsonPropertyName("uiSessionId")] Guid UiSessionId,
    [property: JsonPropertyName("headerBadge")] PatientHeaderBadgeDto HeaderBadge,
    [property: JsonPropertyName("surfaceSpec")] UiSurfaceSpecDto SurfaceSpec,
    [property: JsonPropertyName("currentStateJson")] string CurrentStateJson,
    [property: JsonPropertyName("status")] UiSessionStatus Status);
