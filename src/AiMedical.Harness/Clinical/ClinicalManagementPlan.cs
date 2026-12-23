using AiMedical.Domain.Clinical;

namespace AiMedical.Harness.Clinical;

/// <summary>Private working assessment. Section tags distinguish hypotheses, investigations and actions from the answer.</summary>
/// <param name="AsOfUtc">Time of the clinical review.</param>
/// <param name="SourceRevision">Patient vault revision reviewed.</param>
/// <param name="ValidUntilUtc">Earliest clinical passport expiry boundary.</param>
/// <param name="Items">Citation-bound, gate-approved assessment and plan items, never a replacement for primary records.</param>
/// <param name="OpenQuestions">Unresolved information gaps, not a script to repeat to the patient.</param>
public sealed record ClinicalManagementPlan(
    DateTimeOffset AsOfUtc,
    long SourceRevision,
    DateTimeOffset ValidUntilUtc,
    IReadOnlyList<ClinicalClaimDto> Items,
    IReadOnlyList<string> OpenQuestions)
{
    /// <summary>Only a conversation still discussing this issue may use the plan.</summary>
    public Guid ConcernId { get; init; }
}
