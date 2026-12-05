namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic KDIGO 2024 <c>G1..G5</c> × <c>A1..A3</c> cardiorenal staging result (<c>SPEC-14</c>).
/// </summary>
/// <param name="EgfrMlMinPer173M2">Evaluated eGFR in <c>mL/min/1.73m^2</c>.</param>
/// <param name="GfrCategory">KDIGO GFR category (<c>G1</c>, <c>G2</c>, <c>G3a</c>, <c>G3b</c>, <c>G4</c>, or <c>G5</c>).</param>
/// <param name="UacrMgPerG">Normalized urine albumin-to-creatinine ratio in <c>mg/g</c>, if supplied.</param>
/// <param name="AlbuminuriaCategory">KDIGO albuminuria category (<c>A1</c>, <c>A2</c>, <c>A3</c>, or <c>A_UNMEASURED</c>).</param>
/// <param name="RiskCategory">Composite KDIGO 2024 prognosis risk category.</param>
/// <param name="NephrologyReferralIndicated">True when <c>G4/G5</c> (<c>eGFR &lt; 30</c>) or <c>A3</c> severe albuminuria warrants nephrology co-management.</param>
/// <param name="ClinicianDiscussionFlags">Organ-protection and monitoring prompts for licensed clinician review.</param>
public sealed record KdigoCardiorenalRiskResult(
    decimal EgfrMlMinPer173M2,
    string GfrCategory,
    decimal? UacrMgPerG,
    string AlbuminuriaCategory,
    KdigoRiskCategory RiskCategory,
    bool NephrologyReferralIndicated,
    IReadOnlyList<string> ClinicianDiscussionFlags);
