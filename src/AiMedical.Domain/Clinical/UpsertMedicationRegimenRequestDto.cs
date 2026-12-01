using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Patient-pinned request contract for recording or updating a medication or supplement regimen (contains zero <c>UserId</c>/<c>PatientId</c> fields).
/// </summary>
/// <param name="RegimenId">Optional existing regimen UUIDv7 to update, or <see langword="null"/> to create a new regimen.</param>
/// <param name="ItemCategory">Medication or supplement category.</param>
/// <param name="RxCui">Optional normalized RxNorm <see cref="Primitives.RxCui"/>.</param>
/// <param name="UniiOrAtcCode">Optional UNII or ATC code.</param>
/// <param name="CanonicalNameEn">Canonical English substance name.</param>
/// <param name="RawDisplayName">Localized display name.</param>
/// <param name="SingleDoseAmount">Optional single dose amount.</param>
/// <param name="DoseUnit">Optional UCUM dose unit.</param>
/// <param name="ConcentrationMgPerMl">Optional liquid concentration in <c>mg/mL</c>.</param>
/// <param name="AdministrationRoute">Administration route.</param>
/// <param name="ScheduleCode">Schedule code (for example, <c>QD</c>, <c>BID</c>, <c>PRN</c>).</param>
/// <param name="DosesPerDayTypical">Optional typical doses per day.</param>
/// <param name="ScheduleNotesRaw">Optional verbatim schedule notes.</param>
/// <param name="ActiveFromUtc">UTC start timestamp.</param>
/// <param name="ActiveUntilUtc">Optional UTC stop timestamp.</param>
/// <param name="LastDoseAtUtc">Optional UTC timestamp of last dose.</param>
/// <param name="WashoutHalfLifeHours">Optional half-life in hours.</param>
/// <param name="WashoutWindowHours">Post-stop washout window in hours (<c>&gt;= 0m</c>).</param>
/// <param name="LabInterferenceTags">Deterministic pre-analytical interference tags (for example, <c>biotin_immunoassay</c>).</param>
/// <param name="RequestedAtUtc">UTC operation timestamp supplied by <see cref="TimeProvider"/>.</param>
public sealed record UpsertMedicationRegimenRequestDto(
    Guid? RegimenId,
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
    IReadOnlyList<string> LabInterferenceTags,
    DateTimeOffset RequestedAtUtc);
