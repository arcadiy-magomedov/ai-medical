using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.Domain.Ui;

namespace AiMedical.Bot.Host.MiniApp;

/// <summary>
/// Implements the <c>E2EE-UI-v2</c> Two-Phase domain-separated <c>HKDF-SHA256</c> key schedule,
/// <c>AES-256-GCM</c> wire frames (<see cref="OpenFrameDto"/>, <see cref="SurfaceFrameDto"/>, <see cref="EventFrameDto"/>),
/// and pinned-bot Telegram <c>initData</c> <c>HMAC-SHA256</c> verification (<c>SPEC-13</c> Section 2.1, <c>F2</c>, <c>F15</c>, <c>F18</c>, <c>F19</c>).
/// </summary>
internal static class E2eeMiniAppCryptoCodec
{
    private const int MailboxIdByteLength = 16;
    private const int BootKeyByteLength = 32;
    private const int LaunchNonceByteLength = 16;
    private const int AesGcmNonceByteLength = 12;
    private const int AesGcmTagByteLength = 16;
    private const string RelayCapInfo = "aimed-ui-v2:relay-cap";
    private const string C2sKeyInfo = "aimed-ui-v2:c2s-aead";
    private const string S2cKeyInfoPrefix = "aimed-ui-v2:s2c-aead|";
    private const string LocalQueueKeyInfo = "aimed-ui-v2:local-queue";

    private static readonly TimeSpan _maxClockSkew = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan _maxInitDataAge = TimeSpan.FromHours(4);

    /// <summary>
    /// Mints a fresh 128-bit CSPRNG base64url <c>mailbox_id</c> (<c>22</c> chars).
    /// </summary>
    public static string MintMailboxId()
    {
        Span<byte> bytes = stackalloc byte[MailboxIdByteLength];
        RandomNumberGenerator.Fill(bytes);
        return Base64Url.EncodeToString(bytes);
    }

    /// <summary>
    /// Mints a fresh 256-bit CSPRNG base64url <c>K_boot</c> seed (<c>43</c> chars).
    /// </summary>
    public static string MintBootKeyB64()
    {
        Span<byte> bytes = stackalloc byte[BootKeyByteLength];
        try
        {
            RandomNumberGenerator.Fill(bytes);
            return Base64Url.EncodeToString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>
    /// Mints a fresh 128-bit CSPRNG base64url per-launch nonce (<c>22</c> chars).
    /// </summary>
    public static string MintLaunchNonceB64()
    {
        Span<byte> bytes = stackalloc byte[LaunchNonceByteLength];
        RandomNumberGenerator.Fill(bytes);
        return Base64Url.EncodeToString(bytes);
    }

    /// <summary>
    /// Derives the base64url <c>T_client</c> relay capability token (<c>X-Client-Cap</c>).
    /// </summary>
    public static string DeriveClientCapabilityTokenB64(string mailboxId, string bootKeyB64)
    {
        byte[] cap = DeriveSubkey(bootKeyB64, mailboxId, RelayCapInfo);
        try
        {
            return Base64Url.EncodeToString(cap);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cap);
        }
    }

    /// <summary>
    /// Derives the 64-character lowercase SHA-256 hex digest of <c>T_client</c> stored on the untrusted relay.
    /// </summary>
    public static string DeriveClientCapabilitySha256Hex(string mailboxId, string bootKeyB64)
    {
        byte[] cap = DeriveSubkey(bootKeyB64, mailboxId, RelayCapInfo);
        try
        {
            return Convert.ToHexStringLower(SHA256.HashData(cap));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cap);
        }
    }

    /// <summary>
    /// Derives the browser-only local queue key (<c>aimed-ui-v2:local-queue</c>) for cross-language test vector verification.
    /// </summary>
    public static byte[] DeriveLocalQueueKey(string mailboxId, string bootKeyB64) =>
        DeriveSubkey(bootKeyB64, mailboxId, LocalQueueKeyInfo);

