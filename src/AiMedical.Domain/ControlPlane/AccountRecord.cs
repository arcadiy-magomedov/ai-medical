using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents a provisioned household user account row in <c>control.db.accounts</c> (zero clinical PHI).
/// </summary>
/// <param name="UserId">Canonical UUIDv7 tenant identifier.</param>
/// <param name="DisplayName">Operator-assigned account display label (<c>1..120</c> characters).</param>
/// <param name="VaultKdfSalt">32-byte CSPRNG salt used with HKDF-SHA256 to derive per-user SQLCipher and blob AEAD keys.</param>
/// <param name="Status">Current account lifecycle status.</param>
/// <param name="PreferredLanguageTag">BCP-47 language tag (for example, <c>en</c>, <c>ru</c>, <c>cs</c>).</param>
/// <param name="CreatedAtUtc">UTC timestamp when the account was provisioned.</param>
/// <param name="ActivatedAtUtc">UTC timestamp when onboarding completed and status transitioned to <see cref="AccountStatus.Active"/>.</param>
/// <param name="UpdatedAtUtc">UTC timestamp of the latest account update.</param>
/// <param name="RevokedAtUtc">UTC timestamp when the account was revoked, or <see langword="null"/> if not revoked.</param>
/// <param name="RevocationReason">Optional non-PHI administrative revocation reason.</param>
public sealed record AccountRecord(
    Guid UserId,
    string DisplayName,
    ReadOnlyMemory<byte> VaultKdfSalt,
    AccountStatus Status,
    string PreferredLanguageTag,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ActivatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? RevokedAtUtc,
    string? RevocationReason)
{
    /// <summary>
    /// Required byte length of <see cref="VaultKdfSalt"/>.
    /// </summary>
    public const int RequiredSaltLengthBytes = 32;

    /// <summary>
    /// Validates that a KDF salt buffer has the required 32-byte length.
    /// </summary>
    /// <param name="vaultKdfSalt">The candidate KDF salt buffer.</param>
    public static void ValidateSalt(ReadOnlyMemory<byte> vaultKdfSalt)
    {
        if (vaultKdfSalt.Length != RequiredSaltLengthBytes)
        {
            throw new ArgumentException($"Vault KDF salt must be exactly {RequiredSaltLengthBytes} bytes.", nameof(vaultKdfSalt));
        }
    }
}
