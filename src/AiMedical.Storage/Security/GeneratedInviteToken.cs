namespace AiMedical.Storage.Security;

/// <summary>
/// Represents a newly minted CSPRNG single-use onboarding token alongside its 32-byte SHA-256 digest.
/// Plaintext <see cref="PlaintextToken"/> is displayed once by <c>aimed</c> and never persisted in <c>control.db</c>.
/// </summary>
/// <param name="PlaintextToken">43-character URL-safe Base64 token (<c>&lt;= 64</c> Telegram deep-link payload limit).</param>
/// <param name="TokenSha256">32-byte SHA-256 digest stored in <c>control.db.onboarding_invites.token_sha256</c>.</param>
public sealed record GeneratedInviteToken(
    string PlaintextToken,
    ReadOnlyMemory<byte> TokenSha256);
