using System.Buffers.Text;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AiMedical.Domain.Ui;

namespace AiMedical.Bot.Host.MiniApp;

/// <summary>
/// Compresses and encodes pure static <c>#p=&lt;base64url(deflate(json))&gt;</c> Mini App launch fragments (<c>&lt;= 4,096</c> chars)
/// and parses inbound <c>Message.WebAppData</c> payloads (<c>&lt;= 4,096</c> UTF-8 bytes) with zero network/relay dependencies (<c>SPEC-13</c>).
/// </summary>
internal static class MiniAppFragmentCodec
{
    /// <summary>Maximum total HTTPS launch URL length enforced before emitting <c>KeyboardButton.WithWebApp</c>.</summary>
    public const int MaxLaunchUrlLength = 4096;

    /// <summary>Maximum UTF-8 byte budget accepted from <c>Telegram.WebApp.sendData</c> (<c>Message.WebAppData</c>).</summary>
    public const int MaxWebAppDataUtf8Bytes = 4096;

    private const int SessionNonceByteLength = 16;
    private const int MaxDecompressedPayloadBytes = 131_072;

    private static readonly JsonSerializerOptions _compactJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Mints a fresh 128-bit CSPRNG base64url <c>session_nonce</c> (<c>22</c> chars).
    /// </summary>
    public static string MintSessionNonce()
    {
        Span<byte> bytes = stackalloc byte[SessionNonceByteLength];
        RandomNumberGenerator.Fill(bytes);
        return Base64Url.EncodeToString(bytes);
    }

    /// <summary>
    /// Packs <paramref name="payload"/> into <c>{publicBaseUrl}/#p=&lt;base64url(deflate-raw(json))&gt;</c>,
    /// returning <see langword="false"/> if the resulting URL exceeds <see cref="MaxLaunchUrlLength"/> so the host can fall back cleanly.
    /// </summary>
    public static bool TryBuildLaunchUrl(
        string? publicBaseUrl,
        MiniAppFragmentPayloadDto payload,
        out string? launchUrl)
    {
        ArgumentNullException.ThrowIfNull(payload);
        launchUrl = null;

        if (string.IsNullOrWhiteSpace(publicBaseUrl))
        {
            return false;
        }

        string baseOrigin = publicBaseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(baseOrigin, UriKind.Absolute, out Uri? parsed)
            || !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        byte[] utf8Json = JsonSerializer.SerializeToUtf8Bytes(payload, _compactJsonOptions);
        byte[] deflated = CompressRawDeflate(utf8Json);
        string encoded = Base64Url.EncodeToString(deflated);
        string candidate = $"{baseOrigin}/#p={encoded}";

        if (candidate.Length > MaxLaunchUrlLength)
        {
            return false;
        }

        launchUrl = candidate;
        return true;
    }

    /// <summary>
    /// Decodes a <c>#p=</c> fragment token or full launch URL back into a <see cref="MiniAppFragmentPayloadDto"/>.
    /// </summary>
    public static MiniAppFragmentPayloadDto DecodeLaunchFragment(string fragmentOrLaunchUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fragmentOrLaunchUrl);
        string token = ExtractPayloadToken(fragmentOrLaunchUrl);
        byte[] compressed = Base64Url.DecodeFromChars(token);
        byte[] utf8Json = DecompressBoundedRawDeflate(compressed);
        return JsonSerializer.Deserialize<MiniAppFragmentPayloadDto>(utf8Json, _compactJsonOptions)
            ?? throw new FormatException("Decoded Mini App fragment JSON evaluated to null.");
    }

    /// <summary>
    /// Validates and parses an untrusted <c>Message.WebAppData.Data</c> JSON string (<c>&lt;= 4,096</c> UTF-8 bytes).
    /// </summary>
    public static bool TryParseWebAppDataJson(
        string? rawWebAppDataJson,
        out MiniAppWebAppDataEnvelopeDto? envelope,
        out string? rejectReason)
    {
        envelope = null;
        if (string.IsNullOrWhiteSpace(rawWebAppDataJson))
        {
            rejectReason = "empty_web_app_data";
            return false;
        }

        int byteCount = Encoding.UTF8.GetByteCount(rawWebAppDataJson);
        if (byteCount > MaxWebAppDataUtf8Bytes)
        {
            rejectReason = "web_app_data_exceeds_4096_bytes";
            return false;
        }

        try
        {
            MiniAppWebAppDataEnvelopeDto? parsed = JsonSerializer.Deserialize<MiniAppWebAppDataEnvelopeDto>(rawWebAppDataJson);
            if (parsed is null
                || parsed.Version != 1
                || parsed.UiSessionId == Guid.Empty
                || string.IsNullOrWhiteSpace(parsed.SessionNonce)
                || string.IsNullOrWhiteSpace(parsed.Kind))
            {
                rejectReason = "invalid_web_app_data_envelope";
                return false;
            }

            envelope = parsed;
            rejectReason = null;
            return true;
        }
        catch (JsonException)
        {
            rejectReason = "malformed_web_app_data_json";
            return false;
        }
    }

    private static string ExtractPayloadToken(string raw)
    {
        string trimmed = raw.Trim();
        int hashIdx = trimmed.IndexOf('#', StringComparison.Ordinal);
        string fragment = hashIdx >= 0 ? trimmed[(hashIdx + 1)..] : trimmed;

        string? match = fragment
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(static part => part.StartsWith("p=", StringComparison.Ordinal));

        return match is not null ? Uri.UnescapeDataString(match[2..]) : fragment;
    }

    private static byte[] CompressRawDeflate(byte[] utf8Bytes)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            deflate.Write(utf8Bytes, 0, utf8Bytes.Length);
        }

        return output.ToArray();
    }

    private static byte[] DecompressBoundedRawDeflate(byte[] compressed)
    {
        using var input = new MemoryStream(compressed, writable: false);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        byte[] buffer = new byte[4096];

        while (true)
        {
            int read = deflate.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                break;
            }

            if (output.Length + read > MaxDecompressedPayloadBytes)
            {
                throw new InvalidOperationException("Decompressed Mini App fragment exceeded safety ceiling.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }
}
