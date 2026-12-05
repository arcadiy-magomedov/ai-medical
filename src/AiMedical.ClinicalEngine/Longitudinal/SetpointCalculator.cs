using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Longitudinal;
using AiMedical.Domain.Standardization;

namespace AiMedical.ClinicalEngine.Longitudinal;

/// <summary>
/// Estimator-consistent Empirical-Bayes homeostatic <c>Setpoint</c> ($m_n$) and 95% predictive personalized
/// reference interval (<c>prRI</c>) calculator (<c>SPEC-10</c> Part B.1 &amp; B.2, <c>H19</c>–<c>H21</c>).
/// </summary>
public static class SetpointCalculator
{
    private const decimal Z95 = 1.959963984540054m;

    private static readonly string[] _immunoassaySensitiveStems =
    [
        "thyrotropin", "thyroxine", "triiodothyronine", "ferritin",
        "insulin", "troponin", "prostate specific ag", "parathyrin", "cortisol",
    ];

    /// <summary>
    /// Computes the personalized Empirical-Bayes <c>Setpoint</c> and 95% <c>prRI</c> for a biomarker series.
    /// </summary>
    /// <param name="seriesId">Canonical <c>series_id</c>.</param>
    /// <param name="points">Chronological series observations.</param>
    /// <param name="patientAgeYears">Patient age in years at evaluation (<c>&lt; 18</c> triggers developmental exclusion).</param>
    /// <param name="medications">Optional medication plans for therapeutic holdout gating.</param>
    /// <param name="bundle">Optional terminology bundle (defaults to <see cref="TerminologyBundle.Default"/>).</param>
    /// <returns>Deterministic <see cref="SetpointEvaluationResult"/>.</returns>
    public static SetpointEvaluationResult Evaluate(
        string seriesId,
        IReadOnlyList<SeriesDataPoint> points,
        int? patientAgeYears,
        IReadOnlyList<MedicationPlanRecord>? medications = null,
        TerminologyBundle? bundle = null)
    {
        ArgumentNullException.ThrowIfNull(seriesId);
        ArgumentNullException.ThrowIfNull(points);
        TerminologyBundle term = bundle ?? TerminologyBundle.Default;
        string unit = points.Count > 0 ? points[^1].CanonicalUnitUcum : string.Empty;

        if (patientAgeYears is < 18)
        {
            return EmptyResult(StationarityStatus.PediatricDevelopmentalExcluded, 0, unit, "Pediatric growth-driven trajectories (<18y) evaluate against age/sex Z-scores rather than stationary adult setpoints.");
        }

        string analyte = ExtractAxisAnalyteFromSeriesId(seriesId);
        if (!term.TryGetBiologicalVariation(analyte, out BiologicalVariationEntry bio) || !bio.HomeostaticEligible)
        {
            return EmptyResult(StationarityStatus.AnalyteNotHomeostatic, 0, unit, "Analyte is not eligible for stationary homeostatic setpoint modeling.");
        }

        List<SeriesDataPoint> uncensored = FilterUncensoredOrdered(points);
        if (uncensored.Count == 0)
        {
            return EmptyResult(StationarityStatus.InsufficientPoints, 0, bio.PopulationUnitUcum, "No uncensored numeric points available.");
        }

        if (MedicationStabilizationCatalog.EvaluateTherapeuticEpochs(analyte, uncensored[^1].LocalDate, medications, out string? activeDrug, out DateOnly epochFloor))
        {
            return EmptyResult(StationarityStatus.PostTreatmentStabilizationHoldout, 0, bio.PopulationUnitUcum, $"expected_therapeutic_transition: active stabilization window following '{activeDrug}'.");
        }

        List<decimal> steadyValues = ElectComparableSteadyStateDailyValues(uncensored, analyte, epochFloor);
        if (steadyValues.Count < 2)
        {
            return EmptyResult(StationarityStatus.InsufficientPoints, steadyValues.Count, bio.PopulationUnitUcum, "At least 2 steady-state uncensored daily points in a comparable assay epoch are required.");
        }

        return bio.IsLogNormal
            ? ComputeLogNormalEmpiricalBayes(steadyValues, bio)
            : ComputeNormalEmpiricalBayes(steadyValues, bio);
    }

