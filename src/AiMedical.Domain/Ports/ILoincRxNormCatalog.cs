using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ports;

/// <summary>
/// Local deterministic multilingual (<c>cs</c>/<c>ru</c>/<c>en</c>) LOINC and RxNorm ontology lookup port (ADR-004 Layer 1 &amp; ADR-005).
/// </summary>
public interface ILoincRxNormCatalog
{
    /// <summary>
    /// Resolves a localized laboratory analyte label (for example, <c>S_Alkalická fosfatáza</c>, <c>Креатинин</c>, or <c>Creatinine</c>) to a canonical <see cref="AnalyteCatalogMatch"/>.
    /// </summary>
    /// <param name="rawAnalyteLabel">Verbatim analyte label extracted from a PDF or user query.</param>
    /// <param name="specimenMatrixHint">Optional specimen matrix hint.</param>
    /// <param name="languageTagHint">Optional BCP-47 language hint (<c>cs</c>, <c>ru</c>, <c>en</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The best deterministic <see cref="AnalyteCatalogMatch"/>, or <see langword="null"/> when unmapped.</returns>
    Task<AnalyteCatalogMatch?> LookupAnalyteAsync(
        string rawAnalyteLabel,
        SpecimenMatrix? specimenMatrixHint,
        string? languageTagHint,
        CancellationToken ct);

    /// <summary>
    /// Retrieves canonical analyte metadata directly by <see cref="LoincCode"/>.
    /// </summary>
    /// <param name="loincCode">Validated <see cref="LoincCode"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The matching <see cref="AnalyteCatalogMatch"/>, or <see langword="null"/> if absent from the local catalog.</returns>
    Task<AnalyteCatalogMatch?> GetAnalyteByLoincAsync(
        LoincCode loincCode,
        CancellationToken ct);

    /// <summary>
    /// Resolves a localized medication, supplement, or herbal product name across Czech, Russian, and English synonyms to a canonical <see cref="MedicationCatalogMatch"/>.
    /// </summary>
    /// <param name="rawMedicationOrSupplementName">Localized brand or generic substance name.</param>
    /// <param name="languageTagHint">Optional BCP-47 language hint (<c>cs</c>, <c>ru</c>, <c>en</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The matching <see cref="MedicationCatalogMatch"/>, or <see langword="null"/> when unmapped.</returns>
    Task<MedicationCatalogMatch?> LookupMedicationAsync(
        string rawMedicationOrSupplementName,
        string? languageTagHint,
        CancellationToken ct);
}
