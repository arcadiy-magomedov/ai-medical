using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Training;

/// <summary>
/// De-identified exercise-relevant biomarker summary projected into <see cref="ReadOnlyMedicalTrainingProfileDto"/> (100% <see cref="decimal"/>).
/// </summary>
/// <param name="ObservationId">UUIDv7 observation identifier.</param>
/// <param name="LoincCode">Canonical <see cref="Primitives.LoincCode"/>.</param>
/// <param name="AnalyteNameEn">Canonical English analyte name (for example, <c>Ferritin</c>, <c>Hemoglobin</c>, <c>HbA1c</c>, <c>Creatinine</c>).</param>
/// <param name="CanonicalValue">Canonical numeric value (<see cref="decimal"/>).</param>
/// <param name="CanonicalUnit">Canonical <see cref="UcumUnit"/>.</param>
/// <param name="AbnormalClassification">Evaluated <see cref="LabAbnormalityClassification"/>.</param>
/// <param name="SpecimenCollectedAtUtc">UTC specimen collection timestamp.</param>
/// <param name="ExerciseImplicationNote">Optional deterministic physiological note for exercise programming.</param>
public sealed record ExerciseRelevantLabMarkerDto(
    Guid ObservationId,
    LoincCode LoincCode,
    string AnalyteNameEn,
    decimal CanonicalValue,
    UcumUnit CanonicalUnit,
    LabAbnormalityClassification AbnormalClassification,
    DateTimeOffset SpecimenCollectedAtUtc,
    string? ExerciseImplicationNote);
