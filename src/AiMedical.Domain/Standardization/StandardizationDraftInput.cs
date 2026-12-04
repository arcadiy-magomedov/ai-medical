namespace AiMedical.Domain.Standardization;

/// <summary>
/// Verbatim printed reading or symptom candidate passed into <see cref="IStandardizationEngine"/> (<c>SPEC-09</c>).
/// </summary>
/// <param name="NameText">Verbatim printed indicator or symptom name.</param>
/// <param name="ValueText">Verbatim printed value cell.</param>
/// <param name="UnitText">Verbatim printed unit cell.</param>
/// <param name="RefRangeText">Verbatim printed reference range text.</param>
/// <param name="PrintedFlagText">Verbatim printed flag text.</param>
/// <param name="PanelHeadingText">Optional section/panel heading under which the row appeared.</param>
/// <param name="SpecimenText">Optional explicit specimen label.</param>
/// <param name="Kind">Target <see cref="ObservationKind"/>.</param>
/// <param name="LocalDate">Observation local date (<c>null</c> rejected by quality gate for measurements).</param>
/// <param name="ReferenceToday">Current reference date used by the future-date quality gate.</param>
/// <param name="UserConfirmedAliases">Optional patient-confirmed <c>(name_key|unit_ucum) -&gt; code</c> aliases.</param>
public sealed record StandardizationDraftInput(
    string NameText,
    string ValueText = "",
    string UnitText = "",
    string RefRangeText = "",
    string PrintedFlagText = "",
    string PanelHeadingText = "",
    string SpecimenText = "",
    ObservationKind Kind = ObservationKind.Measurement,
    DateOnly? LocalDate = null,
    DateOnly? ReferenceToday = null,
    IReadOnlyDictionary<string, string>? UserConfirmedAliases = null);
