using System.Collections.Frozen;
using System.Globalization;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.ClinicalEngine.Units;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.ReferenceRanges;

/// <summary>
/// Evaluates laboratory observations against curated critical panic thresholds stratified by <see cref="ExactClinicalAge"/>.
/// </summary>
public static class ClinicalPanicThresholds
{
    private const string FormulaKey = "clinical-panic-thresholds";

    private const string GeneralPanicCitation =
        "CLSI GP47-Ed1 Management of Critical- and Significant-Risk Results; ADA Standards of Care in Diabetes (Level 2 Hypoglycemia <3.0 mmol/L & Hyperglycemic Crisis >=22.2 mmol/L); Kost GJ, JAMA 1990;263(5):704-707.";

    private const string BilirubinCitation =
        "Kemper AR, Newman TB, Slaughter JL, et al. Clinical Practice Guideline Revision: Management of Hyperbilirubinemia in the Newborn Infant 35 or More Weeks of Gestation. Pediatrics. 2022;150(3):e2022058859.";

    private const string TroponinCitation =
        "Thygesen K, Alpert JS, Jaffe AS, et al. Fourth Universal Definition of Myocardial Infarction (2018); Byrne RA et al., 2023 ESC Guidelines for the management of acute coronary syndromes. Eur Heart J. 2023;44(38):3720-3826.";

