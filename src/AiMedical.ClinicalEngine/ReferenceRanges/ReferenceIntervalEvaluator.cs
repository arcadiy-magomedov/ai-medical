using System.Collections.Frozen;
using System.Globalization;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.ClinicalEngine.Units;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.ReferenceRanges;

/// <summary>
/// Evaluates laboratory results prioritizing unit-matched lab-printed reference intervals and falling back to curated CALIPER pediatric and harmonized adult age/sex intervals.
/// </summary>
public static class ReferenceIntervalEvaluator
{
    private const string FormulaKey = "reference-interval-evaluator";

    private const string CaliperAndAdultCitation =
        "Colantonio DA, Kyriakopoulou L, Chan MK, et al. Closing the gaps in pediatric laboratory reference intervals: a CALIPER database of 40 biochemical markers in a healthy and multiethnic population of children. Clin Chem. 2012;58(5):854-868; Adeli K et al. Clin Chem. 2015;61(8):1049-1062; Rifai N et al., Tietz Textbook of Laboratory Medicine, 7th ed.";

    private static readonly FrozenSet<string> _abnormalQualitativeTokens = new[]
    {
        "POSITIVE", "REACTIVE", "DETECTED", "ABNORMAL", "PRESENT",
        "POZITIVNÍ", "POZITIVNI", "PROKÁZÁNO", "PROKAZANO",
        "ПОЛОЖИТЕЛЬНЫЙ", "ОБНАРУЖЕНО", "ВЫЯВЛЕНО",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> _normalQualitativeTokens = new[]
    {
        "NEGATIVE", "NON-REACTIVE", "NONREACTIVE", "NOT DETECTED", "NORMAL", "ABSENT", "NONE",
        "NEGATIVNÍ", "NEGATIVNI", "NEPROKÁZÁNO", "NEPROKAZANO",
        "ОТРИЦАТЕЛЬНЫЙ", "НЕ ОБНАРУЖЕНО", "НОРМА",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Evaluates a quantitative laboratory result against optional lab-printed bounds, age/sex-stratified reference intervals, and critical panic thresholds.
    /// </summary>
    /// <param name="loincCode">Validated <see cref="LoincCode"/>.</param>
    /// <param name="value">Numeric observation value (<see cref="decimal"/>).</param>
    /// <param name="unit">Unit string of <paramref name="value"/>.</param>
    /// <param name="ageAtObservation">Patient's exact chronological age at specimen collection.</param>
    /// <param name="sexAtBirth">Patient's biological sex recorded at birth.</param>
    /// <param name="labReferenceLow">Optional lab-printed lower limit in <paramref name="unit"/>.</param>
    /// <param name="labReferenceHigh">Optional lab-printed upper limit in <paramref name="unit"/>.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="ReferenceIntervalEvaluationResult"/>.</returns>
    public static CalculationOutcome<ReferenceIntervalEvaluationResult> Evaluate(
        LoincCode loincCode,
        decimal value,
        string unit,
        ExactClinicalAge ageAtObservation,
        SexAtBirth sexAtBirth,
        decimal? labReferenceLow = null,
        decimal? labReferenceHigh = null)
    {
        ArgumentNullException.ThrowIfNull(loincCode);
        ArgumentNullException.ThrowIfNull(ageAtObservation);

        return Evaluate(new ReferenceIntervalEvaluationInput(
            LoincCode: loincCode,
            NumericValue: value,
            Unit: unit,
            AgeAtObservation: ageAtObservation,
            SexAtBirth: sexAtBirth,
            LabReferenceLow: labReferenceLow,
            LabReferenceHigh: labReferenceHigh,
            LabReferenceUnit: unit));
    }

    /// <summary>
    /// Evaluates a <see cref="ReferenceIntervalEvaluationInput"/> following the Priority 1 (lab-printed) -&gt; Priority 2 (CALIPER pediatric / adult catalog) hierarchy.
    /// </summary>
    /// <param name="input">Structured evaluation input.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="ReferenceIntervalEvaluationResult"/>.</returns>
    public static CalculationOutcome<ReferenceIntervalEvaluationResult> Evaluate(ReferenceIntervalEvaluationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.AgeAtObservation is null)
        {
            throw new ArgumentException("AgeAtObservation cannot be null.", nameof(input));
        }

        string provenanceId = ComputeEvaluationProvenance(input);
        if (!input.NumericValue.HasValue)
        {
            return EvaluateQualitativeOnly(input.QualitativeValue, provenanceId);
        }

        if (input.NumericValue.Value < 0m)
        {
            return CalculationOutcome.Failure<ReferenceIntervalEvaluationResult>("NEGATIVE_ANALYTE_VALUE_INVALID", "Quantitative laboratory value cannot be negative.", provenanceId, CaliperAndAdultCitation);
        }

        if (input.LabReferenceLow.HasValue && input.LabReferenceHigh.HasValue && input.LabReferenceLow.Value > input.LabReferenceHigh.Value)
        {
            return CalculationOutcome.Failure<ReferenceIntervalEvaluationResult>("INVALID_REFERENCE_INTERVAL_BOUNDS", "Lower reference bound cannot exceed upper reference bound.", provenanceId, CaliperAndAdultCitation);
        }

        return EvaluateQuantitativeCore(input, provenanceId);
    }

    /// <summary>
    /// Evaluates a persisted or staged <see cref="LabObservationRecord"/> deterministically at <paramref name="ageAtObservation"/>.
    /// </summary>
    /// <param name="observation">The laboratory observation record.</param>
    /// <param name="ageAtObservation">Patient's exact chronological age on <see cref="LabObservationRecord.SpecimenCollectedAtUtc"/>.</param>
    /// <param name="sexAtBirth">Patient's biological sex recorded at birth.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="ReferenceIntervalEvaluationResult"/>.</returns>
    public static CalculationOutcome<ReferenceIntervalEvaluationResult> EvaluateObservation(
        LabObservationRecord observation,
        ExactClinicalAge ageAtObservation,
        SexAtBirth sexAtBirth)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ArgumentNullException.ThrowIfNull(ageAtObservation);

        decimal? numericInput = observation.NumericValueCanonical ?? observation.NumericValueRaw;
        string? unitInput = observation.CanonicalUcumUnit?.Value ?? observation.RawUnit;

        return Evaluate(new ReferenceIntervalEvaluationInput(
            LoincCode: observation.LoincCode,
            NumericValue: numericInput,
            Unit: unitInput,
            AgeAtObservation: ageAtObservation,
            SexAtBirth: sexAtBirth,
            LabReferenceLow: observation.LabReferenceRangeLow,
            LabReferenceHigh: observation.LabReferenceRangeHigh,
            LabReferenceUnit: unitInput,
            ValueComparator: observation.ValueComparator,
            QualitativeValue: observation.QualitativeValue));
    }

