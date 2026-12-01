using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using AiMedical.Domain.ControlPlane;

namespace AiMedical.Storage.Security;

/// <summary>
/// Generates 256-bit CSPRNG URL-safe Base64 onboarding tokens (<c>43</c> characters), computes 32-byte SHA-256 digests,
/// and performs constant-time digest comparisons via <see cref="CryptographicOperations.FixedTimeEquals"/> (ADR-002 &amp; ADR-007).
/// </summary>
public static class InviteTokenGenerator
{
    /// <summary>
    /// Raw CSPRNG entropy size in bytes (256 bits).
    /// </summary>
    public const int EntropyLengthBytes = 32;

    /// <summary>
    /// Exact unpadded URL-safe Base64 character length for 32 bytes of entropy.
    /// </summary>
    public const int EncodedTokenLength = 43;

    /// <summary>
    /// Maximum payload character length permitted by Telegram Bot API <c>?start=&lt;payload&gt;</c> deep links.
    /// </summary>
    public const int MaxTelegramStartPayloadLength = 64;

    /// <summary>
    /// Generates a fresh 32-byte CSPRNG invite token encoded as a 43-character URL-safe Base64 string and its 32-byte SHA-256 digest.
    /// </summary>
    /// <returns>The generated <see cref="GeneratedInviteToken"/> pair.</returns>
    public static GeneratedInviteToken Generate()
    {
        Span<byte> entropy = stackalloc byte[EntropyLengthBytes];
        RandomNumberGenerator.Fill(entropy);
        string token = Base64Url.EncodeToString(entropy);
        CryptographicOperations.ZeroMemory(entropy);

        ReadOnlyMemory<byte> digest = ComputeSha256Digest(token);
        return new GeneratedInviteToken(token, digest);
    }

