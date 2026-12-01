namespace AiMedical.Domain.Clinical;

/// <summary>
/// Patient-pinned request contract for recording an anthropometric or vital-signs entry (contains zero <c>UserId</c>/<c>PatientId</c> fields).
/// </summary>
/// <param name="MeasuredAtUtc">UTC measurement timestamp.</param>
/// <param name="WeightKg">Optional body weight in kilograms.</param>
/// <param name="HeightCm">Optional height or length in centimeters.</param>
/// <param name="HeightMethod">Optional standing stature vs recumbent length method.</param>
/// <param name="HeadCircumferenceCm">Optional head circumference in centimeters.</param>
/// <param name="WaistCm">Optional waist circumference in centimeters.</param>
/// <param name="SystolicBpMmHg">Optional systolic blood pressure in mmHg.</param>
/// <param name="DiastolicBpMmHg">Optional diastolic blood pressure in mmHg.</param>
/// <param name="HeartRateBpm">Optional heart rate in bpm.</param>
/// <param name="Notes">Optional clinical context notes.</param>
/// <param name="RecordedAtUtc">UTC persistence timestamp supplied by <see cref="TimeProvider"/>.</param>
public sealed record RecordAnthropometricRequestDto(
    DateTimeOffset MeasuredAtUtc,
    decimal? WeightKg,
    decimal? HeightCm,
    HeightMeasurementMethod? HeightMethod,
    decimal? HeadCircumferenceCm,
    decimal? WaistCm,
    int? SystolicBpMmHg,
    int? DiastolicBpMmHg,
    int? HeartRateBpm,
    string? Notes,
    DateTimeOffset RecordedAtUtc);