    private static CalculationOutcome<ReferenceIntervalEvaluationResult> EvaluateQuantitativeCore(
        ReferenceIntervalEvaluationInput input,
        string provenanceId)
    {
        var warnings = new List<string>();
        if (!TryCanonicalizeObservation(input, out decimal canonicalValue, out UcumUnit? canonicalUnit, out string? unitErrorCode, out string? unitErrorMessage))
        {
            return CalculationOutcome.Failure<ReferenceIntervalEvaluationResult>(
                unitErrorCode ?? "INCOMPATIBLE_ANALYTE_OR_UNIT",
                unitErrorMessage ?? "Incompatible unit for reference-interval evaluation.",
                provenanceId,
                CaliperAndAdultCitation);
        }

        (decimal? catalogLow, decimal? catalogHigh) = CuratedReferenceIntervalCatalog.LookupBounds(input.LoincCode, input.AgeAtObservation, input.SexAtBirth, warnings);
        (decimal? effectiveLow, decimal? effectiveHigh, ReferenceRangeSource source) = ResolveEffectiveRange(
            input,
            canonicalUnit,
            catalogLow,
            catalogHigh,
            warnings);

        LabAbnormalityClassification classification = ClassifyAgainstBounds(canonicalValue, input.ValueComparator, effectiveLow, effectiveHigh);
        (classification, bool isPanic, string? panicCode) = ApplyPanicOverride(input, canonicalValue, canonicalUnit, effectiveHigh, classification);

        return CalculationOutcome.Success(
            new ReferenceIntervalEvaluationResult(
                Classification: classification,
                RangeSource: source,
                CanonicalValue: canonicalValue,
                CanonicalUnit: canonicalUnit,
                EffectiveReferenceLow: effectiveLow,
                EffectiveReferenceHigh: effectiveHigh,
                CuratedFallbackLow: catalogLow,
                CuratedFallbackHigh: catalogHigh,
                IsCriticalPanic: isPanic,
                PanicCode: panicCode,
                WarningCodes: warnings),
            provenanceId,
            CaliperAndAdultCitation);
    }

