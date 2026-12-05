using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Zero-PHI mailbox provisioning payload sent by <c>Bot.Host</c> to <c>PUT /v1/mailboxes/{mailboxId}</c> (<c>SPEC-13</c> Section 2).
/// </summary>
/// <param name="ClientCapSha256">64-character lowercase SHA-256 hex digest of <c>T_client</c>.</param>
/// <param name="TtlSeconds">Mailbox time-to-live in seconds (<c>60..604800</c>).</param>
public sealed record RelayProvisionMailboxRequestDto(
    [property: JsonPropertyName("clientCapSha256")] string ClientCapSha256,
    [property: JsonPropertyName("ttlSeconds")] int TtlSeconds);
