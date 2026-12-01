using AiMedical.ClinicalEngine.Internal;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Calculators;

internal static class PediatricLmsCatalog
{
    public const string Citation =
        "Kuczmarski RJ, Ogden CL, Guo SS, et al. 2000 CDC Growth Charts for the United States: Methods and development. Vital Health Stat 11. 2002;(246):1-190; WHO Multicentre Growth Reference Study Group, WHO Child Growth Standards (2006); Hampl SE et al., AAP Clinical Practice Guideline for Obesity, Pediatrics 2023;151(2):e2022060640.";

    private const decimal ZScore95thPercentile = 1.6448536m;

    // WHO (0..23m) + CDC 2000 (24..216m) BMI-for-Age LMS knots (Months, L, M, S)
    private static readonly LmsKnot[] _maleKnots =
    [
        new(0m, -0.3053m, 13.4069m, 0.09292m),
        new(6m, -0.2512m, 17.3025m, 0.07991m),
        new(12m, -0.3833m, 16.8260m, 0.07768m),
        new(24m, -1.4187m, 16.5478m, 0.07994m),
        new(36m, -2.0205m, 15.9922m, 0.07577m),
        new(48m, -2.4783m, 15.6224m, 0.07314m),
        new(60m, -2.7350m, 15.4184m, 0.07207m),
        new(72m, -2.7286m, 15.3826m, 0.07257m),
        new(84m, -2.6710m, 15.4832m, 0.07582m),
        new(96m, -2.5647m, 15.7745m, 0.08190m),
        new(108m, -2.4357m, 16.1852m, 0.08941m),
        new(120m, -2.2995m, 16.6579m, 0.09725m),
        new(132m, -2.1642m, 17.2007m, 0.10465m),
        new(144m, -2.0365m, 17.8101m, 0.11099m),
        new(156m, -1.9225m, 18.4775m, 0.11579m),
        new(168m, -1.8273m, 19.1869m, 0.11874m),
        new(180m, -1.7547m, 19.9144m, 0.11974m),
        new(192m, -1.7072m, 20.6295m, 0.11891m),
        new(204m, -1.6857m, 21.3005m, 0.11663m),
        new(216m, -1.6897m, 21.9012m, 0.11351m),
    ];

    private static readonly LmsKnot[] _femaleKnots =
    [
        new(0m, -0.0631m, 13.3363m, 0.09247m),
        new(6m, -0.1302m, 16.9255m, 0.08258m),
        new(12m, -0.2687m, 16.3872m, 0.08059m),
        new(24m, -1.1660m, 16.3782m, 0.08172m),
        new(36m, -1.7892m, 15.7924m, 0.07918m),
        new(48m, -2.2345m, 15.4085m, 0.07857m),
        new(60m, -2.4770m, 15.2441m, 0.08037m),
        new(72m, -2.4952m, 15.2587m, 0.08462m),
        new(84m, -2.3991m, 15.4391m, 0.09101m),
        new(96m, -2.2470m, 15.7885m, 0.09896m),
        new(108m, -2.0833m, 16.2868m, 0.10767m),
        new(120m, -1.9336m, 16.8981m, 0.11622m),
        new(132m, -1.8091m, 17.5799m, 0.12374m),
        new(144m, -1.7131m, 18.2889m, 0.12953m),
        new(156m, -1.6447m, 18.9845m, 0.13318m),
        new(168m, -1.6009m, 19.6317m, 0.13457m),
        new(180m, -1.5781m, 20.2035m, 0.13389m),
        new(192m, -1.5729m, 20.6828m, 0.13163m),
        new(204m, -1.5825m, 21.0641m, 0.12852m),
        new(216m, -1.6048m, 21.3532m, 0.12551m),
    ];

    public static PediatricBmiZScoreResult EvaluatePediatricBmi(
        decimal bmi,
        ExactClinicalAge age,
        SexAtBirth sexAtBirth)
    {
        decimal exactMonths = (age.Years * 12m) + age.Months + (age.Days / 30.4375m);
        decimal clampedMonths = decimal.Clamp(exactMonths, 0m, 216m);
        var caveats = new List<string>();
        if (age.TotalDays < 730)
        {
            caveats.Add("INFANT_UNDER_24M_INTERPRET_WITH_RECUMBENT_LENGTH_STANDARD");
        }

        if (sexAtBirth == SexAtBirth.Intersex)
        {
            caveats.Add("SEX_SPECIFIC_LMS_AVERAGED_FOR_INTERSEX");
            PediatricBmiZScoreResult maleEval = EvaluateSingleSexLms(bmi, clampedMonths, _maleKnots, caveats);
            PediatricBmiZScoreResult femaleEval = EvaluateSingleSexLms(bmi, clampedMonths, _femaleKnots, caveats);
            decimal meanZ = DecimalMath.Round((maleEval.ZScore + femaleEval.ZScore) * 0.5m, 2);
            decimal meanPct = DecimalMath.Round(DecimalMath.StandardNormalCdf(meanZ) * 100m, 2);
            decimal meanPct95 = DecimalMath.Round((maleEval.PercentOf95thPercentile + femaleEval.PercentOf95thPercentile) * 0.5m, 1);
            return new PediatricBmiZScoreResult(
                DecimalMath.Round(bmi, 2),
                meanZ,
                meanPct,
                meanPct95,
                ClassifyPediatricPercentile(meanPct, meanPct95, bmi),
                maleEval.UsedModifiedTailExtrapolation || femaleEval.UsedModifiedTailExtrapolation,
                caveats);
        }

        LmsKnot[] knots = sexAtBirth == SexAtBirth.Male ? _maleKnots : _femaleKnots;
        return EvaluateSingleSexLms(bmi, clampedMonths, knots, caveats);
    }