    private static (decimal? Low, decimal? High, ReferenceRangeSource Source) ResolveEffectiveRange(
        ReferenceIntervalEvaluationInput input,
        UcumUnit? canonicalUnit,
        decimal? catalogLow,
        decimal? catalogHigh,
        List<string> warnings)
    {
        if (TryResolveLabPrintedBounds(input, canonicalUnit, warnings, out decimal? labLowCanonical, out decimal? labHighCanonical))
        {
            CheckAdultRangePrintedOnChild(input, labLowCanonical, labHighCanonical, catalogHigh, warnings);
            return (labLowCanonical, labHighCanonical, ReferenceRangeSource.LabPrinted);
        }

        if (catalogLow.HasValue || catalogHigh.HasValue)
        {
            ReferenceRangeSource fallbackSource = input.AgeAtObservation.IsPediatric
                ? ReferenceRangeSource.PediatricAgeSexFallback
                : ReferenceRangeSource.AdultSexFallback;
            return (catalogLow, catalogHigh, fallbackSource);
        }

        return (null, null, ReferenceRangeSource.QualitativeOrUnbounded);
    }

    private static (LabAbnormalityClassification Classification, bool IsPanic, string? PanicCode) ApplyPanicOverride(
        ReferenceIntervalEvaluationInput input,
        decimal canonicalValue,
        UcumUnit? canonicalUnit,
        decimal? effectiveHigh,
        LabAbnormalityClassification currentClassification)
    {
        if (input.LoincCode is null || canonicalUnit is null || !string.Equals(input.ValueComparator, "=", StringComparison.Ordinal))
        {
            return (currentClassification, false, null);
        }

        CalculationOutcome<PanicThresholdEvaluation> panicOutcome = ClinicalPanicThresholds.Evaluate(
            input.LoincCode,
            canonicalValue,
            canonicalUnit,
            input.AgeAtObservation,
            effectiveHigh);

        if (panicOutcome.IsSuccess && panicOutcome.Value is { IsCriticalPanic: true, Classification: not null } panic)
        {
            return (panic.Classification.Value, true, panic.PanicCode);
        }

        return (currentClassification, false, null);
    }

    private static string ComputeEvaluationProvenance(ReferenceIntervalEvaluationInput input) =>
        CalculationProvenance.ComputeId(
            FormulaKey,
            ("loinc", input.LoincCode?.Value ?? "unmapped"),
            ("val", CalculationProvenance.FormatNullableDecimal(input.NumericValue)),
            ("unit", input.Unit ?? string.Empty),
            ("cmp", input.ValueComparator),
            ("labLow", CalculationProvenance.FormatNullableDecimal(input.LabReferenceLow)),
            ("labHigh", CalculationProvenance.FormatNullableDecimal(input.LabReferenceHigh)),
            ("ageDays", input.AgeAtObservation.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("sex", input.SexAtBirth.ToString()));

    private static CalculationOutcome<ReferenceIntervalEvaluationResult> EvaluateQualitativeOnly(
        string? qualitativeValue,
        string provenanceId)
    {
        LabAbnormalityClassification classification = ClassifyQualitativeToken(qualitativeValue);
        return CalculationOutcome.Success(
            new ReferenceIntervalEvaluationResult(
                Classification: classification,
                RangeSource: ReferenceRangeSource.QualitativeOrUnbounded,
                CanonicalValue: null,
                CanonicalUnit: null,
                EffectiveReferenceLow: null,
                EffectiveReferenceHigh: null,
                CuratedFallbackLow: null,
                CuratedFallbackHigh: null,
                IsCriticalPanic: false,
                PanicCode: null,
                WarningCodes: []),
            provenanceId,
            CaliperAndAdultCitation);
    }

    private static LabAbnormalityClassification ClassifyQualitativeToken(string? qualitativeValue)
    {
        if (string.IsNullOrWhiteSpace(qualitativeValue))
        {
            return LabAbnormalityClassification.Indeterminate;
        }

        string normalized = qualitativeValue.Trim().ToUpperInvariant();
        if (_normalQualitativeTokens.Contains(normalized))
        {
            return LabAbnormalityClassification.Normal;
        }

        return _abnormalQualitativeTokens.Contains(normalized)
            ? LabAbnormalityClassification.AbnormalQualitative
            : LabAbnormalityClassification.Indeterminate;
    }

    private static bool TryCanonicalizeObservation(
        ReferenceIntervalEvaluationInput input,
        out decimal canonicalValue,
        out UcumUnit? canonicalUnit,
        out string? errorCode,
        out string? errorMessage)
    {
        canonicalValue = input.NumericValue!.Value;
        canonicalUnit = null;
        errorCode = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(input.Unit))
        {
            if (input.LoincCode is not null && CuratedReferenceIntervalCatalog.TryGetCanonicalUnit(input.LoincCode.Value, out string tableUnit))
            {
                canonicalUnit = new UcumUnit(tableUnit);
            }

            return true;
        }

        string normalizedRawUnit = UcumUnitConverter.NormalizeUnitToken(input.Unit);
        if (input.LoincCode is not null)
        {
            CalculationOutcome<CanonicalUnitValue> converted = UcumUnitConverter.ConvertToCanonical(input.LoincCode, input.NumericValue.Value, normalizedRawUnit);
            if (converted.IsSuccess && converted.Value is not null)
            {
                canonicalValue = converted.Value.Value;
                canonicalUnit = converted.Value.CanonicalUnit;
                return true;
            }

            if (!string.Equals(converted.ErrorCode, "UNSUPPORTED_ANALYTE_LOINC", StringComparison.Ordinal))
            {
                errorCode = converted.ErrorCode;
                errorMessage = converted.ErrorMessage;
                return false;
            }
        }

        canonicalUnit = UcumUnit.TryParse(normalizedRawUnit, out UcumUnit? parsedUnit) ? parsedUnit : null;
        return true;
    }

