using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents a medication or supplement regimen in <c>medical.db.medications_and_supplements</c>, including pre-analytical lab interference tags.
/// </summary>
/// <param name="RegimenId">Canonical UUIDv7 regimen identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="ItemCategory">Medication or supplement classification.</param>
/// <param name="RxCui">Optional normalized RxNorm <see cref="Primitives.RxCui"/>.</param>
/// <param name="UniiOrAtcCode">Optional FDA UNII or WHO ATC code for non-RxNorm supplements or regional formulations.</param>
/// <param name="CanonicalNameEn">Canonical English substance/ingredient name.</param>
/// <param name="RawDisplayName">Localized user-facing or prescription display name.</param>
/// <param name="SingleDoseAmount">Single administration dose amount (<c>&gt; 0m</c>).</param>
/// <param name="DoseUnit">UCUM unit for <paramref name="SingleDoseAmount"/> (for example, <c>mg</c>, <c>ug</c>, <c>[iU]</c>, <c>mL</c>).</param>
/// <param name="ConcentrationMgPerMl">Optional liquid formulation concentration in <c>mg/mL</c> for pediatric liquid dosing verification.</param>
/// <param name="AdministrationRoute">Anatomical route of administration.</param>
/// <param name="ScheduleCode">Normalized schedule code (for example, <c>QD</c>, <c>BID</c>, <c>TID</c>, <c>PRN</c>).</param>
/// <param name="DosesPerDayTypical">Typical administrations per 24 hours (<c>0m..24m</c>).</param>
/// <param name="ScheduleNotesRaw">Optional verbatim dosing instructions.</param>
/// <param name="ActiveFromUtc">UTC start timestamp of the regimen.</param>
/// <param name="ActiveUntilUtc">UTC stop timestamp, or <see langword="null"/> while actively taken.</param>
/// <param name="LastDoseAtUtc">Optional UTC timestamp of most recent known dose.</param>
/// <param name="WashoutHalfLifeHours">Optional elimination half-life in hours.</param>
/// <param name="WashoutWindowHours">Configured washout duration in hours (<c>&gt;= 0m</c>) during which assay or physiological effects persist.</param>
/// <param name="WashoutUntilUtc">Materialized UTC washout completion timestamp when stopped, or <see langword="null"/> while active.</param>
/// <param name="LabInterferenceTags">Deterministic pre-analytical/exercise interference tags (for example, <c>biotin_immunoassay</c>, <c>creatine_serum_creatinine</c>, <c>nsaid_nociceptive_masking</c>).</param>
/// <param name="SourceDocumentId">Optional linked clinical document UUIDv7 identifier.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
/// <param name="UpdatedAtUtc">UTC last-updated timestamp.</param>
public sealed record MedicationRegimenRecord(
    Guid RegimenId,
    Guid PatientId,
    MedicationItemCategory ItemCategory,
    RxCui? RxCui,
    string? UniiOrAtcCode,
    string CanonicalNameEn,
    string RawDisplayName,
    decimal? SingleDoseAmount,
    UcumUnit? DoseUnit,
    decimal? ConcentrationMgPerMl,
    AdministrationRoute AdministrationRoute,
    string ScheduleCode,
    decimal? DosesPerDayTypical,
    string? ScheduleNotesRaw,
    DateTimeOffset ActiveFromUtc,
    DateTimeOffset? ActiveUntilUtc,
    DateTimeOffset? LastDoseAtUtc,
    decimal? WashoutHalfLifeHours,
    decimal WashoutWindowHours,
    DateTimeOffset? WashoutUntilUtc,
    IReadOnlyList<string> LabInterferenceTags,
    Guid? SourceDocumentId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    /// <summary>Classifies a regimen at the requested instant, separating discontinued medications from ongoing therapy.</summary>
    /// <param name="asOfUtc">Time being evaluated.</param>
    /// <returns>Scheduled, active, washout or stopped.</returns>
    public string StatusAt(DateTimeOffset asOfUtc) =>
        new MedicationPeriod(ActiveFromUtc, ActiveUntilUtc, WashoutUntilUtc).At(asOfUtc).Status;

    /// <summary>
    /// Determines whether the regimen was active or within its post-discontinuation washout window at <paramref name="specimenTimestampUtc"/>.
    /// </summary>
    /// <param name="specimenTimestampUtc">The specimen collection or evaluation UTC timestamp.</param>
    /// <returns><see langword="true"/> if active or still within washout at <paramref name="specimenTimestampUtc"/>; otherwise, <see langword="false"/>.</returns>
    public bool IsActiveOrInWashoutAt(DateTimeOffset specimenTimestampUtc) =>
        StatusAt(specimenTimestampUtc) is "active" or "washout";
}
