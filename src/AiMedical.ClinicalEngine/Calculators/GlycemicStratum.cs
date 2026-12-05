namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Classifies glycemic control and diagnostic status under ADA 2026 Standards of Care (<c>SPEC-14</c>).
/// </summary>
public enum GlycemicStratum
{
    /// <summary>
    /// Fasting glucose, HbA1c, and OGTT values are within normoglycemic bounds without hypoglycemia.
    /// </summary>
    Normoglycemia = 0,

    /// <summary>
    /// Prediabetes / impaired fasting glucose (<c>100..125 mg/dL</c>) / impaired glucose tolerance (<c>140..199 mg/dL</c>) / HbA1c (<c>5.7..6.4%</c>).
    /// </summary>
    Prediabetes = 1,

    /// <summary>
    /// Diabetes-range hyperglycemia (<c>FPG &gt;= 126 mg/dL</c>, <c>HbA1c &gt;= 6.5%</c>, or <c>2h OGTT &gt;= 200 mg/dL</c>).
    /// </summary>
    DiabetesRange = 2,

    /// <summary>
    /// Marked hyperglycemia (<c>Glucose &gt;= 250 mg/dL</c> or <c>HbA1c &gt;= 10.0%</c>) warranting ketosis / DKA / HHS evaluation.
    /// </summary>
    SevereHyperglycemiaOrCrisisRisk = 3,

    /// <summary>
    /// Clinically significant hypoglycemia (<c>Glucose &lt; 70 mg/dL</c> / <c>&lt; 3.9 mmol/L</c>; Level 2 <c>&lt; 54 mg/dL</c>).
    /// </summary>
    HypoglycemiaAlert = 4,
}
