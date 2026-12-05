using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Decrypted inner payload of an <see cref="OpenFrameDto"/>.
/// </summary>
/// <param name="RawTelegramInitData">Verbatim URL-encoded <c>Telegram.WebApp.initData</c> string signed by Telegram.</param>
public sealed record OpenFramePlaintextDto(
    [property: JsonPropertyName("rawTelegramInitData")] string RawTelegramInitData);