    private static PediatricBmiZScoreResult EvaluateSingleSexLms(
        decimal bmi,
        decimal ageMonths,
        LmsKnot[] knots,
        List<string> caveats)
    {
        (decimal l, decimal m, decimal s) = InterpolateLms(ageMonths, knots);
        (decimal zScore, bool usedTail) = ComputeBoxCoxOrModifiedZScore(bmi, l, m, s);
        decimal percentile = DecimalMath.StandardNormalCdf(zScore) * 100m;
        decimal bmiAt95th = ComputeBmiAtZScore(ZScore95thPercentile, l, m, s);
        decimal pctOf95th = (bmi / bmiAt95th) * 100m;

        decimal roundedBmi = DecimalMath.Round(bmi, 2);
        decimal roundedZ = DecimalMath.Round(zScore, 2);
        decimal roundedPct = DecimalMath.Round(percentile, 2);
        decimal roundedPct95 = DecimalMath.Round(pctOf95th, 1);

        return new PediatricBmiZScoreResult(
            BmiKgPerM2: roundedBmi,
            ZScore: roundedZ,
            Percentile: roundedPct,
            PercentOf95thPercentile: roundedPct95,
            CategoryCode: ClassifyPediatricPercentile(roundedPct, roundedPct95, roundedBmi),
            UsedModifiedTailExtrapolation: usedTail,
            ClinicalCaveatCodes: caveats);
    }

    private static (decimal ZScore, bool UsedModifiedTail) ComputeBoxCoxOrModifiedZScore(
        decimal bmi,
        decimal l,
        decimal m,
        decimal s)
    {
        if (decimal.Abs(l) <= 0.0000001m)
        {
            return (DecimalMath.Ln(bmi / m) / s, false);
        }

        decimal upperCutoffBmi = ComputeBmiAtZScore(3m, l, m, s);
        if (bmi > upperCutoffBmi)
        {
            decimal bmiAtPlus2Sd = ComputeBmiAtZScore(2m, l, m, s);
            decimal sd23Pos = upperCutoffBmi - bmiAtPlus2Sd;
            return (3m + ((bmi - upperCutoffBmi) / sd23Pos), true);
        }

        decimal lowerCutoffBmi = ComputeBmiAtZScore(-3m, l, m, s);
        if (bmi < lowerCutoffBmi)
        {
            decimal bmiAtMinus2Sd = ComputeBmiAtZScore(-2m, l, m, s);
            decimal sd23Neg = bmiAtMinus2Sd - lowerCutoffBmi;
            return (-3m + ((bmi - lowerCutoffBmi) / sd23Neg), true);
        }

        decimal rawZ = (DecimalMath.Pow(bmi / m, l) - 1m) / (l * s);
        return (rawZ, false);
    }

    private static decimal ComputeBmiAtZScore(decimal z, decimal l, decimal m, decimal s)
    {
        if (decimal.Abs(l) <= 0.0000001m)
        {
            return m * DecimalMath.Exp(s * z);
        }

        decimal inner = 1m + (l * s * z);
        if (inner <= 0.01m)
        {
            inner = 0.01m;
        }

        return m * DecimalMath.Pow(inner, 1m / l);
    }

    private static (decimal L, decimal M, decimal S) InterpolateLms(decimal ageMonths, LmsKnot[] knots)
    {
        if (ageMonths <= knots[0].Months)
        {
            return (knots[0].L, knots[0].M, knots[0].S);
        }

        LmsKnot last = knots[^1];
        if (ageMonths >= last.Months)
        {
            return (last.L, last.M, last.S);
        }

        for (int index = 0; index < knots.Length - 1; index++)
        {
            LmsKnot left = knots[index];
            LmsKnot right = knots[index + 1];
            if (ageMonths >= left.Months && ageMonths <= right.Months)
            {
                decimal fraction = (ageMonths - left.Months) / (right.Months - left.Months);
                return (
                    left.L + (fraction * (right.L - left.L)),
                    left.M + (fraction * (right.M - left.M)),
                    left.S + (fraction * (right.S - left.S)));
            }
        }

        return (last.L, last.M, last.S);
    }

    private static string ClassifyPediatricPercentile(decimal percentile, decimal pctOf95th, decimal bmi)
    {
        if (percentile < 5.0m)
        {
            return "UNDERWEIGHT_LT_5TH";
        }

        if (percentile < 85.0m)
        {
            return "HEALTHY_WEIGHT_5TH_TO_85TH";
        }

        if (percentile < 95.0m)
        {
            return "OVERWEIGHT_85TH_TO_95TH";
        }

        if (pctOf95th >= 120.0m || bmi >= 35.0m)
        {
            return "SEVERE_OBESITY_GE_120PCT_OF_95TH";
        }

        return "OBESITY_GE_95TH";
    }

    private readonly record struct LmsKnot(decimal Months, decimal L, decimal M, decimal S);
}
