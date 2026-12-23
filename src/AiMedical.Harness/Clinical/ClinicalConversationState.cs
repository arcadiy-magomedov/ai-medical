using AiMedical.Domain.Primitives;

namespace AiMedical.Harness.Clinical;

/// <summary>Bounded working memory of a single patient's delivered clinical conversations, not a source of verified facts.</summary>
/// <param name="UserId">Owning vault. Never forwarded to an inference provider.</param>
/// <param name="PatientId">Bound patient. Never forwarded to an inference provider.</param>
/// <param name="Mode">Pediatric/adult compartment at the last turn.</param>
/// <param name="RecentTurns">Scrubbed dialogue, oldest first.</param>
/// <param name="PatientReports">Dated, verbatim self-reports kept separately from the verified clinical passport.</param>
/// <param name="Plan">Most recent approved assessment and plan, if still current.</param>
public sealed record ClinicalConversationState(
    Guid UserId,
    Guid PatientId,
    ClinicalMode Mode,
    IReadOnlyList<ClinicalExchange> RecentTurns,
    IReadOnlyList<PatientReport> PatientReports,
    ClinicalManagementPlan? Plan)
{
    /// <summary>Alerts from the last delivered turn, never treated as resolved just because time passed.</summary>
    public IReadOnlyList<Guid> OpenCriticalLabIds { get; init; } = [];

    /// <summary>Opaque identifier for this concern, independent of the transport or patient identifier.</summary>
    public Guid ConcernId { get; init; }
}