    private static bool TryResolveLabPrintedBounds(
        ReferenceIntervalEvaluationInput input,
        UcumUnit? canonicalUnit,
        List<string> warnings,
        out decimal? labLowCanonical,
        out decimal? labHighCanonical)
    {
        labLowCanonical = null;
        labHighCanonical = null;

        if (!input.LabReferenceLow.HasValue && !input.LabReferenceHigh.HasValue)
        {
            return false;
        }

        string? rangeUnit = ResolvePrintedRangeUnit(input, canonicalUnit);
        if (canonicalUnit is null || string.IsNullOrWhiteSpace(rangeUnit) || string.Equals(rangeUnit, canonicalUnit.Value, StringComparison.Ordinal))
        {
            labLowCanonical = input.LabReferenceLow;
            labHighCanonical = input.LabReferenceHigh;
            return true;
        }

        if (input.LoincCode is null)
        {
            warnings.Add("LAB_PRINTED_RANGE_UNIT_MISMATCH_IGNORED");
            return false;
        }

        return TryConvertPrintedBoundsToCanonical(input.LoincCode, input.LabReferenceLow, input.LabReferenceHigh, rangeUnit, canonicalUnit.Value, warnings, out labLowCanonical, out labHighCanonical);
    }

    private static bool TryConvertPrintedBoundsToCanonical(
        LoincCode loincCode,
        decimal? rawLow,
        decimal? rawHigh,
        string rangeUnit,
        string canonicalUnit,
        List<string> warnings,
        out decimal? lowCanonical,
        out decimal? highCanonical)
    {
        lowCanonical = null;
        highCanonical = null;

        if (rawLow.HasValue)
        {
            CalculationOutcome<decimal> lowConv = UcumUnitConverter.Convert(loincCode, rawLow.Value, rangeUnit, canonicalUnit);
            if (!lowConv.IsSuccess)
            {
                warnings.Add("LAB_PRINTED_RANGE_UNIT_MISMATCH_IGNORED");
                return false;
            }

            lowCanonical = lowConv.Value;
        }

        if (rawHigh.HasValue)
        {
            CalculationOutcome<decimal> highConv = UcumUnitConverter.Convert(loincCode, rawHigh.Value, rangeUnit, canonicalUnit);
            if (!highConv.IsSuccess)
            {
                lowCanonical = null;
                warnings.Add("LAB_PRINTED_RANGE_UNIT_MISMATCH_IGNORED");
                return false;
            }

            highCanonical = highConv.Value;
        }

        return true;
    }

