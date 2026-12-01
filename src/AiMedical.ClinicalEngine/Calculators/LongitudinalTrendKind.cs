namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Identifies the clinical domain of a longitudinal time series so clinically significant change rules can be evaluated deterministically.
/// </summary>
public enum LongitudinalTrendKind
{
    /// <summary>
    /// General quantitative laboratory or physiological series.
    /// </summary>
    GenericBiomarker = 0,

    /// <summary>
    /// Body weight series (<c>kg</c>), evaluated for clinically significant <c>&gt;= 5%</c> loss within 6 months.
    /// </summary>
    BodyWeight = 1,

    /// <summary>
    /// Estimated GFR series (<c>mL/min/1.73m^2</c>), evaluated against KDIGO rapid decline (<c>&gt; 5 mL/min/1.73m^2/year</c>).
    /// </summary>
    Egfr = 2,

    /// <summary>
    /// Hemoglobin A1c series, evaluated for clinically meaningful <c>&gt;= 5 mmol/mol</c> (<c>&gt;= 0.5%</c> NGSP) change.
    /// </summary>
    HbA1c = 3,
}
