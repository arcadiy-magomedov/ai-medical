using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Phase 1 client-to-host control frame proving Telegram <c>initData</c> identity before any PHI ciphertext is disclosed (<c>SPEC-13</c> Section 2.1, <c>F2</c>, <c>F19</c>).
/// </summary>
/// <param name="LaunchNonceB64">Base64url-encoded 128-bit CSPRNG per-launch nonce (<c>22</c> chars).</param>
/// <param name="NonceB64">Base64url-encoded 96-bit AES-256-GCM nonce (<c>16</c> chars).</param>
/// <param name="CiphertextB64">Base64url-encoded AES-256-GCM ciphertext + 128-bit authentication tag.</param>
public sealed record OpenFrameDto(
    [property: JsonPropertyName("launchNonceB64")] string LaunchNonceB64,
    [property: JsonPropertyName("nonceB64")] string NonceB64,
    [property: JsonPropertyName("ciphertextB64")] string CiphertextB64)
{
    /// <summary>
    /// Constructs the canonical UTF-8 AEAD Additional Authenticated Data string binding <paramref name="mailboxId"/> and <paramref name="launchNonceB64"/>.
    /// </summary>
    /// <param name="mailboxId">Opaque mailbox identifier.</param>
    /// <param name="launchNonceB64">Cleartext per-launch nonce header.</param>
    /// <returns>Canonical <c>AAD</c> string (<c>"aimed-ui-v2|open|{mailboxId}|{launchNonceB64}"</c>).</returns>
    public static string BuildAad(string mailboxId, string launchNonceB64) =>
        $"aimed-ui-v2|open|{mailboxId}|{launchNonceB64}";
}
