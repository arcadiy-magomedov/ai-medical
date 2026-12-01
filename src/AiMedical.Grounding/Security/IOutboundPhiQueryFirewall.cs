using AiMedical.Domain.Ports;

namespace AiMedical.Grounding.Security;

/// <summary>
/// Pre-egress deterministic firewall inspecting outbound biomedical queries and search strings for PHI and non-canonical prose.
/// </summary>
public interface IOutboundPhiQueryFirewall
{
    /// <summary>
    /// Inspects a <see cref="BiomedicalEvidenceQuery"/> without throwing, returning a structured <see cref="PhiFirewallValidationResult"/>.
    /// </summary>
    /// <param name="query">Candidate biomedical evidence query.</param>
    /// <param name="patientNameBlocklist">Optional per-call set of known patient display names to block.</param>
    /// <returns>The deterministic <see cref="PhiFirewallValidationResult"/>.</returns>
    PhiFirewallValidationResult ValidateQuery(
        BiomedicalEvidenceQuery query,
        IReadOnlySet<string>? patientNameBlocklist = null);

    /// <summary>
    /// Inspects a raw outbound search string without throwing, returning a structured <see cref="PhiFirewallValidationResult"/>.
    /// </summary>
    /// <param name="rawSearchText">Candidate search string.</param>
    /// <param name="patientNameBlocklist">Optional per-call set of known patient display names to block.</param>
    /// <returns>The deterministic <see cref="PhiFirewallValidationResult"/>.</returns>
    PhiFirewallValidationResult ValidateRawSearchString(
        string? rawSearchText,
        IReadOnlySet<string>? patientNameBlocklist = null);

    /// <summary>
    /// Validates and normalizes a <see cref="BiomedicalEvidenceQuery"/>, throwing <see cref="PhiEgressBlockedException"/> if any rule fails.
    /// </summary>
    /// <param name="query">Candidate biomedical evidence query.</param>
    /// <param name="patientNameBlocklist">Optional per-call set of known patient display names to block.</param>
    /// <returns>A normalized, PHI-free <see cref="BiomedicalEvidenceQuery"/> cleared for network egress.</returns>
    /// <exception cref="PhiEgressBlockedException">Thrown when PHI or non-canonical language/prose is detected.</exception>
    BiomedicalEvidenceQuery EnforceAndNormalize(
        BiomedicalEvidenceQuery query,
        IReadOnlySet<string>? patientNameBlocklist = null);

    /// <summary>
    /// Validates and normalizes a raw search string, throwing <see cref="PhiEgressBlockedException"/> if any rule fails.
    /// </summary>
    /// <param name="rawSearchText">Candidate search string.</param>
    /// <param name="patientNameBlocklist">Optional per-call set of known patient display names to block.</param>
    /// <returns>A normalized canonical English search string cleared for network egress.</returns>
    /// <exception cref="PhiEgressBlockedException">Thrown when PHI or non-canonical language/prose is detected.</exception>
    string EnforceAndNormalizeString(
        string rawSearchText,
        IReadOnlySet<string>? patientNameBlocklist = null);
}
