namespace AiMedical.Grounding.Security;

/// <summary>
/// Represents the deterministic outcome of inspecting a biomedical grounding query for PHI and canonical-English compliance.
/// </summary>
/// <param name="IsAllowed">Indicates whether the query is cleared for outbound HTTP egress.</param>
/// <param name="NormalizedCanonicalQuery">Normalized canonical English query when <paramref name="IsAllowed"/> is <see langword="true"/>; otherwise, <see langword="null"/>.</param>
/// <param name="Violations">Ordered list of <see cref="PhiViolationKind"/> rules triggered during inspection.</param>
/// <param name="RedactedDiagnostics">PHI-redacted diagnostic descriptions safe for structured logging and exception reporting.</param>
public sealed record PhiFirewallValidationResult(
    bool IsAllowed,
    string? NormalizedCanonicalQuery,
    IReadOnlyList<PhiViolationKind> Violations,
    IReadOnlyList<string> RedactedDiagnostics);
