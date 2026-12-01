using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Compact citation reference linking a clinical or Personal Trainer statement to a cached <see cref="EvidenceChunk"/>.
/// </summary>
/// <param name="EvidenceSourceId">UUIDv7 identifier of the cited evidence source.</param>
/// <param name="EvidenceChunkId">UUIDv7 identifier of the specific verbatim <see cref="EvidenceChunk"/>.</param>
/// <param name="Tier">Optional evidence hierarchy tier.</param>
/// <param name="CanonicalExternalId">Optional upstream PMID, NBK ID, LOINC, RxCUI, or SPL SetId for footnote rendering.</param>
/// <param name="Title">Optional source title for footnote rendering.</param>
public sealed record EvidenceCitationDto(
    Guid EvidenceSourceId,
    Guid EvidenceChunkId,
    EvidenceTier? Tier = null,
    string? CanonicalExternalId = null,
    string? Title = null);
