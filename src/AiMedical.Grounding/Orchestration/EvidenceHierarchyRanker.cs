using System.Text.RegularExpressions;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Grounding.Provenance;

namespace AiMedical.Grounding.Orchestration;

/// <summary>
/// Ranks, deduplicates, and verifies SHA-256 provenance digests across <see cref="EvidenceChunk"/> excerpts
/// using the strict medical hierarchy:
/// <see cref="EvidenceTier.PracticeGuideline"/> &gt; <see cref="EvidenceTier.SystematicReview"/> &gt;
/// <see cref="EvidenceTier.RegulatoryLabel"/> &gt; <see cref="EvidenceTier.ConsensusMonograph"/> &gt;
/// <see cref="EvidenceTier.ClinicalReference"/>, followed by recency.
/// </summary>
public static partial class EvidenceHierarchyRanker
{
    /// <summary>
    /// Returns the numeric priority rank for an <see cref="EvidenceTier"/> where lower numbers indicate higher clinical authority.
    /// </summary>
    /// <param name="tier">The <see cref="EvidenceTier"/> to evaluate.</param>
    /// <returns>Zero-based authority rank (<c>0</c> = highest authority).</returns>
    public static int GetTierPriorityRank(EvidenceTier tier) => tier switch
    {
        EvidenceTier.PracticeGuideline => 0,
        EvidenceTier.SystematicReview => 1,
        EvidenceTier.RegulatoryLabel => 2,
        EvidenceTier.ConsensusMonograph => 3,
        EvidenceTier.ClinicalReference => 4,
        _ => int.MaxValue,
    };

    /// <summary>
    /// Compares two <see cref="EvidenceChunk"/> records according to the authoritative evidence hierarchy,
    /// spontaneous-signal demotion, optional pediatric relevance, publication recency, and deterministic tie-breakers.
    /// </summary>
    /// <param name="left">First chunk to compare.</param>
    /// <param name="right">Second chunk to compare.</param>
    /// <param name="isPediatricContext">Whether pediatric/youth sections receive tie-break preference within the same tier.</param>
    /// <returns>Negative if <paramref name="left"/> outranks <paramref name="right"/>; positive if lower; zero if equal.</returns>
    public static int CompareChunks(EvidenceChunk left, EvidenceChunk right, bool isPediatricContext = false)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        int tierComparison = GetTierPriorityRank(left.Tier).CompareTo(GetTierPriorityRank(right.Tier));
        if (tierComparison != 0)
        {
            return tierComparison;
        }

        int spontaneousComparison = left.SpontaneousReportingSignalOnly.CompareTo(right.SpontaneousReportingSignalOnly);
        if (spontaneousComparison != 0)
        {
            return spontaneousComparison;
        }

        if (isPediatricContext)
        {
            bool leftPediatric = HasPediatricSectionFocus(left);
            bool rightPediatric = HasPediatricSectionFocus(right);
            int pediatricComparison = rightPediatric.CompareTo(leftPediatric);
            if (pediatricComparison != 0)
            {
                return pediatricComparison;
            }
        }

        int recencyComparison = ComparePublicationYearsDescending(left.PublicationYear, right.PublicationYear);
        if (recencyComparison != 0)
        {
            return recencyComparison;
        }

        int providerComparison = StringComparer.Ordinal.Compare(left.Provider, right.Provider);
        if (providerComparison != 0)
        {
            return providerComparison;
        }

        int externalIdComparison = StringComparer.Ordinal.Compare(left.CanonicalExternalId, right.CanonicalExternalId);
        if (externalIdComparison != 0)
        {
            return externalIdComparison;
        }

