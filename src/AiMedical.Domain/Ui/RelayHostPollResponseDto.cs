using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Outbound long-poll response returned by <c>GET /v1/host/events</c> (<c>SPEC-13</c> Section 7.2).
/// </summary>
/// <param name="RelayEpoch">Current 128-bit relay epoch identifier.</param>
/// <param name="Items">Ordered batch of unacknowledged inbound items.</param>
public sealed record RelayHostPollResponseDto(
    [property: JsonPropertyName("relayEpoch")] string RelayEpoch,
    [property: JsonPropertyName("items")] IReadOnlyList<RelayInboundItemDto> Items);
