using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ports;

/// <summary>
/// Read-only external biomedical and exercise-consensus retrieval connector port implemented in <c>AiMedical.Grounding</c> (ADR-004 Layer 2).
/// </summary>
public interface IBiomedicalEvidenceProvider
{
    /// <summary>
    /// Gets the canonical upstream source identifier (for example, <c>MedlinePlus</c>, <c>StatPearls</c>, <c>PubMed</c>, <c>USPSTF</c>, <c>NICE</c>, <c>DailyMed</c>, <c>OpenFda</c>).
    /// </summary>
    string ProviderName { get; }

    /// <summary>
    /// Gets the primary <see cref="EvidenceTier"/> served by this connector.
    /// </summary>
    EvidenceTier Tier { get; }

    /// <summary>
    /// Searches the upstream authoritative source using a strictly PHI-free canonical English/ontology query.
    /// </summary>
    /// <param name="query">De-identified canonical query parameters.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered, provenance-hashed <see cref="EvidenceChunk"/> excerpts.</returns>
    Task<IReadOnlyList<EvidenceChunk>> SearchAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct);
}
