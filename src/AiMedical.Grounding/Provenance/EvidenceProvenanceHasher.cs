using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AiMedical.Domain.Ports;

namespace AiMedical.Grounding.Provenance;

/// <summary>
/// Provides deterministic UTF-8 NFC text normalization, SHA-256 provenance hashing, cache-key derivation,
/// and content-addressed RFC 9562 UUIDv7 identifier generation for <see cref="AiMedical.Domain.Clinical.EvidenceChunk"/> records.
/// </summary>
public static class EvidenceProvenanceHasher
{
    private const long CanonicalReferenceEpochMilliseconds = 1_735_689_600_000L;

    /// <summary>
    /// Default target maximum length in characters for section-aligned verbatim excerpts.
    /// </summary>
    public const int DefaultMaxExcerptCharacters = 1200;

    /// <summary>
    /// Normalizes a verbatim biomedical text passage to UTF-8 Unicode Normalization Form C (NFC) with canonical whitespace.
    /// </summary>
    /// <param name="rawText">The raw passage extracted from an upstream biomedical response.</param>
    /// <returns>A trimmed, NFC-normalized string with collapsed internal whitespace runs.</returns>
    public static string NormalizeVerbatimText(string rawText)
    {
        ArgumentNullException.ThrowIfNull(rawText);

        string nfc = rawText.Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(nfc.Length);
        bool previousWasSpace = false;

        foreach (char character in nfc)
        {
            if (char.IsWhiteSpace(character))
            {
                if (builder.Length > 0 && !previousWasSpace)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }
            }
            else if (!char.IsControl(character))
            {
                builder.Append(character);
                previousWasSpace = false;
            }
        }

        if (builder.Length > 0 && builder[^1] == ' ')
        {
            builder.Length--;
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Computes the lowercase 64-character SHA-256 hex digest of an NFC-normalized UTF-8 string.
    /// </summary>
    /// <param name="text">The input string to hash.</param>
    /// <returns>A lowercase 64-character hexadecimal SHA-256 digest.</returns>
    public static string ComputeSha256Hex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string normalized = text.Normalize(NormalizationForm.FormC);
        byte[] utf8Bytes = Encoding.UTF8.GetBytes(normalized);
        return ComputeSha256Hex(utf8Bytes);
    }

