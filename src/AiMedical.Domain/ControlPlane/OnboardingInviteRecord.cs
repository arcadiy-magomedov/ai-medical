namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents a single-use onboarding invite row in <c>control.db.onboarding_invites</c>, storing only the 32-byte SHA-256 token digest.
/// </summary>
/// <param name="InviteId">Canonical UUIDv7 invite identifier.</param>
/// <param name="UserId">Owning account UUIDv7 identifier.</param>
/// <param name="TokenSha256">32-byte SHA-256 digest of the single-use invite token (compared via <c>CryptographicOperations.FixedTimeEquals</c>).</param>
/// <param name="State">Current invite lifecycle state.</param>
/// <param name="RevocationReason">Optional revocation reason (for example, <c>revoked_leaked_in_group</c>).</param>
/// <param name="CreatedAtUtc">UTC timestamp when the invite was issued.</param>
/// <param name="ExpiresAtUtc">UTC expiration timestamp (<c>5..1440</c> minutes after <paramref name="CreatedAtUtc"/>).</param>
/// <param name="RedeemedAtUtc">UTC redemption timestamp when <paramref name="State"/> is <see cref="OnboardingInviteState.Redeemed"/>.</param>
/// <param name="RedeemedByTelegramUserId">Positive Telegram user ID that redeemed the invite, if redeemed.</param>
/// <param name="RedeemedTelegramChatId">Positive private Telegram chat ID bound during redemption, if redeemed.</param>
/// <param name="RevokedAtUtc">UTC timestamp when the invite was revoked, if revoked.</param>
public sealed record OnboardingInviteRecord(
    Guid InviteId,
    Guid UserId,
    ReadOnlyMemory<byte> TokenSha256,
    OnboardingInviteState State,
    string? RevocationReason,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? RedeemedAtUtc,
    long? RedeemedByTelegramUserId,
    long? RedeemedTelegramChatId,
    DateTimeOffset? RevokedAtUtc)
{
    /// <summary>
    /// Exact byte length required for <see cref="TokenSha256"/> (<c>SHA-256</c>).
    /// </summary>
    public const int Sha256DigestLengthBytes = 32;

    /// <summary>
    /// Minimum permitted invite time-to-live in minutes.
    /// </summary>
    public const int MinTtlMinutes = 5;

    /// <summary>
    /// Maximum permitted invite time-to-live in minutes (24 hours).
    /// </summary>
    public const int MaxTtlMinutes = 1440;

    /// <summary>
    /// Default invite time-to-live in minutes.
    /// </summary>
    public const int DefaultTtlMinutes = 30;

    /// <summary>
    /// Validates that a token SHA-256 digest is exactly 32 bytes.
    /// </summary>
    /// <param name="tokenSha256">The 32-byte SHA-256 digest buffer.</param>
    public static void ValidateTokenSha256(ReadOnlyMemory<byte> tokenSha256)
    {
        if (tokenSha256.Length != Sha256DigestLengthBytes)
        {
            throw new ArgumentException($"Invite TokenSha256 must be exactly {Sha256DigestLengthBytes} bytes.", nameof(tokenSha256));
        }
    }

    /// <summary>
    /// Validates that a requested invite TTL in minutes falls within <c>[5, 1440]</c>.
    /// </summary>
    /// <param name="ttlMinutes">The requested TTL in minutes.</param>
    public static void ValidateTtlMinutes(int ttlMinutes)
    {
        if (ttlMinutes is < MinTtlMinutes or > MaxTtlMinutes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ttlMinutes),
                ttlMinutes,
                $"Invite TTL must be between {MinTtlMinutes} and {MaxTtlMinutes} minutes.");
        }
    }
}