    /// <summary>
    /// Encrypts a Phase 1 <see cref="OpenFrameDto"/> under <c>K_c2s</c>.
    /// </summary>
    public static OpenFrameDto EncryptOpenFrame(
        string mailboxId,
        string bootKeyB64,
        string launchNonceB64,
        OpenFramePlaintextDto plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ValidateNonceLength(launchNonceB64, LaunchNonceByteLength, nameof(launchNonceB64));
        byte[] key = DeriveSubkey(bootKeyB64, mailboxId, C2sKeyInfo);
        try
        {
            string aad = OpenFrameDto.BuildAad(mailboxId, launchNonceB64);
            (string nonceB64, string cipherB64) = SealJson(key, aad, plaintext);
            return new OpenFrameDto(launchNonceB64, nonceB64, cipherB64);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Decrypts and authenticates a Phase 1 <see cref="OpenFrameDto"/> under <c>K_c2s</c>.
    /// </summary>
    public static OpenFramePlaintextDto DecryptOpenFrame(
        string mailboxId,
        string bootKeyB64,
        OpenFrameDto frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ValidateNonceLength(frame.LaunchNonceB64, LaunchNonceByteLength, nameof(frame));
        byte[] key = DeriveSubkey(bootKeyB64, mailboxId, C2sKeyInfo);
        try
        {
            string aad = OpenFrameDto.BuildAad(mailboxId, frame.LaunchNonceB64);
            return OpenJson<OpenFramePlaintextDto>(key, frame.NonceB64, frame.CiphertextB64, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Encrypts a Phase 2 <see cref="SurfaceFrameDto"/> under per-launch <c>K_s2c(K_boot, launchNonceB64)</c>.
    /// </summary>
    public static SurfaceFrameDto EncryptSurfaceFrame(
        string mailboxId,
        string bootKeyB64,
        string launchNonceB64,
        int surfaceRev,
        UiSurfaceEnvelopeDto envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentOutOfRangeException.ThrowIfLessThan(surfaceRev, 1);
        ValidateNonceLength(launchNonceB64, LaunchNonceByteLength, nameof(launchNonceB64));
        byte[] key = DeriveSubkey(bootKeyB64, mailboxId, S2cKeyInfoPrefix + launchNonceB64);
        try
        {
            string aad = SurfaceFrameDto.BuildAad(mailboxId, launchNonceB64, surfaceRev);
            (string nonceB64, string cipherB64) = SealJson(key, aad, envelope);
            return new SurfaceFrameDto(surfaceRev, nonceB64, cipherB64);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Decrypts and authenticates a Phase 2 <see cref="SurfaceFrameDto"/> under per-launch <c>K_s2c</c>.
    /// </summary>
    public static UiSurfaceEnvelopeDto DecryptSurfaceFrame(
        string mailboxId,
        string bootKeyB64,
        string launchNonceB64,
        SurfaceFrameDto frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.SurfaceRev < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(frame), "SurfaceRev must be >= 1.");
        }

        ValidateNonceLength(launchNonceB64, LaunchNonceByteLength, nameof(launchNonceB64));
        byte[] key = DeriveSubkey(bootKeyB64, mailboxId, S2cKeyInfoPrefix + launchNonceB64);
        try
        {
            string aad = SurfaceFrameDto.BuildAad(mailboxId, launchNonceB64, frame.SurfaceRev);
            return OpenJson<UiSurfaceEnvelopeDto>(key, frame.NonceB64, frame.CiphertextB64, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Encrypts a Phase 3 <see cref="EventFrameDto"/> (<c>seq &gt;= 1</c>) under <c>K_c2s</c>.
    /// </summary>
    public static EventFrameDto EncryptEventFrame(
        string mailboxId,
        string bootKeyB64,
        int seq,
        EventFramePlaintextDto plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentOutOfRangeException.ThrowIfLessThan(seq, 1);
        byte[] key = DeriveSubkey(bootKeyB64, mailboxId, C2sKeyInfo);
        try
        {
            string aad = EventFrameDto.BuildAad(mailboxId, seq);
            (string nonceB64, string cipherB64) = SealJson(key, aad, plaintext);
            return new EventFrameDto(seq, nonceB64, cipherB64);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Decrypts and authenticates a Phase 3 <see cref="EventFrameDto"/> under <c>K_c2s</c>.
    /// </summary>
    public static EventFramePlaintextDto DecryptEventFrame(
        string mailboxId,
        string bootKeyB64,
        EventFrameDto frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Seq < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(frame), "Seq must be >= 1.");
        }

        byte[] key = DeriveSubkey(bootKeyB64, mailboxId, C2sKeyInfo);
        try
        {
            string aad = EventFrameDto.BuildAad(mailboxId, frame.Seq);
            return OpenJson<EventFramePlaintextDto>(key, frame.NonceB64, frame.CiphertextB64, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Verifies Telegram WebApp <c>initData</c> <c>HMAC-SHA256</c> using the pinned bot token and enforces the
    /// <c>SPEC-13</c> Section 2.1 timestamp predicate (<c>t_auth &lt;= t_now + 60s &amp;&amp; t_now &lt;= t_exp &amp;&amp; t_now - t_auth &lt;= 4h</c>).
    /// </summary>
    public static TelegramInitDataVerificationResult VerifyTelegramInitData(
        string? rawInitData,
        string pinnedBotToken,
        DateTimeOffset nowUtc,
        DateTimeOffset sessionExpiresAtUtc)
    {
        if (string.IsNullOrWhiteSpace(rawInitData) || string.IsNullOrWhiteSpace(pinnedBotToken))
        {
            return new TelegramInitDataVerificationResult(false, 0L, default, "missing_init_data_or_token");
        }

        if (nowUtc > sessionExpiresAtUtc)
        {
            return new TelegramInitDataVerificationResult(false, 0L, default, "session_expired");
        }

        if (!TryParseInitDataPairs(rawInitData, out SortedDictionary<string, string> fields, out byte[]? receivedHash))
        {
            return new TelegramInitDataVerificationResult(false, 0L, default, "malformed_init_data");
        }

        if (!VerifyWebAppHmac(fields, pinnedBotToken, receivedHash!))
        {
            return new TelegramInitDataVerificationResult(false, 0L, default, "invalid_hmac_signature");
        }

        return ValidateInitDataClaims(fields, nowUtc);
    }

    private static TelegramInitDataVerificationResult ValidateInitDataClaims(
        SortedDictionary<string, string> fields,
        DateTimeOffset nowUtc)
    {
        if (!fields.TryGetValue("auth_date", out string? rawAuthDate)
            || !long.TryParse(rawAuthDate, NumberStyles.Integer, CultureInfo.InvariantCulture, out long authUnix)
            || authUnix <= 0)
        {
            return new TelegramInitDataVerificationResult(false, 0L, default, "missing_or_invalid_auth_date");
        }

        DateTimeOffset authUtc = DateTimeOffset.FromUnixTimeSeconds(authUnix);
        if (authUtc > nowUtc + _maxClockSkew)
        {
            return new TelegramInitDataVerificationResult(false, 0L, authUtc, "auth_date_in_future");
        }

        if (nowUtc - authUtc > _maxInitDataAge)
        {
            return new TelegramInitDataVerificationResult(false, 0L, authUtc, "auth_date_stale");
        }

        if (!fields.TryGetValue("user", out string? userJson) || !TryExtractTelegramUserId(userJson, out long userId))
        {
            return new TelegramInitDataVerificationResult(false, 0L, authUtc, "missing_or_invalid_user");
        }

        return new TelegramInitDataVerificationResult(true, userId, authUtc);
    }

    private static bool TryParseInitDataPairs(
        string rawInitData,
        out SortedDictionary<string, string> fields,
        out byte[]? receivedHash)
    {
        fields = new SortedDictionary<string, string>(StringComparer.Ordinal);
        receivedHash = null;

        foreach (string segment in rawInitData.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = segment.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                return false;
            }

            string key = Uri.UnescapeDataString(segment[..eq]);
            string value = Uri.UnescapeDataString(segment[(eq + 1)..]);
            if (string.Equals(key, "hash", StringComparison.Ordinal))
            {
                if (receivedHash is not null || value.Length != 64 || !TryDecodeHex(value, out receivedHash))
                {
                    return false;
                }

                continue;
            }

            if (!fields.TryAdd(key, value))
            {
                return false;
            }
        }

        return receivedHash is { Length: 32 } && fields.Count > 0;
    }

    private static bool VerifyWebAppHmac(
        SortedDictionary<string, string> fields,
        string pinnedBotToken,
        byte[] receivedHash)
    {
        string dataCheckString = string.Join('\n', fields.Select(static kv => $"{kv.Key}={kv.Value}"));
        byte[] secretKey = HMACSHA256.HashData("WebAppData"u8, Encoding.UTF8.GetBytes(pinnedBotToken.Trim()));
        try
        {
            byte[] computed = HMACSHA256.HashData(secretKey, Encoding.UTF8.GetBytes(dataCheckString));
            return CryptographicOperations.FixedTimeEquals(computed, receivedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretKey);
        }
    }

    private static bool TryExtractTelegramUserId(string userJson, out long userId)
    {
        userId = 0L;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(userJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("id", out JsonElement idEl)
                && idEl.TryGetInt64(out userId)
                && userId > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryDecodeHex(string hex, out byte[]? bytes)
    {
        try
        {
            bytes = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            bytes = null;
            return false;
        }
    }

    private static byte[] DeriveSubkey(string bootKeyB64, string mailboxId, string info)
    {
        byte[] ikm = DecodeExactBase64Url(bootKeyB64, BootKeyByteLength, nameof(bootKeyB64));
        byte[] salt = DecodeExactBase64Url(mailboxId, MailboxIdByteLength, nameof(mailboxId));
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, Encoding.UTF8.GetBytes(info));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ikm);
        }
    }

    private static (string NonceB64, string CiphertextB64) SealJson<TPayload>(
        ReadOnlySpan<byte> key,
        string aadText,
        TPayload payload)
    {
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(payload);
        byte[] nonce = new byte[AesGcmNonceByteLength];
        RandomNumberGenerator.Fill(nonce);
        byte[] combined = new byte[plaintext.Length + AesGcmTagByteLength];
        byte[] aad = Encoding.UTF8.GetBytes(aadText);

        try
        {
            using var aes = new AesGcm(key, AesGcmTagByteLength);
            aes.Encrypt(
                nonce,
                plaintext,
                combined.AsSpan(0, plaintext.Length),
                combined.AsSpan(plaintext.Length, AesGcmTagByteLength),
                aad);
            return (Base64Url.EncodeToString(nonce), Base64Url.EncodeToString(combined));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static TPayload OpenJson<TPayload>(
        ReadOnlySpan<byte> key,
        string nonceB64,
        string ciphertextB64,
        string aadText)
    {
        byte[] nonce = DecodeExactBase64Url(nonceB64, AesGcmNonceByteLength, nameof(nonceB64));
        byte[] combined = Base64Url.DecodeFromChars(ciphertextB64);
        if (combined.Length < AesGcmTagByteLength)
        {
            throw new CryptographicException("Ciphertext frame is shorter than the AES-256-GCM authentication tag.");
        }

        int cipherLen = combined.Length - AesGcmTagByteLength;
        byte[] plaintext = new byte[cipherLen];
        byte[] aad = Encoding.UTF8.GetBytes(aadText);

        try
        {
            using var aes = new AesGcm(key, AesGcmTagByteLength);
            aes.Decrypt(
                nonce,
                combined.AsSpan(0, cipherLen),
                combined.AsSpan(cipherLen, AesGcmTagByteLength),
                plaintext,
                aad);
            return JsonSerializer.Deserialize<TPayload>(plaintext)
                ?? throw new CryptographicException("Decrypted frame JSON evaluated to null.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static void ValidateNonceLength(string b64Url, int expectedBytes, string paramName) =>
        _ = DecodeExactBase64Url(b64Url, expectedBytes, paramName);

    private static byte[] DecodeExactBase64Url(string b64Url, int expectedBytes, string paramName)
    {
        if (string.IsNullOrWhiteSpace(b64Url))
        {
            throw new ArgumentException("Expected non-empty base64url value.", paramName);
        }

        byte[] decoded = Base64Url.DecodeFromChars(b64Url.Trim());
        if (decoded.Length != expectedBytes)
        {
            CryptographicOperations.ZeroMemory(decoded);
            throw new ArgumentException($"Expected {expectedBytes}-byte base64url value.", paramName);
        }

        return decoded;
    }
}