    /// <summary>
    /// Computes the 32-byte SHA-256 digest over the canonical UTF-8 bytes of a candidate token.
    /// </summary>
    /// <param name="candidateToken">Candidate <c>/start &lt;token&gt;</c> string.</param>
    /// <returns>A 32-byte SHA-256 digest.</returns>
    public static ReadOnlyMemory<byte> ComputeSha256Digest(string candidateToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateToken);
        byte[] utf8Bytes = Encoding.UTF8.GetBytes(candidateToken.Trim());
        byte[] digest = SHA256.HashData(utf8Bytes);
        CryptographicOperations.ZeroMemory(utf8Bytes);
        return digest;
    }

    /// <summary>
    /// Determines whether <paramref name="candidateToken"/> matches the 43-character URL-safe Base64 token grammar (<c>[A-Za-z0-9_-]{43}</c>).
    /// </summary>
    /// <param name="candidateToken">Candidate token string.</param>
    /// <returns><see langword="true"/> when syntactically valid; otherwise, <see langword="false"/>.</returns>
    public static bool IsWellFormedToken(string? candidateToken)
    {
        if (candidateToken is null || candidateToken.Length != EncodedTokenLength || candidateToken.Length > MaxTelegramStartPayloadLength)
        {
            return false;
        }

        for (int i = 0; i < candidateToken.Length; i++)
        {
            char ch = candidateToken[i];
            bool valid = char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Verifies a plaintext candidate token against a persisted 32-byte SHA-256 digest in constant time without early exit.
    /// </summary>
    /// <param name="candidateToken">Candidate plaintext token from <c>/start &lt;token&gt;</c>.</param>
    /// <param name="expectedSha256Digest">Expected 32-byte SHA-256 digest from <c>control.db</c>.</param>
    /// <returns><see langword="true"/> when the token is well-formed and its SHA-256 digest matches in constant time; otherwise, <see langword="false"/>.</returns>
    public static bool VerifyTokenConstantTime(string? candidateToken, ReadOnlyMemory<byte> expectedSha256Digest) =>
        VerifyTokenConstantTime(candidateToken, expectedSha256Digest.Span);

    /// <summary>
    /// Verifies a plaintext candidate token against a persisted 32-byte SHA-256 digest in constant time without early exit.
    /// </summary>
    /// <param name="candidateToken">Candidate plaintext token from <c>/start &lt;token&gt;</c>.</param>
    /// <param name="expectedSha256Digest">Expected 32-byte SHA-256 digest span from <c>control.db</c>.</param>
    /// <returns><see langword="true"/> when the token is well-formed and its SHA-256 digest matches in constant time; otherwise, <see langword="false"/>.</returns>
    public static bool VerifyTokenConstantTime(string? candidateToken, ReadOnlySpan<byte> expectedSha256Digest)
    {
        Span<byte> computed = stackalloc byte[OnboardingInviteRecord.Sha256DigestLengthBytes];
        Span<byte> fallbackExpected = stackalloc byte[OnboardingInviteRecord.Sha256DigestLengthBytes];

        byte[] candidateBytes = Encoding.UTF8.GetBytes(candidateToken?.Trim() ?? string.Empty);
        SHA256.HashData(candidateBytes, computed);
        CryptographicOperations.ZeroMemory(candidateBytes);

        bool validExpectedLength = expectedSha256Digest.Length == OnboardingInviteRecord.Sha256DigestLengthBytes;
        ReadOnlySpan<byte> targetSpan = validExpectedLength ? expectedSha256Digest : fallbackExpected;

        bool digestEqual = CryptographicOperations.FixedTimeEquals(computed, targetSpan);
        bool syntaxValid = IsWellFormedToken(candidateToken?.Trim());
        CryptographicOperations.ZeroMemory(computed);

        return validExpectedLength && syntaxValid && digestEqual;
    }

    /// <summary>
    /// Compares two 32-byte SHA-256 digests in constant time via <see cref="CryptographicOperations.FixedTimeEquals"/>.
    /// </summary>
    /// <param name="candidateSha256">Candidate 32-byte SHA-256 digest.</param>
    /// <param name="storedSha256">Stored 32-byte SHA-256 digest.</param>
    /// <returns><see langword="true"/> when both buffers are 32 bytes and equal; otherwise, <see langword="false"/>.</returns>
    public static bool VerifyDigestConstantTime(ReadOnlyMemory<byte> candidateSha256, ReadOnlyMemory<byte> storedSha256) =>
        VerifyDigestConstantTime(candidateSha256.Span, storedSha256.Span);

    /// <summary>
    /// Compares two 32-byte SHA-256 digests in constant time via <see cref="CryptographicOperations.FixedTimeEquals"/>.
    /// </summary>
    /// <param name="candidateSha256">Candidate 32-byte SHA-256 digest span.</param>
    /// <param name="storedSha256">Stored 32-byte SHA-256 digest span.</param>
    /// <returns><see langword="true"/> when both spans are 32 bytes and equal; otherwise, <see langword="false"/>.</returns>
    public static bool VerifyDigestConstantTime(ReadOnlySpan<byte> candidateSha256, ReadOnlySpan<byte> storedSha256)
    {
        if (candidateSha256.Length != OnboardingInviteRecord.Sha256DigestLengthBytes
            || storedSha256.Length != OnboardingInviteRecord.Sha256DigestLengthBytes)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(candidateSha256, storedSha256);
    }

    /// <summary>
    /// Builds a Telegram <c>https://t.me/&lt;bot&gt;?start=&lt;token&gt;</c> onboarding deep link.
    /// </summary>
    /// <param name="botUsername">Telegram bot username (with or without leading <c>@</c>).</param>
    /// <param name="plaintextToken">43-character URL-safe Base64 token.</param>
    /// <returns>Formatted <c>https://t.me/...</c> deep link URI string.</returns>
    public static string BuildTelegramDeepLink(string botUsername, string plaintextToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(botUsername);
        string normalizedBot = botUsername.Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(normalizedBot))
        {
            throw new ArgumentException("Bot username must contain non-whitespace characters after '@'.", nameof(botUsername));
        }

        if (!IsWellFormedToken(plaintextToken))
        {
            throw new ArgumentException($"Invite token must be a {EncodedTokenLength}-character URL-safe Base64 token.", nameof(plaintextToken));
        }

        return $"https://t.me/{normalizedBot}?start={plaintextToken}";
    }
}
