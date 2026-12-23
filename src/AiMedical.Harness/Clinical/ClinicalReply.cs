using System.Globalization;
using AiMedical.Domain.Clinical;
using AiMedical.Harness.Localization;

namespace AiMedical.Harness.Clinical;

/// <summary>Plain, patient-facing content without working hypotheses, provenance ledgers or client markup.</summary>
/// <param name="Locale">Language of the response.</param>
/// <param name="Body">Brief response, plus optional follow-up question.</param>
/// <param name="EmergencyBanner">Urgent instruction to present before the answer.</param>
/// <param name="Disclaimer">Localized clinical notice, absent for nonmedical small talk.</param>
/// <param name="Sources">Verified literature references.</param>
/// <param name="RequestedCharts">Optional chart requests for graphical clients.</param>
public sealed record ClinicalReply(
    string Locale,
    string Body,
    string? EmergencyBanner,
    string? Disclaimer,
    IReadOnlyList<ClinicalSource> Sources,
    IReadOnlyList<ClinicalChartRequestDto> RequestedCharts)
{
    /// <summary>Plain text for a transcript or speech renderer, always including urgent guidance first.</summary>
    public string Text => EmergencyBanner is null ? Body : $"{EmergencyBanner}\n\n{Body}";

    /// <summary>Projects a checked clinical turn without exposing private notes.</summary>
    /// <param name="result">Completed clinical turn.</param>
    /// <returns>Only the content selected for the patient.</returns>
    public static ClinicalReply FromTurn(ClinicalTurnResultDto result)
    {
        ArgumentNullException.ThrowIfNull(result);
        GroundedClinicalAdviceDto advice = result.Advice;
        List<string> paragraphs = result.VisibleClaims().Select(static c => c.Statement).ToList();
        string? explanation = advice.PremiseEvaluation?.ExplanationLocalized;
        if (!string.IsNullOrWhiteSpace(explanation) && !paragraphs.Any(line => line.Contains(explanation, StringComparison.OrdinalIgnoreCase)))
        {
            paragraphs.Add(explanation);
        }

        paragraphs.AddRange(result.VisibleQuestions());
        string? banner = advice.EmergencyEscalationTriggered ? advice.EmergencyEscalationBanner : null;
        if (advice.EmergencyEscalationTriggered && (banner is null ||
            string.Equals(banner, SafetyDisclaimers.GetEmergencyClinicalBanner(advice.DetectedLocale, result.RedFlags.TriggerCodes), StringComparison.Ordinal)))
        {
            banner = result.RedFlags.RequiredBanner(advice.DetectedLocale);
        }
        List<ClinicalSource> sources = [];
        foreach (EvidenceChunk source in result.ResearchSources)
        {
            if (string.Equals(source.Provider, "PubMed", StringComparison.Ordinal)
                && source.CanonicalExternalId.StartsWith("PMID:", StringComparison.Ordinal)
                && uint.TryParse(source.CanonicalExternalId.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out uint pmid) && pmid > 0)
            {
                string year = source.PublicationYear is int y ? string.Create(CultureInfo.InvariantCulture, $", {y}") : string.Empty;
                sources.Add(new ClinicalSource(string.Create(CultureInfo.InvariantCulture, $"PubMed {pmid}{year}"),
                    new Uri(string.Create(CultureInfo.InvariantCulture, $"https://pubmed.ncbi.nlm.nih.gov/{pmid}/"))));
            }
        }

        return new ClinicalReply(advice.DetectedLocale, string.Join("\n\n", paragraphs), banner, advice.DisclaimerText, sources, advice.RequestedCharts ?? []);
    }
}
