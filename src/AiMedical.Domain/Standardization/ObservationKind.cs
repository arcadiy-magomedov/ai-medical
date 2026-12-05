namespace AiMedical.Domain.Standardization;

/// <summary>
/// Semantic category of an append-only row in <c>medical.db.observations</c> (<c>SPEC-09</c>).
/// </summary>
public enum ObservationKind
{
    /// <summary>
    /// Laboratory, anthropometric, vital-sign, or wearable measurement.
    /// </summary>
    Measurement = 0,

    /// <summary>
    /// Patient-reported symptom or complaint (<c>ICPC-3 S</c>).
    /// </summary>
    Symptom = 1,

    /// <summary>
    /// Documented clinical condition or diagnosis (<c>ICPC-3 D</c>).
    /// </summary>
    Condition = 2,

    /// <summary>
    /// Non-tabular imaging, ECG, or procedure finding.
    /// </summary>
    ClinicalFinding = 3,

    /// <summary>
    /// Free-text journal note (never coded).
    /// </summary>
    Note = 4,
}
