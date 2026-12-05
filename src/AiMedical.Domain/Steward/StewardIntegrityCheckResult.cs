namespace AiMedical.Domain.Steward;

/// <summary>
/// Outcome of tuple-level <c>StewardIntegrityGate</c> verification (<c>SPEC-11</c> Part A.2, <c>H3</c>).
/// </summary>
/// <param name="IsFullyVerified">True when zero tuples were rejected.</param>
/// <param name="AcceptedFacts">Tuples whose <c>{rid, value, unit, date, status, polarity}</c> jointly matched primary DB records.</param>
/// <param name="RejectedTupleReasons">Machine-readable rejection diagnostics for stripped tuples.</param>
public sealed record StewardIntegrityCheckResult(
    bool IsFullyVerified,
    IReadOnlyList<StewardFactTupleDto> AcceptedFacts,
    IReadOnlyList<string> RejectedTupleReasons);
