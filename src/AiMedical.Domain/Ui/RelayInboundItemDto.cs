using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Single inbound control (<c>kind = "open"</c>) or interaction (<c>kind = "event"</c>) item delivered from the relay to <c>Bot.Host</c> (<c>SPEC-13</c> Section 7.2, <c>F8</c>, <c>F20</c>).
/// </summary>
/// <param name="RelaySeq">Monotonic per-epoch global relay sequence (<c>&gt;= 1</c>).</param>
/// <param name="Kind">Envelope kind (<c>open</c> or <c>event</c>).</param>
/// <param name="MailboxId">Target opaque mailbox identifier.</param>
/// <param name="OpenFrame">Encrypted <see cref="OpenFrameDto"/> when <paramref name="Kind"/> is <c>open</c>.</param>
/// <param name="EventFrame">Encrypted <see cref="EventFrameDto"/> when <paramref name="Kind"/> is <c>event</c>.</param>
public sealed record RelayInboundItemDto(
    [property: JsonPropertyName("relaySeq")] long RelaySeq,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("mailboxId")] string MailboxId,
    [property: JsonPropertyName("openFrame")] OpenFrameDto? OpenFrame = null,
    [property: JsonPropertyName("eventFrame")] EventFrameDto? EventFrame = null);
