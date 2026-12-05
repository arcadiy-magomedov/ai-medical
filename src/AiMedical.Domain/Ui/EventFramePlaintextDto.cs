using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Decrypted inner payload of an <see cref="EventFrameDto"/>.
/// </summary>
/// <param name="EventKind">Closed interaction kind (<c>form_submitted</c>, <c>workout_set_updated</c>, <c>workout_pain_flagged</c>, <c>table_confirmed</c>, <c>table_discarded</c>, <c>checklist_toggled</c>).</param>
/// <param name="Delta">Structured event payload JSON object.</param>
/// <param name="RawTelegramInitData">Verbatim URL-encoded <c>Telegram.WebApp.initData</c> string.</param>
public sealed record EventFramePlaintextDto(
    [property: JsonPropertyName("eventKind")] string EventKind,
    [property: JsonPropertyName("delta")] JsonElement Delta,
    [property: JsonPropertyName("rawTelegramInitData")] string RawTelegramInitData);
