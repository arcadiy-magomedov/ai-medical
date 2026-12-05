using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic input parameters for ADA 2026 glycemic assessment and HbA1c discordance screening (<c>SPEC-14</c>).
/// </summary>
/// <param name="Age">Patient's exact chronological age.</param>
/// <param name="FastingPlasmaGlucose">Optional fasting plasma glucose value.</param>
/// <param name="FastingGlucoseUnit">Unit of <paramref name="FastingPlasmaGlucose"/> (<c>mmol/L</c> or <c>mg/dL</c>).</param>
/// <param name="HbA1cValue">Optional HbA1c value.</param>
/// <param name="HbA1cUnit">Unit of <paramref name="HbA1cValue"/> (<c>%</c> NGSP or <c>mmol/mol</c> IFCC).</param>
/// <param name="TwoHourOgttGlucose">Optional 2-hour 75g oral glucose tolerance test plasma glucose.</param>
/// <param name="OgttGlucoseUnit">Unit of <paramref name="TwoHourOgttGlucose"/> (<c>mmol/L</c> or <c>mg/dL</c>).</param>
/// <param name="FastingInsulin">Optional fasting serum insulin for HOMA-IR integration.</param>
/// <param name="InsulinUnit">Unit of <paramref name="FastingInsulin"/> (<c>uIU/mL</c> or <c>pmol/L</c>).</param>
/// <param name="MeanMeasuredGlucose">Optional mean SMBG or CGM glucose for direct ADAG <c>eAG</c> comparison.</param>
/// <param name="MeanGlucoseUnit">Unit of <paramref name="MeanMeasuredGlucose"/> (<c>mmol/L</c> or <c>mg/dL</c>).</param>
/// <param name="HasIronDeficiencyOrLowFerritin">True when documented iron deficiency or low ferritin is present.</param>
/// <param name="McvFl">Optional mean corpuscular volume (<c>fL</c>) to detect microcytosis/macrocytosis erythrocyte-turnover effects.</param>
/// <param name="HasHemolysisOrHemoglobinopathy">True when hemolysis, splenomegaly, blood loss/transfusion, or hemoglobin variant is documented.</param>
/// <param name="EgfrMlMinPer173M2">Optional estimated GFR (<c>mL/min/1.73m^2</c>) for uremic/anemia HbA1c confounder screening.</param>
public sealed record GlycemicAssessmentInput(
    ExactClinicalAge Age,
    decimal? FastingPlasmaGlucose = null,
    string? FastingGlucoseUnit = "mmol/L",
    decimal? HbA1cValue = null,
    string? HbA1cUnit = "%",
    decimal? TwoHourOgttGlucose = null,
    string? OgttGlucoseUnit = "mmol/L",
    decimal? FastingInsulin = null,
    string? InsulinUnit = "uIU/mL",
    decimal? MeanMeasuredGlucose = null,
    string? MeanGlucoseUnit = "mmol/L",
    bool HasIronDeficiencyOrLowFerritin = false,
    decimal? McvFl = null,
    bool HasHemolysisOrHemoglobinopathy = false,
    decimal? EgfrMlMinPer173M2 = null);
