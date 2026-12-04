namespace AiMedical.Harness.Sandbox;

/// <summary>
/// Output of <see cref="DeterministicJsSandbox"/> (<c>code_exec</c>) carrying the mandatory <c>exploratory_untrusted</c>
/// provenance tag so sandbox arithmetic never launders fabricated constants into <c>ClinicalEntailmentGate</c> (<c>SPEC-11</c> Part B.2, <c>H2</c>).
/// </summary>
/// <param name="ExitCode">0 on success, 1 on script/memory error, 124 on timeout/statement limit.</param>
/// <param name="Output">Captured console and return expression output (bounded to 16 KiB).</param>
/// <param name="Truncated">True when output exceeded the 16 KiB cap.</param>
/// <param name="TrustTag">Always <c>"exploratory_untrusted"</c>.</param>
public sealed record SandboxExecutionResult(
    int ExitCode,
    string Output,
    bool Truncated,
    string TrustTag = DeterministicJsSandbox.ExploratoryUntrustedTag);
