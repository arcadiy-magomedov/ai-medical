using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Longitudinal;

namespace AiMedical.ClinicalEngine.Longitudinal;

/// <summary>
/// Qualified Reference Change Value (<c>RCV</c>) calculator with 3-state $[CV_{A,\min}, CV_{A,\max}]$ sensitivity
/// and multi-marker panel multiplicity gating (<c>SPEC-10</c> Part B.3, <c>H18</c>, <c>H19</c>, <c>M6</c>).
/// </summary>
public static class RcvCalculator
{
    private const decimal Z95 = 1.959963984540054m;
    private const decimal Z99 = 2.5758293035489004m;
    private const decimal Sqrt2 = 1.4142135623730950488016887242m;
    private const decimal AsymmetricCvThreshold = 0.15m;

    /// <summary>
    /// Evaluates the latest step change in a biomarker series against biological and analytical variation bounds.
    /// </summary>
    /// <param name="seriesId">Canonical <c>series_id</c>.</param>
    /// <param name="points">Chronological series observations.</param>
    /// <param name="isTargetedSingleMarker">Whether this query targets a single specific marker rather than unsolicited multi-panel screening.</param>
    /// <param name="bundle">Optional terminology bundle.</param>
    /// <returns>Deterministic <see cref="RcvEvaluationResult"/>.</returns>
    public static RcvEvaluationResult EvaluateLatestShift(
        string seriesId,
        IReadOnlyList<SeriesDataPoint> points,
        bool isTargetedSingleMarker = false,
        TerminologyBundle? bundle = null)
    {
        ArgumentNullException.ThrowIfNull(seriesId);
        ArgumentNullException.ThrowIfNull(points);

        List<SeriesDataPoint> uncensored =
        [
            .. points
                .Where(static p => string.IsNullOrEmpty(p.Comparator) && p.CanonicalValue > 0m)
                .OrderBy(static p => p.LocalDate)
                .ThenBy(static p => p.ObservedAtUtc),
        ];

        if (uncensored.Count < 2)
        {
            return Empty(RcvClassification.InsufficientPoints, "At least two positive uncensored points are required for RCV evaluation.");
        }

        SeriesDataPoint prev = uncensored[^2];
        SeriesDataPoint curr = uncensored[^1];
        bool hasTwoPointConfirm = uncensored.Count >= 3 && HasConsistentTwoStepExcursion(uncensored[^3], prev, curr);

        return EvaluatePair(seriesId, prev, curr, isTargetedSingleMarker, hasTwoPointConfirm, bundle);
    }

    /// <summary>
    /// Evaluates RCV between two specific comparable points or window medians.
    /// </summary>
    /// <param name="seriesId">Canonical <c>series_id</c>.</param>
    /// <param name="baseline">Earlier point.</param>
    /// <param name="followup">Later point.</param>
    /// <param name="isTargetedSingleMarker">True for single-marker queries; false for unsolicited multi-panel screening.</param>
    /// <param name="hasTwoPointDirectionalConfirmation">True when two consecutive shifts confirm the same direction.</param>
    /// <param name="bundle">Optional terminology bundle.</param>
    /// <returns>Qualified <see cref="RcvEvaluationResult"/>.</returns>
    public static RcvEvaluationResult EvaluatePair(
        string seriesId,
        SeriesDataPoint baseline,
        SeriesDataPoint followup,
        bool isTargetedSingleMarker = true,
        bool hasTwoPointDirectionalConfirmation = false,
        TerminologyBundle? bundle = null)
    {
        ArgumentNullException.ThrowIfNull(seriesId);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(followup);

        if (!string.IsNullOrEmpty(baseline.Comparator) || !string.IsNullOrEmpty(followup.Comparator) || baseline.CanonicalValue <= 0m || followup.CanonicalValue <= 0m)
        {
            return Empty(RcvClassification.InsufficientPoints, "Uncensored positive values are required for RCV calculation.");
        }

        string analyte = SetpointCalculator.ExtractAxisAnalyteFromSeriesId(seriesId);
        if (!string.Equals(baseline.MethodEquivalenceKey, followup.MethodEquivalenceKey, StringComparison.Ordinal)
            || SetpointCalculator.HasDiscordantReferenceBounds(baseline, followup))
        {
            return Empty(RcvClassification.UnverifiedCrossAssayShift, "unverified_cross_assay_shift: assay method or laboratory reference interval changed between readings.");
        }

        TerminologyBundle term = bundle ?? TerminologyBundle.Default;
        if (!term.TryGetBiologicalVariation(analyte, out BiologicalVariationEntry bio) || bio.CvAMinPercent <= 0m || bio.CvAMaxPercent <= 0m)
        {
            return Empty(RcvClassification.AnalyticalPrecisionUnknown, "analytical_precision_unknown: documented CV_A bounds are unavailable; never substituting CV_A = 0.");
        }

        return ComputeThreeStateRcv(baseline.CanonicalValue, followup.CanonicalValue, bio, isTargetedSingleMarker, hasTwoPointDirectionalConfirmation);
    }