    internal static string ExtractAxisAnalyteFromSeriesId(string seriesId)
    {
        if (!seriesId.StartsWith("loinc:", StringComparison.Ordinal))
        {
            return NameKeyFolder.ToLowerInvariantFast(seriesId);
        }

        string rest = seriesId[6..];
        int pipe = rest.IndexOf('|', StringComparison.Ordinal);
        string comp = pipe >= 0 ? rest[..pipe] : rest;
        int caret = comp.IndexOf('^', StringComparison.Ordinal);
        string stem = caret >= 0 ? comp[..caret] : comp;
        return NameKeyFolder.ToLowerInvariantFast(stem.Trim());
    }

    private static List<SeriesDataPoint> FilterUncensoredOrdered(IReadOnlyList<SeriesDataPoint> points) =>
    [
        .. points
            .Where(static p => string.IsNullOrEmpty(p.Comparator))
            .OrderBy(static p => p.LocalDate)
            .ThenBy(static p => p.ObservedAtUtc),
    ];

    private static List<decimal> ElectComparableSteadyStateDailyValues(
        List<SeriesDataPoint> uncensored,
        string analyte,
        DateOnly epochFloor)
    {
        SeriesDataPoint anchor = uncensored[^1];
        bool isImmuno = IsImmunoassayRangeSensitive(analyte);

        List<SeriesDataPoint> comparable = [];
        foreach (SeriesDataPoint p in uncensored)
        {
            if (p.IsAcuteEpisodeExcluded || p.LocalDate < epochFloor)
            {
                continue;
            }

            if (!string.Equals(p.MethodEquivalenceKey, anchor.MethodEquivalenceKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (isImmuno && HasDiscordantReferenceBounds(p, anchor))
            {
                continue;
            }

            comparable.Add(p);
        }

        return comparable
            .GroupBy(static p => p.LocalDate)
            .OrderBy(static g => g.Key)
            .Select(static g => MedianOf([.. g.Select(static x => x.CanonicalValue)]))
            .ToList();
    }

    private static bool IsImmunoassayRangeSensitive(string analyte) =>
        Array.Exists(_immunoassaySensitiveStems, stem => analyte.StartsWith(stem, StringComparison.Ordinal));

    internal static bool HasDiscordantReferenceBounds(SeriesDataPoint a, SeriesDataPoint b)
    {
        bool lowDiff = a.CanonicalRefLow is decimal al && b.CanonicalRefLow is decimal bl && decimal.Abs(al - bl) > (decimal.Max(0.01m, decimal.Abs(al)) * 0.08m);
        bool highDiff = a.CanonicalRefHigh is decimal ah && b.CanonicalRefHigh is decimal bh && decimal.Abs(ah - bh) > (decimal.Max(0.01m, decimal.Abs(ah)) * 0.08m);
        return lowDiff || highDiff;
    }

    private static SetpointEvaluationResult ComputeNormalEmpiricalBayes(List<decimal> values, BiologicalVariationEntry bio)
    {
        int n = values.Count;
        decimal mu0 = bio.PopulationCenterSi;
        decimal cvi = bio.CvIPercent * 0.01m;
        decimal cvg = bio.CvGPercent * 0.01m;
        decimal cvaMid = ((bio.CvAMinPercent + bio.CvAMaxPercent) * 0.5m) * 0.01m;
        decimal sigmaI = mu0 * cvi;
        decimal sigmaA = mu0 * cvaMid;
        decimal tau = mu0 * cvg;

        decimal s2 = (sigmaI * sigmaI) + (sigmaA * sigmaA);
        decimal tau2 = tau * tau;
        decimal invVn = (n / s2) + (1m / tau2);
        decimal vn = 1m / invVn;
        decimal wn = (n / s2) * vn;

        decimal yBar = values.Average();
        decimal mn = (wn * yBar) + ((1m - wn) * mu0);
        decimal halfWidth = Z95 * DecimalMath.Sqrt(s2 + vn);

        return new SetpointEvaluationResult(
            Status: StationarityStatus.EligibleStationary,
            SteadyStatePointCount: n,
            DistributionScale: "normal",
            PosteriorSetpoint: DecimalMath.Round(mn, 4),
            PrRiLow95: DecimalMath.Round(decimal.Max(0m, mn - halfWidth), 4),
            PrRiHigh95: DecimalMath.Round(mn + halfWidth, 4),
            ShrinkageWeight: DecimalMath.Round(wn, 4),
            WorkingScaleVarianceS2: DecimalMath.Round(s2, 6),
            WorkingScalePosteriorVarianceVn: DecimalMath.Round(vn, 6),
            CanonicalUnitUcum: bio.PopulationUnitUcum,
            QualificationNote: "Empirical-Bayes normal-scale homeostatic setpoint and 95% predictive prRI.");
    }

    private static SetpointEvaluationResult ComputeLogNormalEmpiricalBayes(List<decimal> values, BiologicalVariationEntry bio)
    {
        List<decimal> positive = [.. values.Where(static v => v > 0m)];
        if (positive.Count < 2 || bio.PopulationCenterSi <= 0m)
        {
            return EmptyResult(StationarityStatus.InsufficientPoints, positive.Count, bio.PopulationUnitUcum, "Log-normal setpoint requires at least 2 strictly positive steady-state readings.");
        }

        int n = positive.Count;
        decimal mu0 = DecimalMath.Ln(bio.PopulationCenterSi);
        decimal cvi = bio.CvIPercent * 0.01m;
        decimal cvg = bio.CvGPercent * 0.01m;
        decimal cvaMid = ((bio.CvAMinPercent + bio.CvAMaxPercent) * 0.5m) * 0.01m;
        decimal sigmaLnI2 = DecimalMath.Ln(1m + (cvi * cvi));
        decimal sigmaLnA2 = DecimalMath.Ln(1m + (cvaMid * cvaMid));
        decimal tauLn2 = DecimalMath.Ln(1m + (cvg * cvg));

        decimal s2 = sigmaLnI2 + sigmaLnA2;
        decimal invVn = (n / s2) + (1m / tauLn2);
        decimal vn = 1m / invVn;
        decimal wn = (n / s2) * vn;

        decimal sumLn = 0m;
        foreach (decimal x in positive)
        {
            sumLn += DecimalMath.Ln(x);
        }

        decimal yBar = sumLn / n;
        decimal mn = (wn * yBar) + ((1m - wn) * mu0);
        decimal halfWidth = Z95 * DecimalMath.Sqrt(s2 + vn);

        decimal setpoint = DecimalMath.Exp(mn);
        decimal prLow = DecimalMath.Exp(mn - halfWidth);
        decimal prHigh = DecimalMath.Exp(mn + halfWidth);

        return new SetpointEvaluationResult(
            Status: StationarityStatus.EligibleStationary,
            SteadyStatePointCount: n,
            DistributionScale: "lognormal",
            PosteriorSetpoint: DecimalMath.Round(setpoint, 4),
            PrRiLow95: DecimalMath.Round(prLow, 4),
            PrRiHigh95: DecimalMath.Round(prHigh, 4),
            ShrinkageWeight: DecimalMath.Round(wn, 4),
            WorkingScaleVarianceS2: DecimalMath.Round(s2, 6),
            WorkingScalePosteriorVarianceVn: DecimalMath.Round(vn, 6),
            CanonicalUnitUcum: bio.PopulationUnitUcum,
            QualificationNote: "Empirical-Bayes log-normal setpoint and strictly positive 95% predictive prRI.");
    }

    internal static decimal MedianOf(List<decimal> values)
    {
        values.Sort();
        int mid = values.Count / 2;
        return (values.Count & 1) == 1 ? values[mid] : (values[mid - 1] + values[mid]) * 0.5m;
    }

    private static SetpointEvaluationResult EmptyResult(StationarityStatus status, int count, string unit, string note) =>
        new(status, count, "none", null, null, null, null, null, null, unit, note);
}