    private static readonly FrozenDictionary<string, PanicBoundsSpec> _staticBoundsByLoinc = BuildStaticPanicBounds();
    private static readonly FrozenSet<string> _troponinLoincs = new[] { "10839-9", "49563-0", "6598-7", "67151-1" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> _bilirubinLoincs = new[] { "1975-2", "1971-1" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Evaluates whether a laboratory result breaches a critical low or critical high panic threshold.
    /// </summary>
    /// <param name="loincCode">Validated analyte <see cref="LoincCode"/>.</param>
    /// <param name="value">Numeric observation value (<see cref="decimal"/>).</param>
    /// <param name="unit">Source <see cref="UcumUnit"/>.</param>
    /// <param name="ageAtObservation">Patient's exact chronological age at specimen collection.</param>
    /// <param name="labUpperLimitCanonical">Optional lab-printed 99th-percentile upper reference limit in canonical units.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="PanicThresholdEvaluation"/>.</returns>
    public static CalculationOutcome<PanicThresholdEvaluation> Evaluate(
        LoincCode loincCode,
        decimal value,
        UcumUnit unit,
        ExactClinicalAge ageAtObservation,
        decimal? labUpperLimitCanonical = null)
    {
        ArgumentNullException.ThrowIfNull(loincCode);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(ageAtObservation);

        return Evaluate(loincCode, value, unit.Value, ageAtObservation, labUpperLimitCanonical);
    }

    /// <summary>
    /// Evaluates whether a laboratory result breaches a critical low or critical high panic threshold after canonical unit conversion.
    /// </summary>
    /// <param name="loincCode">Validated analyte <see cref="LoincCode"/>.</param>
    /// <param name="value">Numeric observation value (<see cref="decimal"/>).</param>
    /// <param name="unit">Source unit string.</param>
    /// <param name="ageAtObservation">Patient's exact chronological age at specimen collection.</param>
    /// <param name="labUpperLimitCanonical">Optional lab-printed upper reference limit in canonical units.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="PanicThresholdEvaluation"/>.</returns>
    public static CalculationOutcome<PanicThresholdEvaluation> Evaluate(
        LoincCode loincCode,
        decimal value,
        string unit,
        ExactClinicalAge ageAtObservation,
        decimal? labUpperLimitCanonical = null)
    {
        ArgumentNullException.ThrowIfNull(loincCode);
        ArgumentNullException.ThrowIfNull(ageAtObservation);

        string provenanceId = CalculationProvenance.ComputeId(
            FormulaKey,
            ("loinc", loincCode.Value),
            ("value", CalculationProvenance.FormatDecimal(value)),
            ("unit", unit ?? string.Empty),
            ("ageDays", ageAtObservation.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("labUrl", CalculationProvenance.FormatNullableDecimal(labUpperLimitCanonical)));

        if (string.IsNullOrWhiteSpace(unit))
        {
            return CalculationOutcome.Failure<PanicThresholdEvaluation>("MISSING_UNIT_TOKEN", "Unit string is required for critical panic threshold evaluation.", provenanceId, GeneralPanicCitation);
        }

        if (value < 0m)
        {
            return CalculationOutcome.Failure<PanicThresholdEvaluation>("NEGATIVE_ANALYTE_VALUE_INVALID", "Laboratory measurement value cannot be negative.", provenanceId, GeneralPanicCitation);
        }

        return DispatchAnalytePanicCheck(loincCode, value, unit, ageAtObservation, labUpperLimitCanonical, provenanceId);
    }

    private static CalculationOutcome<PanicThresholdEvaluation> DispatchAnalytePanicCheck(
        LoincCode loincCode,
        decimal value,
        string unit,
        ExactClinicalAge age,
        decimal? labUpperLimitCanonical,
        string provenanceId)
    {
        string code = loincCode.Value;
        if (_staticBoundsByLoinc.TryGetValue(code, out PanicBoundsSpec staticSpec))
        {
            return EvaluateTwoSided(loincCode, value, unit, provenanceId, GeneralPanicCitation, staticSpec);
        }

        if (string.Equals(code, "718-7", StringComparison.Ordinal))
        {
            decimal hbCriticalHigh = age.TotalDays <= 28 ? 220m : 200m;
            var hbSpec = new PanicBoundsSpec(
                70m,
                hbCriticalHigh,
                "PANIC_SEVERE_ANEMIA_HB_LT_70_G_L",
                "PANIC_EXTREME_ERYTHROCYTOSIS_HB_HIGH",
                "Critical anemia (Hemoglobin < 70 g/L / 7.0 g/dL): urgent medical evaluation required.",
                "Critical polycythemia/erythrocytosis: hyperviscosity risk requiring prompt medical evaluation.");
            return EvaluateTwoSided(loincCode, value, unit, provenanceId, GeneralPanicCitation, hbSpec);
        }

        if (_troponinLoincs.Contains(code))
        {
            return EvaluateTroponin(loincCode, value, unit, labUpperLimitCanonical, provenanceId);
        }

        if (_bilirubinLoincs.Contains(code))
        {
            return EvaluateBilirubinByAge(loincCode, value, unit, age, provenanceId);
        }

        return EvaluateUnregisteredPanicAnalyte(loincCode, value, unit, provenanceId);
    }

    private static CalculationOutcome<PanicThresholdEvaluation> EvaluateUnregisteredPanicAnalyte(
        LoincCode loincCode,
        decimal value,
        string unit,
        string provenanceId)
    {
        CalculationOutcome<CanonicalUnitValue> canonical = UcumUnitConverter.ConvertToCanonical(loincCode, value, unit);
        UcumUnit resolvedUnit = canonical.IsSuccess && canonical.Value is not null
            ? canonical.Value.CanonicalUnit
            : new UcumUnit(UcumUnitConverter.NormalizeUnitToken(unit));
        decimal resolvedValue = canonical.IsSuccess && canonical.Value is not null
            ? canonical.Value.Value
            : value;

        return CalculationOutcome.Success(
            new PanicThresholdEvaluation(false, null, null, resolvedValue, resolvedUnit, null, null, null),
            provenanceId,
            GeneralPanicCitation);
    }

    private static CalculationOutcome<PanicThresholdEvaluation> EvaluateTwoSided(
        LoincCode loincCode,
        decimal value,
        string unit,
        string provenanceId,
        string citation,
        PanicBoundsSpec bounds)
    {
        CalculationOutcome<CanonicalUnitValue> canonicalOutcome = UcumUnitConverter.ConvertToCanonical(loincCode, value, unit);
        if (!canonicalOutcome.IsSuccess || canonicalOutcome.Value is null)
        {
            return CalculationOutcome.Failure<PanicThresholdEvaluation>(
                canonicalOutcome.ErrorCode ?? "INCOMPATIBLE_ANALYTE_OR_UNIT",
                canonicalOutcome.ErrorMessage ?? "Incompatible unit for panic threshold evaluation.",
                provenanceId,
                citation);
        }

        decimal canonicalValue = canonicalOutcome.Value.Value;
        UcumUnit canonicalUnit = canonicalOutcome.Value.CanonicalUnit;

        if (bounds.CriticalLowBelow.HasValue && canonicalValue < bounds.CriticalLowBelow.Value)
        {
            return CalculationOutcome.Success(
                new PanicThresholdEvaluation(true, LabAbnormalityClassification.CriticalPanicLow, bounds.LowCode, canonicalValue, canonicalUnit, bounds.CriticalLowBelow, bounds.CriticalHighAtOrAbove, bounds.LowMessage),
                provenanceId,
                citation);
        }

        if (bounds.CriticalHighAtOrAbove.HasValue && canonicalValue >= bounds.CriticalHighAtOrAbove.Value)
        {
            return CalculationOutcome.Success(
                new PanicThresholdEvaluation(true, LabAbnormalityClassification.CriticalPanicHigh, bounds.HighCode, canonicalValue, canonicalUnit, bounds.CriticalLowBelow, bounds.CriticalHighAtOrAbove, bounds.HighMessage),
                provenanceId,
                citation);
        }

        return CalculationOutcome.Success(
            new PanicThresholdEvaluation(false, null, null, canonicalValue, canonicalUnit, bounds.CriticalLowBelow, bounds.CriticalHighAtOrAbove, null),
            provenanceId,
            citation);
    }

    private static CalculationOutcome<PanicThresholdEvaluation> EvaluateTroponin(
        LoincCode loincCode,
        decimal value,
        string unit,
        decimal? labUpperLimitCanonical,
        string provenanceId)
    {
        CalculationOutcome<CanonicalUnitValue> canonicalOutcome = UcumUnitConverter.ConvertToCanonical(loincCode, value, unit);
        if (!canonicalOutcome.IsSuccess || canonicalOutcome.Value is null)
        {
            return CalculationOutcome.Failure<PanicThresholdEvaluation>(
                canonicalOutcome.ErrorCode ?? "INCOMPATIBLE_ANALYTE_OR_UNIT",
                canonicalOutcome.ErrorMessage ?? "Incompatible cardiac troponin unit.",
                provenanceId,
                TroponinCitation);
        }

        decimal canonicalNgPerL = canonicalOutcome.Value.Value;
        decimal thresholdNgPerL = labUpperLimitCanonical is > 0m
            ? decimal.Min(50m, 3m * labUpperLimitCanonical.Value)
            : 50m;

        bool isPanic = canonicalNgPerL >= thresholdNgPerL;
        string? note = isPanic
            ? "Critically elevated cardiac troponin: evaluate emergently for acute myocardial infarction or acute myocardial injury."
            : null;

        return CalculationOutcome.Success(
            new PanicThresholdEvaluation(
                isPanic,
                isPanic ? LabAbnormalityClassification.CriticalPanicHigh : null,
                isPanic ? "PANIC_ACUTE_MYOCARDIAL_INJURY_TROPONIN" : null,
                canonicalNgPerL,
                canonicalOutcome.Value.CanonicalUnit,
                null,
                thresholdNgPerL,
                note),
            provenanceId,
            TroponinCitation);
    }

    private static CalculationOutcome<PanicThresholdEvaluation> EvaluateBilirubinByAge(
        LoincCode loincCode,
        decimal value,
        string unit,
        ExactClinicalAge age,
        string provenanceId)
    {
        CalculationOutcome<CanonicalUnitValue> canonicalOutcome = UcumUnitConverter.ConvertToCanonical(loincCode, value, unit);
        if (!canonicalOutcome.IsSuccess || canonicalOutcome.Value is null)
        {
            return CalculationOutcome.Failure<PanicThresholdEvaluation>(
                canonicalOutcome.ErrorCode ?? "INCOMPATIBLE_ANALYTE_OR_UNIT",
                canonicalOutcome.ErrorMessage ?? "Incompatible bilirubin unit.",
                provenanceId,
                BilirubinCitation);
        }

        decimal thresholdUmolPerL = age.TotalDays switch
        {
            <= 1 => 205m,
            2 => 257m,
            <= 7 => 308m,
            <= 28 => 342m,
            _ => 257m,
        };

        decimal canonicalUmolL = canonicalOutcome.Value.Value;
        bool isPanic = canonicalUmolL >= thresholdUmolPerL;
        string? note = ResolveBilirubinEscalationNote(isPanic, age.TotalDays);

        return CalculationOutcome.Success(
            new PanicThresholdEvaluation(
                isPanic,
                isPanic ? LabAbnormalityClassification.CriticalPanicHigh : null,
                isPanic ? "PANIC_SEVERE_HYPERBILIRUBINEMIA_BY_AGE" : null,
                canonicalUmolL,
                canonicalOutcome.Value.CanonicalUnit,
                null,
                thresholdUmolPerL,
                note),
            provenanceId,
            BilirubinCitation);
    }

    private static string? ResolveBilirubinEscalationNote(bool isPanic, int totalDays)
    {
        if (!isPanic)
        {
            return null;
        }

        return totalDays <= 28
            ? "Critical neonatal hyperbilirubinemia: urgent pediatric evaluation required to prevent acute bilirubin encephalopathy."
            : "Severe hyperbilirubinemia (>= 257 umol/L / 15.0 mg/dL): prompt hepatobiliary or hematologic evaluation required.";
    }

    private static FrozenDictionary<string, PanicBoundsSpec> BuildStaticPanicBounds()
    {
        var map = new Dictionary<string, PanicBoundsSpec>(StringComparer.Ordinal);
        var glucose = new PanicBoundsSpec(3.0m, 22.2m, "PANIC_HYPOGLYCEMIA_LT_3_0_MMOL_L", "PANIC_HYPERGLYCEMIA_GE_22_2_MMOL_L", "Critical hypoglycemia (< 3.0 mmol/L): immediate glucose correction and urgent assessment required.", "Critical hyperglycemia (>= 22.2 mmol/L): evaluate urgently for diabetic ketoacidosis or hyperosmolar state.");
        foreach (string code in new[] { "2345-7", "1558-6", "20436-2", "2339-0", "41653-7" })
        {
            map[code] = glucose;
        }

        var potassium = new PanicBoundsSpec(2.8m, 6.2m, "PANIC_HYPOKALEMIA_LT_2_8_MMOL_L", "PANIC_HYPERKALEMIA_GE_6_2_MMOL_L", "Critical hypokalemia (< 2.8 mmol/L): life-threatening arrhythmia risk; urgent emergency evaluation required.", "Critical hyperkalemia (>= 6.2 mmol/L): acute cardiac conduction risk; urgent emergency evaluation required.");
        map["2823-3"] = potassium;
        map["6298-4"] = potassium;

        var sodium = new PanicBoundsSpec(120m, 160m, "PANIC_HYPONATREMIA_LT_120_MMOL_L", "PANIC_HYPERNATREMIA_GE_160_MMOL_L", "Critical hyponatremia (< 120 mmol/L): cerebral edema and seizure risk; urgent emergency evaluation required.", "Critical hypernatremia (>= 160 mmol/L): severe hyperosmolar neurologic risk; urgent emergency evaluation required.");
        map["2951-2"] = sodium;
        map["2947-0"] = sodium;

        map["777-3"] = new PanicBoundsSpec(30m, 1000m, "PANIC_SEVERE_THROMBOCYTOPENIA_PLT_LT_30", "PANIC_EXTREME_THROMBOCYTOSIS_PLT_GE_1000", "Critical thrombocytopenia (Platelets < 30 x 10^9/L): spontaneous hemorrhage risk; urgent evaluation required.", "Extreme thrombocytosis (Platelets >= 1000 x 10^9/L): thrombotic and bleeding risk; urgent evaluation required.");
        map["751-8"] = new PanicBoundsSpec(0.5m, null, "PANIC_SEVERE_NEUTROPENIA_ANC_LT_0_5", string.Empty, "Critical neutropenia (ANC < 0.5 x 10^9/L): any fever is a medical emergency requiring immediate hospital care.", string.Empty);
        map["17861-6"] = new PanicBoundsSpec(1.65m, 3.25m, "PANIC_HYPOCALCEMIA_LT_1_65_MMOL_L", "PANIC_HYPERCALCEMIA_GE_3_25_MMOL_L", "Critical hypocalcemia (< 1.65 mmol/L): tetany and arrhythmia risk; urgent emergency care required.", "Critical hypercalcemia (>= 3.25 mmol/L): hypercalcemic crisis risk; urgent medical evaluation required.");
        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private readonly record struct PanicBoundsSpec(
        decimal? CriticalLowBelow,
        decimal? CriticalHighAtOrAbove,
        string LowCode,
        string HighCode,
        string LowMessage,
        string HighMessage);
}
