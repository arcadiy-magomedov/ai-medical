using System.Globalization;
using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Phase 3 client-to-host interaction frame carrying a contiguous sequence number (<c>seq &gt;= 1</c>) (<c>SPEC-13</c> Section 2.1, <c>F9</c>, <c>F19</c>).
/// </summary>
/// <param name="Seq">Monotonic 1-based per-session event sequence number.</param>
/// <param name="NonceB64">Base64url-encoded 96-bit AES-256-GCM nonce (<c>16</c> chars).</param>
/// <param name="CiphertextB64">Base64url-encoded AES-256-GCM ciphertext + 128-bit authentication tag.</param>
public sealed record EventFrameDto(
    [property: JsonPropertyName("seq")] int Seq,
    [property: JsonPropertyName("nonceB64")] string NonceB64,
    [property: JsonPropertyName("ciphertextB64")] string CiphertextB64)
{
    /// <summary>
    /// Constructs the canonical UTF-8 AEAD Additional Authenticated Data string binding <paramref name="mailboxId"/> and <paramref name="seq"/>.
    /// </summary>
    /// <param name="mailboxId">Opaque mailbox identifier.</param>
    /// <param name="seq">Cleartext 1-based sequence header.</param>
    /// <returns>Canonical <c>AAD</c> string (<c>"aimed-ui-v2|c2s|{mailboxId}|{seq}"</c>).</returns>
    public static string BuildAad(string mailboxId, int seq) =>
        string.Create(CultureInfo.InvariantCulture, $"aimed-ui-v2|c2s|{mailboxId}|{seq}");
}
