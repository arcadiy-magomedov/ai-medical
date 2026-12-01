namespace AiMedical.Grounding.Security;

/// <summary>
/// Thrown when <see cref="OutboundPhiQueryFirewall"/> blocks an outbound grounding query prior to socket egress.
/// Exception messages intentionally exclude raw input tokens so PHI never leaks into logs or telemetry.
/// </summary>
public sealed class PhiEgressBlockedException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PhiEgressBlockedException"/> class.
    /// </summary>
    public PhiEgressBlockedException()
        : base("Outbound biomedical grounding query was blocked by the deterministic PHI firewall.")
    {
        Violations = [];
        RedactedDiagnostics = [];
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PhiEgressBlockedException"/> class with a redacted error message.
    /// </summary>
    /// <param name="message">PHI-redacted description of the firewall rejection.</param>
    public PhiEgressBlockedException(string message)
        : base(message)
    {
        Violations = [];
        RedactedDiagnostics = [];
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PhiEgressBlockedException"/> class with a redacted message and inner exception.
    /// </summary>
    /// <param name="message">PHI-redacted description of the firewall rejection.</param>
    /// <param name="innerException">The inner exception that caused the current exception.</param>
    public PhiEgressBlockedException(string message, Exception innerException)
        : base(message, innerException)
    {
        Violations = [];
        RedactedDiagnostics = [];
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PhiEgressBlockedException"/> class from structured firewall violations.
    /// </summary>
    /// <param name="violations">Detected <see cref="PhiViolationKind"/> categories.</param>
    /// <param name="redactedDiagnostics">PHI-free diagnostic summaries.</param>
    public PhiEgressBlockedException(
        IReadOnlyList<PhiViolationKind> violations,
        IReadOnlyList<string> redactedDiagnostics)
        : base(BuildRedactedMessage(violations))
    {
        ArgumentNullException.ThrowIfNull(violations);
        ArgumentNullException.ThrowIfNull(redactedDiagnostics);

        Violations = violations;
        RedactedDiagnostics = redactedDiagnostics;
    }

    /// <summary>
    /// Gets the deterministic <see cref="PhiViolationKind"/> rules triggered by the rejected query.
    /// </summary>
    public IReadOnlyList<PhiViolationKind> Violations { get; }

    /// <summary>
    /// Gets PHI-redacted diagnostic messages describing why egress was blocked.
    /// </summary>
    public IReadOnlyList<string> RedactedDiagnostics { get; }

    private static string BuildRedactedMessage(IReadOnlyList<PhiViolationKind> violations)
    {
        ArgumentNullException.ThrowIfNull(violations);
        string codes = violations.Count == 0
            ? "UnspecifiedViolation"
            : string.Join(", ", violations);

        return $"Outbound biomedical grounding query blocked prior to network egress due to PHI/canonicalization policy violation(s): [{codes}].";
    }
}