    private static string? ResolvePrintedRangeUnit(ReferenceIntervalEvaluationInput input, UcumUnit? canonicalUnit)
    {
        if (!string.IsNullOrWhiteSpace(input.LabReferenceUnit))
        {
            return UcumUnitConverter.NormalizeUnitToken(input.LabReferenceUnit);
        }

        if (!string.IsNullOrWhiteSpace(input.Unit))
        {
            return UcumUnitConverter.NormalizeUnitToken(input.Unit);
        }

        return canonicalUnit?.Value;
    }

    private static void CheckAdultRangePrintedOnChild(
        ReferenceIntervalEvaluationInput input,
        decimal? labLow,
        decimal? labHigh,
        decimal? pediatricHigh,
        List<string> warnings)
    {
        if (!input.AgeAtObservation.IsPediatric || input.LoincCode is null)
        {
            return;
        }

        var adultProbeAge = new ExactClinicalAge(30, 0, 0, 10957, PediatricStratum.Adult);
        (decimal? adultLow, decimal? adultHigh) = CuratedReferenceIntervalCatalog.LookupBounds(input.LoincCode, adultProbeAge, input.SexAtBirth, []);

        if (!labHigh.HasValue || !adultHigh.HasValue || !pediatricHigh.HasValue || adultHigh.Value <= 0m || pediatricHigh.Value <= 0m)
        {
            return;
        }

        decimal adultHighDiffRatio = decimal.Abs(labHigh.Value - adultHigh.Value) / adultHigh.Value;
        decimal pediatricDivergenceRatio = decimal.Abs(pediatricHigh.Value - labHigh.Value) / pediatricHigh.Value;
        bool lowMatchesAdult = !labLow.HasValue || !adultLow.HasValue || adultLow.Value <= 0m
            || (decimal.Abs(labLow.Value - adultLow.Value) / adultLow.Value) <= 0.10m;

        if (adultHighDiffRatio <= 0.05m && lowMatchesAdult && pediatricDivergenceRatio > 0.35m)
        {
            warnings.Add("SUSPECTED_ADULT_REFERENCE_RANGE_ON_PEDIATRIC_SPECIMEN");
        }
    }

    private static LabAbnormalityClassification ClassifyAgainstBounds(
        decimal value,
        string comparator,
        decimal? low,
        decimal? high)
    {
        if (!low.HasValue && !high.HasValue)
        {
            return LabAbnormalityClassification.Indeterminate;
        }

        return comparator switch
        {
            "=" or "" => ClassifyExactValue(value, low, high),
            "<" or "<=" => ClassifyUpperBoundedInequality(value, comparator, low, high),
            ">" or ">=" => ClassifyLowerBoundedInequality(value, comparator, low, high),
            _ => LabAbnormalityClassification.Indeterminate,
        };
    }

    private static LabAbnormalityClassification ClassifyExactValue(decimal value, decimal? low, decimal? high)
    {
        if (low.HasValue && value < low.Value)
        {
            return LabAbnormalityClassification.Low;
        }

        if (high.HasValue && value > high.Value)
        {
            return LabAbnormalityClassification.High;
        }

        return LabAbnormalityClassification.Normal;
    }

    private static LabAbnormalityClassification ClassifyUpperBoundedInequality(
        decimal threshold,
        string comparator,
        decimal? low,
        decimal? high)
    {
        bool strictlyLess = string.Equals(comparator, "<", StringComparison.Ordinal);
        if (low.HasValue && (threshold < low.Value || (strictlyLess && threshold == low.Value)))
        {
            return LabAbnormalityClassification.Low;
        }

        if ((!low.HasValue || low.Value <= 0m) && high.HasValue && threshold <= high.Value)
        {
            return LabAbnormalityClassification.Normal;
        }

        return LabAbnormalityClassification.Indeterminate;
    }

    private static LabAbnormalityClassification ClassifyLowerBoundedInequality(
        decimal threshold,
        string comparator,
        decimal? low,
        decimal? high)
    {
        bool strictlyGreater = string.Equals(comparator, ">", StringComparison.Ordinal);
        if (high.HasValue && (threshold > high.Value || (strictlyGreater && threshold == high.Value)))
        {
            return LabAbnormalityClassification.High;
        }

        if (!high.HasValue && low.HasValue && threshold >= low.Value)
        {
            return LabAbnormalityClassification.Normal;
        }

        return LabAbnormalityClassification.Indeterminate;
    }
}
