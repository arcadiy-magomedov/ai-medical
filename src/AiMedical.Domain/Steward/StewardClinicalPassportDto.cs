namespace AiMedical.Domain.Steward;

/// <summary>
/// Recomputable, disposable <c>Steward 2.0</c> clinical passport projection (<c>&lt;= 1,500</c> tokens; <c>SPEC-11</c> Part A).
/// </summary>
/// <param name="SourceRevision">Monotonic per-patient <c>vault_mutation_seq</c> from which this snapshot was compiled.</param>
/// <param name="EngineBundleVersion">Terminology bundle stamp.</param>
/// <param name="ValidUntilUtc">Earliest validity clock boundary (washout completion, pediatric birthday/18y transition, stabilization end, or +24h).</param>
/// <param name="VerifiedFacts">Tuple-verified primary facts.</param>
/// <param name="ActiveWashoutAlerts">Active medication assay-interference washout notices.</param>
/// <param name="OpenFollowUpDirectives">Clinician follow-up directives cited to primary documents.</param>
public sealed record StewardClinicalPassportDto(
    long SourceRevision,
    string EngineBundleVersion,
    DateTimeOffset ValidUntilUtc,
    IReadOnlyList<StewardFactTupleDto> VerifiedFacts,
    IReadOnlyList<string> ActiveWashoutAlerts,
    IReadOnlyList<string> OpenFollowUpDirectives);
