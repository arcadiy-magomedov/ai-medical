using System.Globalization;
using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Phase 2 host-to-client encrypted surface frame bound to a specific <c>launchNonceB64</c> and <c>surfaceRev</c> (<c>SPEC-13</c> Section 2.1, <c>F15</c>, <c>F19</c>).
/// </summary>
/// <param name="SurfaceRev">Monotonic surface revision (<c>&gt;= 1</c>).</param>
/// <param name="NonceB64">Base64url-encoded 96-bit AES-256-GCM nonce (<c>16</c> chars).</param>
/// <param name="CiphertextB64">Base64url-encoded AES-256-GCM ciphertext + 128-bit authentication tag.</param>
public sealed record SurfaceFrameDto(
    [property: JsonPropertyName("surfaceRev")] int SurfaceRev,
    [property: JsonPropertyName("nonceB64")] string NonceB64,
    [property: JsonPropertyName("ciphertextB64")] string CiphertextB64)
{
    /// <summary>
    /// Constructs the canonical UTF-8 AEAD Additional Authenticated Data string binding <paramref name="mailboxId"/>, <paramref name="launchNonceB64"/>, and <paramref name="surfaceRev"/>.
    /// </summary>
    /// <param name="mailboxId">Opaque mailbox identifier.</param>
    /// <param name="launchNonceB64">Client per-launch nonce.</param>
    /// <param name="surfaceRev">Cleartext surface revision header (<c>&gt;= 1</c>).</param>
    /// <returns>Canonical <c>AAD</c> string (<c>"aimed-ui-v2|s2c|{mailboxId}|{launchNonceB64}|{surfaceRev}"</c>).</returns>
    public static string BuildAad(string mailboxId, string launchNonceB64, int surfaceRev) =>
        string.Create(CultureInfo.InvariantCulture, $"aimed-ui-v2|s2c|{mailboxId}|{launchNonceB64}|{surfaceRev}");
}
