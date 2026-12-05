using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Input parameters for condition-stratified protein, fiber, lipid, and sodium calculation (<c>SPEC-14</c>).
/// </summary>
/// <param name="Age">Patient's exact chronological age.</param>
/// <param name="WeightKg">Actual body weight in kilograms (<c>2..450 kg</c>).</param>
/// <param name="HeightCm">Standing height in centimeters (<c>40..260 cm</c>).</param>
/// <param name="TargetEnergyKcalPerDay">Daily target energy intake in <c>kcal/day</c> (<c>&gt; 0</c>).</param>
/// <param name="EgfrMlMinPer173M2">Optional latest estimated GFR (<c>mL/min/1.73m^2</c>) for KDIGO non-dialysis CKD G3–G5 protein cap.</param>
/// <param name="IsOnMaintenanceDialysis">True if on maintenance hemodialysis/peritoneal dialysis (exempts from pre-dialysis <c>0.8 g/kg</c> cap and flags renal RDN dosing).</param>
/// <param name="ActiveResistanceTraining">True when performing structured resistance training (<c>ISSN 1.4–2.0 g/kg/d</c> when <c>eGFR &gt;= 60</c>).</param>
/// <param name="ActiveGlp1RaTherapy">True when taking a <c>GLP-1 RA</c> (<c>semaglutide</c>, <c>tirzepatide</c>, <c>liraglutide</c>, etc.; <c>1.2–1.6 g/kg/d</c> lean-mass preservation when <c>eGFR &gt;= 60</c>).</param>
/// <param name="UserRequestedHighProtein">True when the patient explicitly requested a high-protein athletic/bodybuilding target.</param>
/// <param name="HasElevatedAtherogenicLipids">True when <c>LDL-C</c>, <c>ApoB</c>, or <c>Non-HDL-C</c> is elevated (activates AHA <c>&lt; 6%</c> kcal saturated fat cap).</param>
/// <param name="HasHypertensionOrCkd">True when hypertension or CKD is present (activates KDIGO/AHA <c>&lt; 2,000 mg/day</c> sodium cap).</param>
/// <param name="HasActiveGiSymptomsOrIbs">True when bloating, diarrhea, IBS, or IBD symptoms warrant gradual fiber titration.</param>
public sealed record MacronutrientCalculationInput(
    ExactClinicalAge Age,
    decimal WeightKg,
    decimal HeightCm,
    decimal TargetEnergyKcalPerDay,
    decimal? EgfrMlMinPer173M2 = null,
    bool IsOnMaintenanceDialysis = false,
    bool ActiveResistanceTraining = false,
    bool ActiveGlp1RaTherapy = false,
    bool UserRequestedHighProtein = false,
    bool HasElevatedAtherogenicLipids = false,
    bool HasHypertensionOrCkd = false,
    bool HasActiveGiSymptomsOrIbs = false);
