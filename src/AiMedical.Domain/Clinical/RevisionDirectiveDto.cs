namespace AiMedical.Domain.Clinical;

/// <summary>
/// Structured repair instruction returned by an <c>OnAgentStop</c> safety verifier when blocking a candidate turn.
/// </summary>
/// <param name="DefectCode">Machine-readable defect code triggering the revision.</param>
/// <param name="TargetReference">Claim ID, exercise code, or field name requiring correction.</param>
/// <param name="Directive">Actionable correction instruction for the bounded retry pass.</param>
public sealed record RevisionDirectiveDto(
    string DefectCode,
    string TargetReference,
    string Directive);