        return left.ChunkId.CompareTo(right.ChunkId);
    }

    /// <summary>
    /// Ensures every candidate <see cref="EvidenceChunk"/> has NFC-normalized text, a verified lowercase 64-character SHA-256 digest,
    /// and valid RFC 9562 UUIDv7 identifiers, then deduplicates and orders strictly by evidence tier and recency.
    /// </summary>
    /// <param name="candidates">Candidate chunks gathered from connectors or cache.</param>
    /// <param name="isPediatricContext">Whether pediatric/youth sections are prioritized within equal tiers.</param>
    /// <param name="maxChunks">Maximum chunks to retain (<c>&gt; 0</c>).</param>
    /// <returns>Deduplicated, provenance-verified, hierarchy-ranked <see cref="EvidenceChunk"/> list.</returns>
    public static IReadOnlyList<EvidenceChunk> RankAndDeduplicate(
        IEnumerable<EvidenceChunk> candidates,
        bool isPediatricContext,
        int maxChunks)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxChunks, 0);

        var normalizedList = new List<EvidenceChunk>();
        foreach (EvidenceChunk candidate in candidates)
        {
            EvidenceChunk? sanitized = EnsureChunkProvenance(candidate);
            if (sanitized is not null)
            {
                normalizedList.Add(sanitized);
            }
        }

        normalizedList.Sort((left, right) => CompareChunks(left, right, isPediatricContext));

        var seenDigests = new HashSet<string>(StringComparer.Ordinal);
        return normalizedList
            .Where(chunk => seenDigests.Add(chunk.ChunkSha256Hex))
            .Take(maxChunks)
            .ToArray();
    }

    /// <summary>
    /// Normalizes excerpt text and verifies or repairs the SHA-256 digest and UUIDv7 provenance identifiers on an <see cref="EvidenceChunk"/>.
    /// </summary>
    /// <param name="candidate">Candidate evidence chunk.</param>
    /// <returns>A provenance-verified <see cref="EvidenceChunk"/>, or <see langword="null"/> if the excerpt is blank.</returns>
    public static EvidenceChunk? EnsureChunkProvenance(EvidenceChunk candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (string.IsNullOrWhiteSpace(candidate.VerbatimExcerpt)
            || string.IsNullOrWhiteSpace(candidate.Provider)
            || string.IsNullOrWhiteSpace(candidate.CanonicalExternalId))
        {
            return null;
        }

        string normalizedExcerpt = EvidenceProvenanceHasher.NormalizeVerbatimText(candidate.VerbatimExcerpt);
        if (normalizedExcerpt.Length == 0)
        {
            return null;
        }

        string verifiedSha256 = EvidenceProvenanceHasher.ComputeSha256Hex(normalizedExcerpt);
        Guid verifiedSourceId = UuidV7.IsUuidV7(candidate.SourceId)
            ? candidate.SourceId
            : EvidenceProvenanceHasher.CreateDeterministicSourceId(candidate.Provider, candidate.CanonicalExternalId);
        Guid verifiedChunkId = UuidV7.IsUuidV7(candidate.ChunkId)
            && string.Equals(candidate.ChunkSha256Hex, verifiedSha256, StringComparison.Ordinal)
            && string.Equals(candidate.VerbatimExcerpt, normalizedExcerpt, StringComparison.Ordinal)
            ? candidate.ChunkId
            : EvidenceProvenanceHasher.CreateDeterministicChunkId(
                candidate.Provider,
                candidate.CanonicalExternalId,
                candidate.SectionHeading,
                verifiedSha256);

        return candidate with
        {
            ChunkId = verifiedChunkId,
            SourceId = verifiedSourceId,
            VerbatimExcerpt = normalizedExcerpt,
            ChunkSha256Hex = verifiedSha256,
        };
    }

    private static int ComparePublicationYearsDescending(int? leftYear, int? rightYear)
    {
        if (leftYear.HasValue && rightYear.HasValue)
        {
            return rightYear.Value.CompareTo(leftYear.Value);
        }

        if (leftYear.HasValue)
        {
            return -1;
        }

        return rightYear.HasValue ? 1 : 0;
    }

    private static bool HasPediatricSectionFocus(EvidenceChunk chunk) =>
        (!string.IsNullOrWhiteSpace(chunk.SectionHeading) && PediatricFocusRegex().IsMatch(chunk.SectionHeading))
        || PediatricFocusRegex().IsMatch(chunk.Title);

    [GeneratedRegex(@"\b(?:pediatric|paediatric|youth|child|children|adolescent|infant|neonate|neonatal)\b|<\s*18|5\s*-\s*17", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex PediatricFocusRegex();
}