    /// <summary>
    /// Computes the lowercase 64-character SHA-256 hex digest of a raw byte span.
    /// </summary>
    /// <param name="payload">The byte payload to hash.</param>
    /// <returns>A lowercase 64-character hexadecimal SHA-256 digest.</returns>
    public static string ComputeSha256Hex(ReadOnlySpan<byte> payload)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(payload, digest);
        return Convert.ToHexStringLower(digest);
    }

    /// <summary>
    /// Computes a normalized 64-character lowercase SHA-256 cache key for a provider endpoint and parameter set.
    /// </summary>
    /// <param name="providerName">Canonical provider name.</param>
    /// <param name="canonicalEndpoint">Canonical endpoint identifier.</param>
    /// <param name="parameters">Query parameters excluded of any secret API keys.</param>
    /// <returns>A lowercase 64-character SHA-256 cache key.</returns>
    public static string ComputeCacheKeySha256Hex(
        string providerName,
        string canonicalEndpoint,
        IEnumerable<KeyValuePair<string, string>> parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalEndpoint);
        ArgumentNullException.ThrowIfNull(parameters);

        var sortedPairs = parameters
            .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
            .ThenBy(static pair => pair.Value, StringComparer.Ordinal)
            .Select(static pair => $"{pair.Key.Trim()}={pair.Value.Trim()}");

        string canonicalDescriptor = string.Create(
            CultureInfo.InvariantCulture,
            $"{providerName.Trim().ToUpperInvariant()}|{canonicalEndpoint.Trim()}|{string.Join('&', sortedPairs)}");

        return ComputeSha256Hex(canonicalDescriptor);
    }

    /// <summary>
    /// Computes a normalized 64-character lowercase SHA-256 cache key for a validated <see cref="BiomedicalEvidenceQuery"/>.
    /// </summary>
    /// <param name="providerName">Canonical provider name.</param>
    /// <param name="query">Normalized, PHI-free <see cref="BiomedicalEvidenceQuery"/>.</param>
    /// <returns>A lowercase 64-character SHA-256 cache key.</returns>
    public static string ComputeCacheKeySha256Hex(string providerName, BiomedicalEvidenceQuery query)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        ArgumentNullException.ThrowIfNull(query);

        string loincJoined = string.Join(
            ',',
            query.LoincCodes.Select(static code => code.Value).OrderBy(static value => value, StringComparer.Ordinal));
        string rxCuiJoined = string.Join(
            ',',
            query.RxCuis.Select(static code => code.Value).OrderBy(static value => value, StringComparer.Ordinal));

        var parameters = new KeyValuePair<string, string>[]
        {
            new("loinc", loincJoined),
            new("max_chunks", query.MaxChunks.ToString(CultureInfo.InvariantCulture)),
            new("pediatric", query.IsPediatricContext ? "1" : "0"),
            new("q", NormalizeVerbatimText(query.CanonicalEnglishQuery).ToUpperInvariant()),
            new("rxcui", rxCuiJoined),
        };

        return ComputeCacheKeySha256Hex(providerName, "biomedical-search", parameters);
    }

    /// <summary>
    /// Creates a deterministic RFC 9562 version 7 <see cref="Guid"/> for an upstream biomedical source.
    /// </summary>
    /// <param name="provider">Authoritative provider identifier.</param>
    /// <param name="canonicalExternalId">Upstream document/code identifier (LOINC, RxCUI, PMID, NBK, or SPL SetId).</param>
    /// <returns>A deterministic version 7 <see cref="Guid"/>.</returns>
    public static Guid CreateDeterministicSourceId(string provider, string canonicalExternalId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalExternalId);

        string seed = $"aimed:evidence-source:v1|{provider.Trim().ToUpperInvariant()}|{canonicalExternalId.Trim()}";
        return CreateDeterministicUuidV7FromSeed(seed);
    }

    /// <summary>
    /// Creates a deterministic RFC 9562 version 7 <see cref="Guid"/> for a specific section-aligned verbatim excerpt.
    /// </summary>
    /// <param name="provider">Authoritative provider identifier.</param>
    /// <param name="canonicalExternalId">Upstream document/code identifier.</param>
    /// <param name="sectionHeading">Optional structured section heading.</param>
    /// <param name="chunkSha256Hex">Lowercase 64-character SHA-256 hex digest of the NFC-normalized excerpt.</param>
    /// <returns>A deterministic version 7 <see cref="Guid"/>.</returns>
    public static Guid CreateDeterministicChunkId(
        string provider,
        string canonicalExternalId,
        string? sectionHeading,
        string chunkSha256Hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalExternalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(chunkSha256Hex);

        string normalizedHeading = string.IsNullOrWhiteSpace(sectionHeading)
            ? string.Empty
            : NormalizeVerbatimText(sectionHeading);
        string seed = $"aimed:evidence-chunk:v1|{provider.Trim().ToUpperInvariant()}|{canonicalExternalId.Trim()}|{normalizedHeading}|{chunkSha256Hex.Trim()}";
        return CreateDeterministicUuidV7FromSeed(seed);
    }

    /// <summary>
    /// Splits a potentially long biomedical section into sentence-aligned NFC-normalized excerpts bounded by <paramref name="maxCharacters"/>.
    /// </summary>
    /// <param name="rawSectionText">Raw upstream section prose.</param>
    /// <param name="maxCharacters">Maximum characters per excerpt (<c>&gt;= 120</c>).</param>
    /// <returns>Ordered, non-empty NFC-normalized verbatim excerpts.</returns>
    public static IReadOnlyList<string> SplitIntoVerbatimExcerpts(
        string rawSectionText,
        int maxCharacters = DefaultMaxExcerptCharacters)
    {
        ArgumentNullException.ThrowIfNull(rawSectionText);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCharacters, 120);

        string normalized = NormalizeVerbatimText(rawSectionText);
        if (normalized.Length == 0)
        {
            return [];
        }

        if (normalized.Length <= maxCharacters)
        {
            return [normalized];
        }

        var excerpts = new List<string>();
        int start = 0;
        while (start < normalized.Length)
        {
            int remaining = normalized.Length - start;
            if (remaining <= maxCharacters)
            {
                string tail = normalized[start..].Trim();
                if (tail.Length > 0)
                {
                    excerpts.Add(tail);
                }

                break;
            }

            int windowEnd = start + maxCharacters;
            int splitIndex = FindSentenceOrWordBoundary(normalized, start, windowEnd);
            string slice = normalized[start..splitIndex].Trim();
            if (slice.Length > 0)
            {
                excerpts.Add(slice);
            }

            start = splitIndex;
            while (start < normalized.Length && normalized[start] == ' ')
            {
                start++;
            }
        }

        return excerpts;
    }

    private static int FindSentenceOrWordBoundary(string text, int start, int windowEnd)
    {
        int minPreferredSplit = start + ((windowEnd - start) / 2);
        for (int index = windowEnd - 1; index >= minPreferredSplit; index--)
        {
            char character = text[index];
            if (character is '.' or ';' or '!' or '?' && index + 1 < text.Length && text[index + 1] == ' ')
            {
                return index + 1;
            }
        }

        for (int index = windowEnd - 1; index > start; index--)
        {
            if (text[index] == ' ')
            {
                return index;
            }
        }

        return windowEnd;
    }

    private static Guid CreateDeterministicUuidV7FromSeed(string seed)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(seed);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(utf8, hash);

        Span<byte> uuidBytes = stackalloc byte[16];
        Span<byte> epochBuffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(epochBuffer, CanonicalReferenceEpochMilliseconds);

        epochBuffer[2..8].CopyTo(uuidBytes[..6]);
        uuidBytes[6] = (byte)((hash[0] & 0x0F) | 0x70);
        uuidBytes[7] = hash[1];
        uuidBytes[8] = (byte)((hash[2] & 0x3F) | 0x80);
        hash[3..10].CopyTo(uuidBytes[9..16]);

        return new Guid(uuidBytes, bigEndian: true);
    }
}
