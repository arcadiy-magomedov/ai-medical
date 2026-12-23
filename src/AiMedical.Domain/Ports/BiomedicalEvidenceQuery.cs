using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ports;

/// <summary>
/// De-identified canonical English/LOINC/RxNorm retrieval query dispatched to an <see cref="IBiomedicalEvidenceProvider"/> (strictly zero PHI).
/// </summary>
/// <param name="CanonicalEnglishQuery">PHI-scrubbed canonical English medical or sports-science query.</param>
/// <param name="LoincCodes">Optional canonical <see cref="LoincCode"/> filters.</param>
/// <param name="RxCuis">Optional canonical <see cref="RxCui"/> filters.</param>
/// <param name="IsPediatricContext">Indicates whether pediatric/youth (<c>Age &lt; 18</c>) evidence sections should be prioritized.</param>
/// <param name="MaxChunks">Maximum <see cref="Clinical.EvidenceChunk"/> excerpts to return (<c>&gt; 0</c>).</param>
public sealed record BiomedicalEvidenceQuery(
    string CanonicalEnglishQuery,
    IReadOnlyList<LoincCode> LoincCodes,
    IReadOnlyList<RxCui> RxCuis,
    bool IsPediatricContext,
    int MaxChunks = 8)
{
    /// <summary>Request a live, publication-date-ordered PubMed consensus search without stale or offline substitution.</summary>
    public bool RecentPubMedOnly { get; init; }
}
