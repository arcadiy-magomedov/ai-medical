using AiMedical.Domain.Clinical;

namespace AiMedical.Domain.Ports;

/// <summary>
/// Port interface implemented by <c>AiMedical.Storage</c> for caching PHI-free <see cref="EvidenceChunk"/> excerpts in <c>grounding_cache.db</c>.
/// </summary>
public interface IGroundingCacheRepository
{
    /// <summary>
    /// Retrieves a cached evidence entry by its normalized SHA-256 key, optionally permitting stale-while-revalidate fallback during upstream outages.
    /// </summary>
    /// <param name="cacheKeySha256Hex">Normalized 64-character lowercase SHA-256 key.</param>
    /// <param name="asOfUtc">Reference UTC timestamp supplied by <see cref="TimeProvider"/>.</param>
    /// <param name="allowStaleFallback">When <see langword="true"/>, returns expired entries if upstream refresh fails.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The matching <see cref="CachedEvidenceEntry"/>, or <see langword="null"/>.</returns>
    Task<CachedEvidenceEntry?> GetByCacheKeyAsync(
        string cacheKeySha256Hex,
        DateTimeOffset asOfUtc,
        bool allowStaleFallback,
        CancellationToken ct);

    /// <summary>
    /// Retrieves an individual cached <see cref="EvidenceChunk"/> by its UUIDv7 identifier for <c>OnAgentStop</c> citation entailment verification.
    /// </summary>
    /// <param name="chunkId">Target <see cref="EvidenceChunk.ChunkId"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The cached <see cref="EvidenceChunk"/>, or <see langword="null"/> if not found.</returns>
    Task<EvidenceChunk?> GetChunkByIdAsync(Guid chunkId, CancellationToken ct);

    /// <summary>
    /// Atomically persists or refreshes a <see cref="CachedEvidenceEntry"/> and its constituent <see cref="EvidenceChunk"/> rows.
    /// </summary>
    /// <param name="entry">Cache entry to store.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous persistence operation.</returns>
    Task UpsertAsync(CachedEvidenceEntry entry, CancellationToken ct);

    /// <summary>
    /// Prunes expired cache entries older than <paramref name="cutoffUtc"/>.
    /// </summary>
    /// <param name="cutoffUtc">UTC retention cutoff timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Number of pruned cache entries.</returns>
    Task<int> PruneExpiredBeforeAsync(DateTimeOffset cutoffUtc, CancellationToken ct);
}
