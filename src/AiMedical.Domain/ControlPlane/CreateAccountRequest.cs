namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Request contract for provisioning a new account and initial single-use onboarding invite in <c>control.db</c>.
/// </summary>
/// <param name="UserId">Canonical UUIDv7 tenant identifier.</param>
/// <param name="InviteId">Canonical UUIDv7 initial invite identifier.</param>
/// <param name="DisplayName">Operator-assigned account display label.</param>
/// <param name="VaultKdfSalt">32-byte CSPRNG HKDF salt.</param>
/// <param name="TokenSha256">32-byte SHA-256 digest of the initial onboarding token.</param>
/// <param name="TtlMinutes">Invite validity window in minutes (<c>5..1440</c>).</param>
/// <param name="PreferredLanguageTag">Initial BCP-47 language tag (defaults to <c>en</c>).</param>
/// <param name="CreatedAtUtc">UTC provisioning timestamp.</param>
public sealed record CreateAccountRequest(
    Guid UserId,
    Guid InviteId,
    string DisplayName,
    ReadOnlyMemory<byte> VaultKdfSalt,
    ReadOnlyMemory<byte> TokenSha256,
    int TtlMinutes,
    string PreferredLanguageTag,
    DateTimeOffset CreatedAtUtc);
