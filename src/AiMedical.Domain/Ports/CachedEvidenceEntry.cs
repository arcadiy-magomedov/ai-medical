using AiMedical.Domain.Clinical;

namespace AiMedical.Domain.Ports;

/// <summary>
/// Represents a cached, provenance-hashed biomedical retrieval entry stored in <c>{DataRoot}/reference/grounding_cache.db</c> (strictly zero PHI).
/// </summary>
/// <param name="CacheKeySha256Hex">Normalized 64-character lowercase SHA-256 query cache key.</param>
/// <param name="Provider">Upstream provider identifier (for example, <c>MedlinePlus</c>, <c>StatPearls</c>, <c>PubMed</c>, <c>DailyMed</c>).</param>
/// <param name="RawPayloadSha256Hex">Lowercase 64-character SHA-256 hex digest of the canonical upstream payload.</param>
/// <param name="FetchedAtUtc">UTC timestamp when the entry was fetched.</param>
/// <param name="ExpiresAtUtc">UTC TTL expiration timestamp.</param>
/// <param name="Chunks">Section-aligned <see cref="EvidenceChunk"/> excerpts extracted from the upstream response.</param>
public sealed record CachedEvidenceEntry(
    string CacheKeySha256Hex,
    string Provider,
    string RawPayloadSha256Hex,
    DateTimeOffset FetchedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<EvidenceChunk> Chunks);
