namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Entity class extracted from unstructured clinical prose (<c>SPEC-10</c> Section 3).
/// </summary>
public enum ProseExtractedFactKind
{
    /// <summary>
    /// Diagnosis or clinical condition assertion.
    /// </summary>
    DiagnosisOrCondition = 0,

    /// <summary>
    /// Medication start, titration, or discontinuation.
    /// </summary>
    MedicationChange = 1,

    /// <summary>
    /// Ultrasound, MRI, ECG, or procedure finding.
    /// </summary>
    ImagingOrProcedureFinding = 2,

    /// <summary>
    /// Clinician follow-up directive (e.g., repeat TSH in 8 weeks).
    /// </summary>
    FollowUpDirective = 3,

    /// <summary>
    /// Quantitative reading embedded in clinical prose.
    /// </summary>
    InProseMeasurement = 4,
}
