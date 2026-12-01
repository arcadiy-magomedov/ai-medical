namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents a typed anthropometric and vital-signs observation in <c>medical.db.anthropometrics_timeseries</c>.
/// </summary>
/// <param name="MeasurementId">Canonical UUIDv7 measurement identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="MeasuredAtUtc">UTC timestamp when the measurement was taken.</param>
/// <param name="WeightKg">Body weight in kilograms (<c>0.3m..450.0m</c>).</param>
/// <param name="HeightCm">Height or length in centimeters (<c>20.0m..260.0m</c>).</param>
/// <param name="HeightMethod">Standing stature vs recumbent length indicator when <paramref name="HeightCm"/> is present.</param>
/// <param name="BmiKgPerM2">Computed body mass index in <c>kg/m^2</c>.</param>
/// <param name="HeadCircumferenceCm">Occipitofrontal head circumference in centimeters (<c>15.0m..75.0m</c>).</param>
/// <param name="WaistCm">Waist circumference in centimeters (<c>20.0m..250.0m</c>).</param>
/// <param name="SystolicBpMmHg">Systolic blood pressure in mmHg.</param>
/// <param name="DiastolicBpMmHg">Diastolic blood pressure in mmHg.</param>
/// <param name="HeartRateBpm">Resting or measured heart rate in beats per minute.</param>
/// <param name="SourceKind">Provenance of the measurement.</param>
/// <param name="SourceDocumentId">Optional linked clinical document UUIDv7 identifier.</param>
/// <param name="Notes">Optional clinical context notes.</param>
/// <param name="RecordedAtUtc">UTC timestamp when the entry was persisted.</param>
public sealed record AnthropometricEntry(
    Guid MeasurementId,
    Guid PatientId,
    DateTimeOffset MeasuredAtUtc,
    decimal? WeightKg,
    decimal? HeightCm,
    HeightMeasurementMethod? HeightMethod,
    decimal? BmiKgPerM2,
    decimal? HeadCircumferenceCm,
    decimal? WaistCm,
    int? SystolicBpMmHg,
    int? DiastolicBpMmHg,
    int? HeartRateBpm,
    AnthropometricSourceKind SourceKind,
    Guid? SourceDocumentId,
    string? Notes,
    DateTimeOffset RecordedAtUtc);
