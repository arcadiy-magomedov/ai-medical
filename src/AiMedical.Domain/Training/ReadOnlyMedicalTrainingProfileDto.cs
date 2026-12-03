using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Training;

/// <summary>
/// Curated, PII-scrubbed, strictly read-only clinical safety profile projected from <c>medical.db</c> via <see cref="ITrainerPatientScope.GetReadOnlyMedicalTrainingProfileAsync"/> (ADR-009 &amp; ADR-010).
/// </summary>
/// <param name="SnapshotId">Canonical UUIDv7 snapshot identifier.</param>
/// <param name="CapturedAtUtc">UTC timestamp when the safety profile was projected.</param>
/// <param name="ChronologicalAgeYears">Patient's current completed years of age.</param>
/// <param name="SexAtBirth">Patient's biological sex recorded at birth.</param>
/// <param name="IsPediatricYouthAthlete">True whenever <paramref name="ChronologicalAgeYears"/> is <c>&lt; 18</c>.</param>
/// <param name="PediatricGuardrails">Mandatory submaximal youth guardrails when <paramref name="IsPediatricYouthAthlete"/> is <see langword="true"/>.</param>
/// <param name="Anthropometrics">Latest <see cref="decimal"/> weight, height, BMI, and weight-slope summary.</param>
/// <param name="ActiveInjuriesAndPainHistory">Active and historical musculoskeletal/orthopedic restrictions.</param>
/// <param name="ChronicConditions">Documented chronic conditions carrying exercise precautions.</param>
/// <param name="RelevantLabs">Recent exercise-relevant biomarkers.</param>
/// <param name="ActiveMedicationWarnings">Active/washout medication and supplement exercise warnings.</param>
/// <param name="CanonicalSnapshotJson">Canonical JSON serialization persisted into <c>training_routines.medical_constraints_snapshot_json</c>.</param>
/// <param name="IsDemographicsConfirmed">Whether the bound patient's age and biological sex have been confirmed.</param>
public sealed record ReadOnlyMedicalTrainingProfileDto(
    Guid SnapshotId,
    DateTimeOffset CapturedAtUtc,
    int ChronologicalAgeYears,
    SexAtBirth SexAtBirth,
    bool IsPediatricYouthAthlete,
    PediatricTrainingGuardrailsDto? PediatricGuardrails,
    AnthropometricTrainingSummaryDto Anthropometrics,
    IReadOnlyList<OrthopedicConstraintDto> ActiveInjuriesAndPainHistory,
    IReadOnlyList<ChronicConditionConstraintDto> ChronicConditions,
    IReadOnlyList<ExerciseRelevantLabMarkerDto> RelevantLabs,
    IReadOnlyList<MedicationExerciseWarningDto> ActiveMedicationWarnings,
    string CanonicalSnapshotJson,
    bool IsDemographicsConfirmed = true);
