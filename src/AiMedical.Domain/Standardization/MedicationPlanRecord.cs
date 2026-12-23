using AiMedical.Domain.Clinical;

namespace AiMedical.Domain.Standardization;

/// <summary>
/// Medication or supplement course persisted in <c>medical.db.medication_plans</c> (<c>SPEC-09</c> Section 4.2).
/// </summary>
/// <param name="PlanId">Canonical UUIDv7 plan identifier (<c>med:&lt;id&gt;</c>).</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="ConceptKey">Canonical concept key (<c>rxnorm:&lt;cui&gt;</c> or <c>text:&lt;key&gt;</c>).</param>
/// <param name="DisplayName">Verbatim medication display name.</param>
/// <param name="CanonicalGenericEn">Optional canonical English generic name.</param>
/// <param name="DoseAmountText">Optional exact decimal dose amount string.</param>
/// <param name="DoseUnitUcum">Optional UCUM dose unit or countable annotation.</param>
/// <param name="ScheduleGrammarJson">Structured schedule JSON.</param>
/// <param name="LifecycleStatus">Course status, including scheduled and washout phases for timestamped regimens.</param>
/// <param name="StartedDate">Course start local date.</param>
/// <param name="EndedDate">Optional course end local date.</param>
/// <param name="StopReason">Optional discontinuation reason.</param>
/// <param name="WashoutWindowHours">Assay-interference washout duration in hours.</param>
/// <param name="LabInterferenceTags">Assay interference tags.</param>
/// <param name="SourceDocumentId">Optional source document UUIDv7.</param>
public sealed record MedicationPlanRecord(
    Guid PlanId,
    Guid PatientId,
    string ConceptKey,
    string DisplayName,
    string? CanonicalGenericEn,
    string? DoseAmountText,
    string? DoseUnitUcum,
    string ScheduleGrammarJson,
    string LifecycleStatus,
    DateOnly StartedDate,
    DateOnly? EndedDate,
    string? StopReason,
    decimal WashoutWindowHours,
    IReadOnlyList<string> LabInterferenceTags,
    Guid? SourceDocumentId)
{
    /// <summary>Exact boundaries for mirrored regimens. Native date-only plans have no timestamped period.</summary>
    public MedicationPeriod? Period { get; init; }
}
