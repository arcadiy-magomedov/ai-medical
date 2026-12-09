namespace AiMedical.Harness.Clinical;

/// <summary>
/// Identifies the internal clinical specialist focus selected deterministically by <see cref="InternalSpecialistRouter"/>.
/// </summary>
public enum ClinicalSpecialistFocus
{
    /// <summary>
    /// Primary-care General Physician handling multi-system evaluation and general lab/symptom questions.
    /// </summary>
    GeneralPhysician = 0,

    /// <summary>
    /// Diabetologist &amp; metabolic specialist (ADA 2026 &amp; KDIGO 2024).
    /// </summary>
    Diabetologist = 1,

    /// <summary>
    /// Evidence-based Clinical Nutritionist (Academy NCP / ADIME &amp; MNT).
    /// </summary>
    Nutritionist = 2,

    /// <summary>
    /// Dermatology &amp; Trichology visual/clinical skin and hair specialist.
    /// </summary>
    Dermatology = 3,

    /// <summary>
    /// Gastroenterology &amp; Hepatobiliary specialist.
    /// </summary>
    Gastroenterology = 4,
}
