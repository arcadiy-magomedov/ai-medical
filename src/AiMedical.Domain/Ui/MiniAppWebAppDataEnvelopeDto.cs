using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Inbound payload returned via <c>Telegram.WebApp.sendData(json)</c> and delivered on <c>Message.WebAppData</c> (<c>&lt;= 4,096</c> bytes; <c>SPEC-13</c> Section 2).
/// </summary>
/// <param name="Version">Wire schema version (<c>1</c>).</param>
/// <param name="UiSessionId">Bound <c>ui_sessions.ui_session_id</c> UUIDv7.</param>
/// <param name="SessionNonce">Per-session CSPRNG base64url anti-forgery token echoed back for verification.</param>
/// <param name="Kind">Closed submission kind (<c>form_submitted</c>, <c>workout_session_completed</c>, <c>workout_progress_saved</c>, <c>workout_pain_flagged</c>, <c>editable_table_confirmed</c>, <c>editable_table_discarded</c>, <c>checklist_completed</c>).</param>
/// <param name="Payload">Structured submission payload JSON object.</param>
public sealed record MiniAppWebAppDataEnvelopeDto(
    [property: JsonPropertyName("v")] int Version,
    [property: JsonPropertyName("sid")] Guid UiSessionId,
    [property: JsonPropertyName("nonce")] string SessionNonce,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("payload")] JsonElement Payload);
