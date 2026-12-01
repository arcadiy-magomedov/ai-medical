namespace AiMedical.Harness.Localization;

/// <summary>
/// Deterministic result of evaluating user-facing text against ADR-005 same-language mirroring rules.
/// </summary>
/// <param name="IsCompliant">True when zero unrequested cross-language script or lexical drift was detected.</param>
/// <param name="TargetLocale">Normalized target BCP-47 primary subtag (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
/// <param name="DriftDefectCode">Machine-readable defect code when <paramref name="IsCompliant"/> is <see langword="false"/>.</param>
/// <param name="DiagnosticMessage">Human-readable diagnostic message describing the offending language drift.</param>
public sealed record LanguageVerificationResult(
    bool IsCompliant,
    string TargetLocale,
    string? DriftDefectCode = null,
    string? DiagnosticMessage = null);
