using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Input parameters for micronutrient Tolerable Upper Intake Level (<c>UL</c>) and lab–nutrition co-interpretation (<c>SPEC-14</c>).
/// </summary>
/// <param name="Age">Patient's exact chronological age.</param>
/// <param name="Intakes">Micronutrient supplement/intake items to evaluate against NIH ODS and EFSA <c>UL</c> tables.</param>
/// <param name="FerritinUgPerL">Optional serum ferritin (<c>ug/L</c> or <c>ng/mL</c>).</param>
/// <param name="CrpMgPerL">Optional C-reactive protein (<c>mg/L</c>) for acute-phase ferritin masking check.</param>
/// <param name="SuspectedCeliacOrGlutenSensitivity">True when celiac disease or gluten-triggered enteropathy is being considered.</param>
/// <param name="CeliacSerologyCompleted">True only when <c>tTG-IgA + total serum IgA</c> (and duodenal biopsy if indicated) has already been completed while consuming gluten.</param>
/// <param name="LowFodmapRequestedOrActive">True when a low-FODMAP elimination diet is requested or currently active.</param>
/// <param name="LowFodmapWeeksElapsed">Optional weeks spent in strict low-FODMAP restriction.</param>
/// <param name="IsPregnantOrPregnancyPossible">True when preformed Vitamin A retinol teratogenicity guard (<c>&gt;= 3,000 ug RAE/d</c>) requires emphasis.</param>
public sealed record MicronutrientSafetyInput(
    ExactClinicalAge Age,
    IReadOnlyList<MicronutrientIntakeItem> Intakes,
    decimal? FerritinUgPerL = null,
    decimal? CrpMgPerL = null,
    bool SuspectedCeliacOrGlutenSensitivity = false,
    bool CeliacSerologyCompleted = false,
    bool LowFodmapRequestedOrActive = false,
    int? LowFodmapWeeksElapsed = null,
    bool IsPregnantOrPregnancyPossible = false);