    private static RcvEvaluationResult ComputeThreeStateRcv(
        decimal x1,
        decimal x2,
        BiologicalVariationEntry bio,
        bool isTargetedSingleMarker,
        bool hasTwoPointConfirm)
    {
        decimal relDelta = (x2 - x1) / x1;
        decimal cvi = bio.CvIPercent * 0.01m;
        decimal cvaMin = bio.CvAMinPercent * 0.01m;
        decimal cvaMax = bio.CvAMaxPercent * 0.01m;
        decimal cvTotalMax = DecimalMath.Sqrt((cvaMax * cvaMax) + (cvi * cvi));
        bool useLogNormal = cvTotalMax > AsymmetricCvThreshold || bio.IsLogNormal;

        (decimal optRise95, decimal optFall95) = ComputeBounds(cvi, cvaMin, Z95, useLogNormal);
        (decimal conRise95, decimal conFall95) = ComputeBounds(cvi, cvaMax, Z95, useLogNormal);
        (decimal conRise99, decimal conFall99) = ComputeBounds(cvi, cvaMax, Z99, useLogNormal);

        bool exceedsOpt95 = relDelta > optRise95 || relDelta < optFall95;
        bool exceedsCon95 = relDelta > conRise95 || relDelta < conFall95;
        bool exceedsCon99 = relDelta > conRise99 || relDelta < conFall99;

        RcvClassification cls = ClassifySensitivity(exceedsOpt95, exceedsCon95);
        bool passesMultiplicity = cls == RcvClassification.ExceedsConservativeRcv
            && (isTargetedSingleMarker || exceedsCon99 || hasTwoPointConfirm);

        string note = BuildQualificationNote(cls, passesMultiplicity, isTargetedSingleMarker);
        return new RcvEvaluationResult(
            Classification: cls,
            PassesPanelMultiplicityGate: passesMultiplicity,
            RelativeDeltaFraction: DecimalMath.Round(relDelta, 4),
            ConservativeRiseBound95: DecimalMath.Round(conRise95, 4),
            ConservativeFallBound95: DecimalMath.Round(conFall95, 4),
            OptimisticRiseBound95: DecimalMath.Round(optRise95, 4),
            OptimisticFallBound95: DecimalMath.Round(optFall95, 4),
            ConservativeRiseBound99: DecimalMath.Round(conRise99, 4),
            ConservativeFallBound99: DecimalMath.Round(conFall99, 4),
            UsedAsymmetricLogNormal: useLogNormal,
            QualificationNote: note);
    }

    private static (decimal Rise, decimal Fall) ComputeBounds(decimal cvi, decimal cva, decimal z, bool useLogNormal)
    {
        if (!useLogNormal)
        {
            decimal sym = z * Sqrt2 * DecimalMath.Sqrt((cva * cva) + (cvi * cvi));
            return (sym, -sym);
        }

        decimal sigmaLn = DecimalMath.Sqrt(DecimalMath.Ln(1m + (cva * cva) + (cvi * cvi)));
        decimal step = z * Sqrt2 * sigmaLn;
        return (DecimalMath.Exp(step) - 1m, DecimalMath.Exp(-step) - 1m);
    }

    private static RcvClassification ClassifySensitivity(bool exceedsOpt95, bool exceedsCon95)
    {
        if (exceedsCon95)
        {
            return RcvClassification.ExceedsConservativeRcv;
        }

        return exceedsOpt95 ? RcvClassification.BorderlineAssayDependent : RcvClassification.WithinExpectedVariation;
    }

    private static string BuildQualificationNote(RcvClassification cls, bool passesMultiplicity, bool isTargeted) =>
        cls switch
        {
            RcvClassification.ExceedsConservativeRcv when passesMultiplicity => "Exceeds conservative RCV bound (CV_A,max).",
            RcvClassification.ExceedsConservativeRcv when !isTargeted => "Exceeds 95% RCV but held back from unsolicited multi-panel alert pending 99% exceedance or 2-point confirmation.",
            RcvClassification.BorderlineAssayDependent => "Borderline shift: exceeds optimistic CV_A,min RCV but within conservative CV_A,max laboratory imprecision.",
            _ => "Within expected intra-individual biological and analytical variation.",
        };

    private static bool HasConsistentTwoStepExcursion(SeriesDataPoint p0, SeriesDataPoint p1, SeriesDataPoint p2)
    {
        decimal d1 = p1.CanonicalValue - p0.CanonicalValue;
        decimal d2 = p2.CanonicalValue - p1.CanonicalValue;
        return (d1 > 0m && d2 > 0m) || (d1 < 0m && d2 < 0m);
    }

    private static RcvEvaluationResult Empty(RcvClassification cls, string note) =>
        new(cls, false, null, null, null, null, null, null, null, false, note);
}
