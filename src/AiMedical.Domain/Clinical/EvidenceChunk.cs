using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Immutable, provenance-hashed biomedical or sports-medicine literature excerpt retrieved by <c>AiMedical.Grounding</c> (strictly zero PHI).
/// </summary>
/// <param name="ChunkId">Canonical UUIDv7 evidence chunk identifier.</param>
/// <param name="SourceId">Canonical UUIDv7 upstream evidence source identifier.</param>
/// <param name="Tier">Hierarchy-of-evidence tier (<see cref="EvidenceTier"/>).</param>
/// <param name="Provider">Authoritative source system name (for example, <c>MedlinePlus</c>, <c>PubMed</c>, <c>StatPearls</c>, <c>USPSTF</c>, <c>NICE</c>, <c>DailyMed</c>, <c>OpenFda</c>).</param>
/// <param name="CanonicalExternalId">Upstream identifier (LOINC, RxCUI, PMID, Bookshelf NBK ID, or DailyMed SPL SetId).</param>
/// <param name="Title">Document, guideline, or monograph title.</param>
/// <param name="PublicationYear">Optional publication or revision year.</param>
/// <param name="SectionHeading">Optional structured section heading (for example, <c>Drug/Laboratory Test Interactions</c>).</param>
/// <param name="VerbatimExcerpt">UTF-8 NFC-normalized verbatim text excerpt.</param>
/// <param name="ChunkSha256Hex">Lowercase 64-character SHA-256 hex digest of <paramref name="VerbatimExcerpt"/>.</param>
/// <param name="FetchedAtUtc">UTC timestamp when the upstream payload was fetched.</param>
/// <param name="SpontaneousReportingSignalOnly">Mandatory caveat flag (<see langword="true"/> on OpenFDA FAERS spontaneous adverse-event reports).</param>
public sealed record EvidenceChunk(
    Guid ChunkId,
    Guid SourceId,
    EvidenceTier Tier,
    string Provider,
    string CanonicalExternalId,
    string Title,
    int? PublicationYear,
    string? SectionHeading,
    string VerbatimExcerpt,
    string ChunkSha256Hex,
    DateTimeOffset FetchedAtUtc,
    bool SpontaneousReportingSignalOnly = false);
