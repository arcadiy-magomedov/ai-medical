using System.Globalization;
using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.ClinicalEngine.Units;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Stateless, 100% deterministic clinical equations (<c>CKD-EPI 2021</c>, <c>Bedside Schwartz</c>, <c>BMI</c> &amp; WHO/CDC LMS <c>Z-score</c>, <c>HOMA-IR</c>, <c>Non-HDL-C</c>, <c>FIB-4</c>, <c>OLS</c> trends, pediatric <c>mg/kg</c> bounds, and assay interference detection) using exact <see cref="decimal"/> outputs.
/// </summary>
public static class ClinicalCalculators
{
    private const string CkdEpi2021Citation =
        "Inker LA, Eneanya ND, Coresh J, et al. New Creatinine- and Cystatin C-Based Equations to Estimate GFR without Race. N Engl J Med. 2021;385(19):1737-1749.";

    private const string BedsideSchwartzCitation =
        "Schwartz GJ, Muñoz A, Schneider MF, et al. New equations to estimate GFR in children with CKD (0.413 * height_cm / Scr_mg_dL). J Am Soc Nephrol. 2009;20(3):629-637.";

    private const string WhoAdultBmiCitation =
        "World Health Organization. Obesity: preventing and managing the global epidemic (WHO Technical Report Series 894); Ashwell M et al., Obes Rev. 2012;13(3):275-286.";

    private const string HomaIrCitation =
        "Matthews DR, Hosker JP, Rudenski AS, et al. Homeostasis model assessment: insulin resistance and beta-cell function from fasting plasma glucose and insulin concentrations in man. Diabetologia. 1985;28(7):412-419.";

    private const string NonHdlCitation =
        "Expert Panel on Integrated Guidelines for Cardiovascular Health and Risk Reduction in Children and Adolescents, Pediatrics. 2011;128(Suppl 5):S213-S256; Grundy SM et al., Circulation. 2019;139(25):e1082-e1143.";

    private const string Fib4Citation =
        "Sterling RK, Lissen E, Clumeck N, et al. Development of a simple noninvasive index to predict significant fibrosis (FIB-4). Hepatology. 2006;43(6):1317-1325; McPherson S et al., Gut. 2017;66(6):1129-1137.";

    private static readonly LoincCode _creatinineLoinc = new("2160-0");
    private static readonly LoincCode _glucoseLoinc = new("1558-6");
    private static readonly LoincCode _insulinLoinc = new("20448-7");
    private static readonly LoincCode _cholesterolLoinc = new("2093-3");

    /// <summary>
    /// Computes adult (<c>&gt;= 18y</c>) race-free 2021 CKD-EPI creatinine eGFR in <c>mL/min/1.73m^2</c> (<see cref="decimal"/>), rejecting pediatric patients.
    /// </summary>
    /// <param name="serumCreatinineMgDl">IDMS-standardized serum creatinine in <c>mg/dL</c>.</param>
    /// <param name="age">Patient's exact chronological age at specimen collection.</param>
    /// <param name="sexAtBirth">Patient's biological sex recorded at birth.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="EgfrCalculationResult"/>.</returns>
    public static CalculationOutcome<EgfrCalculationResult> ComputeAdultCkdEpi2021Egfr(
        decimal serumCreatinineMgDl,
        ExactClinicalAge age,
        SexAtBirth sexAtBirth) =>
        ComputeAdultCkdEpi2021Egfr(serumCreatinineMgDl, "mg/dL", age, sexAtBirth);

    /// <summary>
    /// Computes adult (<c>&gt;= 18y</c>) race-free 2021 CKD-EPI creatinine eGFR after normalizing <paramref name="unit"/> (<c>mg/dL</c> or <c>umol/L</c>).
    /// </summary>
    /// <param name="serumCreatinine">Serum creatinine value (<see cref="decimal"/>).</param>
    /// <param name="unit">Unit of <paramref name="serumCreatinine"/> (<c>mg/dL</c> or <c>umol/L</c>).</param>
    /// <param name="age">Patient's exact chronological age at specimen collection.</param>
    /// <param name="sexAtBirth">Patient's biological sex recorded at birth.</param>
    /// <param name="valueComparator">Relational comparator (must be <c>"="</c>).</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="EgfrCalculationResult"/>.</returns>
    public static CalculationOutcome<EgfrCalculationResult> ComputeAdultCkdEpi2021Egfr(
        decimal serumCreatinine,
        string unit,
        ExactClinicalAge age,
        SexAtBirth sexAtBirth,
        string valueComparator = "=")
    {
        ArgumentNullException.ThrowIfNull(age);
        string provenanceId = CalculationProvenance.ComputeId(
            "ckd-epi-2021",
            ("scr", CalculationProvenance.FormatDecimal(serumCreatinine)),
            ("unit", unit ?? string.Empty),
            ("ageY", age.Years.ToString(CultureInfo.InvariantCulture)),
            ("sex", sexAtBirth.ToString()),
            ("cmp", valueComparator));

        if (age.IsPediatric)
        {
            return CalculationOutcome.Failure<EgfrCalculationResult>(
                "ADULT_CKD_EPI_FORBIDDEN_IN_PEDIATRICS",
                "Adult 2021 CKD-EPI creatinine equation is invalid for patients under 18 years; use Pediatric Bedside Schwartz with standing height.",
                provenanceId,
                CkdEpi2021Citation);
        }

        if (!TryResolveCreatinineMgDl(serumCreatinine, unit, valueComparator, out decimal scrMgDl, out string? errorCode, out string? errorMessage))
        {
            return CalculationOutcome.Failure<EgfrCalculationResult>(errorCode!, errorMessage!, provenanceId, CkdEpi2021Citation);
        }

        var caveats = new List<string>();
        if (sexAtBirth == SexAtBirth.Intersex)
        {
            decimal femaleEgfr = EvaluateCkdEpi2021Core(scrMgDl, age.Years, isFemale: true);
            decimal maleEgfr = EvaluateCkdEpi2021Core(scrMgDl, age.Years, isFemale: false);
            decimal lowerBound = decimal.Min(femaleEgfr, maleEgfr);
            decimal upperBound = decimal.Max(femaleEgfr, maleEgfr);
            caveats.Add("INTERSEX_SEX_COEFFICIENT_ENVELOPE_REPORTED");
            return CalculationOutcome.Success(
                new EgfrCalculationResult(lowerBound, "CKD-EPI-2021", ClassifyKdigoGfrStage(lowerBound), upperBound, caveats),
                provenanceId,
                CkdEpi2021Citation);
        }

        decimal egfr = EvaluateCkdEpi2021Core(scrMgDl, age.Years, sexAtBirth == SexAtBirth.Female);
        return CalculationOutcome.Success(
            new EgfrCalculationResult(egfr, "CKD-EPI-2021", ClassifyKdigoGfrStage(egfr), null, caveats),
            provenanceId,
            CkdEpi2021Citation);
    }

    /// <summary>
    /// Computes pediatric (<c>1..17y</c>) CKiD Bedside Schwartz eGFR (<c>0.413 * heightCm / scrMgDl</c>), rejecting adult or infant (<c>&lt; 1y</c>) ages and missing/non-positive heights.
    /// </summary>
    /// <param name="heightCm">Standing height in centimeters (<c>&gt; 0m</c>).</param>
    /// <param name="serumCreatinineMgDl">Serum creatinine in <c>mg/dL</c> (<c>&gt; 0m</c>).</param>
    /// <param name="age">Patient's exact chronological age at specimen collection.</param>
    /// <param name="assayMethodology">Optional creatinine assay methodology.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="EgfrCalculationResult"/>.</returns>
    public static CalculationOutcome<EgfrCalculationResult> ComputePediatricBedsideSchwartzEgfr(
        decimal heightCm,
        decimal serumCreatinineMgDl,
        ExactClinicalAge age,
        AssayMethodology? assayMethodology = null) =>
        ComputePediatricBedsideSchwartzEgfr(heightCm, serumCreatinineMgDl, "mg/dL", age, null, assayMethodology);

    /// <summary>
    /// Computes pediatric (<c>1..17y</c>) CKiD Bedside Schwartz eGFR with unit normalization and anthropometry staleness verification.
    /// </summary>
    /// <param name="heightCm">Standing height in centimeters.</param>
    /// <param name="serumCreatinine">Serum creatinine value (<see cref="decimal"/>).</param>
    /// <param name="unit">Unit of <paramref name="serumCreatinine"/> (<c>mg/dL</c> or <c>umol/L</c>).</param>
    /// <param name="age">Patient's exact chronological age at specimen collection.</param>
    /// <param name="heightAgeAtSpecimen">Optional elapsed duration between height measurement and blood collection.</param>
    /// <param name="assayMethodology">Optional creatinine assay methodology.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="EgfrCalculationResult"/>.</returns>
    public static CalculationOutcome<EgfrCalculationResult> ComputePediatricBedsideSchwartzEgfr(
        decimal? heightCm,
        decimal serumCreatinine,
        string unit,
        ExactClinicalAge age,
        TimeSpan? heightAgeAtSpecimen = null,
        AssayMethodology? assayMethodology = null)
    {
        ArgumentNullException.ThrowIfNull(age);
        string provenanceId = CalculationProvenance.ComputeId(
            "bedside-schwartz-2009",
            ("heightCm", CalculationProvenance.FormatNullableDecimal(heightCm)),
            ("scr", CalculationProvenance.FormatDecimal(serumCreatinine)),
            ("unit", unit ?? string.Empty),
            ("ageDays", age.TotalDays.ToString(CultureInfo.InvariantCulture)));

        if (!age.IsPediatric)
        {
            return CalculationOutcome.Failure<EgfrCalculationResult>(
                "PEDIATRIC_SCHWARTZ_FORBIDDEN_IN_ADULTS",
                "Pediatric Bedside Schwartz equation applies only to patients under 18 years; use 2021 CKD-EPI for adults.",
                provenanceId,
                BedsideSchwartzCitation);
        }

        if (age.Years < 1)
        {
            return CalculationOutcome.Failure<EgfrCalculationResult>(
                "INFANT_UNDER_1Y_REQUIRES_NEONATAL_SPECIALIST_GFR",
                "Bedside Schwartz k = 0.413 is not validated in infants under 1 year due to rapid postnatal glomerular maturation.",
                provenanceId,
                BedsideSchwartzCitation);
        }

        if (!ValidateSchwartzHeight(heightCm, age.Years, heightAgeAtSpecimen, out string? heightErrCode, out string? heightErrMsg))
        {
            return CalculationOutcome.Failure<EgfrCalculationResult>(heightErrCode!, heightErrMsg!, provenanceId, BedsideSchwartzCitation);
        }

        if (!TryResolveCreatinineMgDl(serumCreatinine, unit, "=", out decimal scrMgDl, out string? scrErrCode, out string? scrErrMsg))
        {
            return CalculationOutcome.Failure<EgfrCalculationResult>(scrErrCode!, scrErrMsg!, provenanceId, BedsideSchwartzCitation);
        }

        decimal egfr = DecimalMath.Round((0.413m * heightCm!.Value) / scrMgDl, 2);
        var caveats = BuildSchwartzCaveats(age, assayMethodology);
        return CalculationOutcome.Success(
            new EgfrCalculationResult(egfr, "Bedside-Schwartz-2009", ClassifyKdigoGfrStage(egfr), null, caveats),
            provenanceId,
            BedsideSchwartzCitation);
    }

    /// <summary>
    /// Deterministically dispatches between Pediatric Bedside Schwartz (<c>&lt; 18y</c>) and Adult 2021 CKD-EPI (<c>&gt;= 18y</c>) using <paramref name="age"/>.
    /// </summary>
    /// <param name="serumCreatinine">Serum creatinine value (<see cref="decimal"/>).</param>
    /// <param name="unit">Unit of <paramref name="serumCreatinine"/> (<c>mg/dL</c> or <c>umol/L</c>).</param>
    /// <param name="age">Patient's exact chronological age at specimen collection.</param>
    /// <param name="sexAtBirth">Patient's biological sex recorded at birth.</param>
    /// <param name="heightCm">Standing height in centimeters (mandatory when <c>age.IsPediatric</c>).</param>
    /// <param name="heightAgeAtSpecimen">Optional elapsed duration between height measurement and specimen collection.</param>
    /// <param name="assayMethodology">Optional creatinine assay methodology.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="EgfrCalculationResult"/>.</returns>
    public static CalculationOutcome<EgfrCalculationResult> ComputeEgfrAuto(
        decimal serumCreatinine,
        string unit,
        ExactClinicalAge age,
        SexAtBirth sexAtBirth,
        decimal? heightCm = null,
        TimeSpan? heightAgeAtSpecimen = null,
        AssayMethodology? assayMethodology = null)
    {
        ArgumentNullException.ThrowIfNull(age);

        return age.IsPediatric
            ? ComputePediatricBedsideSchwartzEgfr(heightCm, serumCreatinine, unit, age, heightAgeAtSpecimen, assayMethodology)
            : ComputeAdultCkdEpi2021Egfr(serumCreatinine, unit, age, sexAtBirth);
    }

    /// <summary>
    /// Computes BMI (<c>kg / m^2</c>) in <see cref="decimal"/> precision, classifying WHO adult strata when <c>age &gt;= 18y</c> and deferring to age/sex LMS percentiles for pediatrics.
    /// </summary>
    /// <param name="weightKg">Body weight in kilograms (<c>0.3m..450m</c>).</param>
    /// <param name="heightCm">Standing height or length in centimeters (<c>20m..260m</c>).</param>
    /// <param name="age">Patient's exact chronological age at measurement.</param>
    /// <param name="waistCm">Optional waist circumference in centimeters (<c>20m..250m</c>).</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="BmiCalculationResult"/>.</returns>
    public static CalculationOutcome<BmiCalculationResult> ComputeBmi(
        decimal weightKg,
        decimal heightCm,
        ExactClinicalAge age,
        decimal? waistCm = null)
    {
        ArgumentNullException.ThrowIfNull(age);
        string provenanceId = CalculationProvenance.ComputeId(
            "bmi-kg-m2",
            ("weightKg", CalculationProvenance.FormatDecimal(weightKg)),
            ("heightCm", CalculationProvenance.FormatDecimal(heightCm)),
            ("ageDays", age.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("waistCm", CalculationProvenance.FormatNullableDecimal(waistCm)));

        if (!ValidateAnthropometricInputs(weightKg, heightCm, waistCm, out string? errorCode, out string? errorMessage))
        {
            return CalculationOutcome.Failure<BmiCalculationResult>(errorCode!, errorMessage!, provenanceId, WhoAdultBmiCitation);
        }

        decimal heightMeters = heightCm / 100m;
        decimal rawBmi = weightKg / (heightMeters * heightMeters);
        decimal roundedBmi = DecimalMath.Round(rawBmi, 2);
        decimal? waistToHeight = waistCm.HasValue ? DecimalMath.Round(waistCm.Value / heightCm, 3) : null;

        var caveats = new List<string>();
        string category;
        if (age.IsPediatric)
        {
            category = "PEDIATRIC_REQUIRES_AGE_SEX_PERCENTILE";
            caveats.Add("PEDIATRIC_BMI_MUST_USE_WHO_CDC_LMS_PERCENTILE");
        }
        else
        {
            category = ClassifyAdultWhoBmi(roundedBmi);
        }

        return CalculationOutcome.Success(
            new BmiCalculationResult(roundedBmi, category, waistToHeight, caveats),
            provenanceId,
            WhoAdultBmiCitation);
    }

    /// <summary>
    /// Computes pediatric (<c>&lt; 18y</c>) WHO/CDC Box-Cox LMS BMI-for-age Z-score, percentile, and AAP 95th-percentile ratio in <see cref="decimal"/> precision.
    /// </summary>
    /// <param name="weightKg">Body weight in kilograms.</param>
    /// <param name="heightCm">Standing stature or recumbent length in centimeters.</param>
    /// <param name="age">Patient's exact chronological age at measurement.</param>
    /// <param name="sexAtBirth">Patient's biological sex recorded at birth.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="PediatricBmiZScoreResult"/>.</returns>
    public static CalculationOutcome<PediatricBmiZScoreResult> ComputePediatricBmiZScore(
        decimal weightKg,
        decimal heightCm,
        ExactClinicalAge age,
        SexAtBirth sexAtBirth)
    {
        ArgumentNullException.ThrowIfNull(age);
        string provenanceId = CalculationProvenance.ComputeId(
            "pediatric-bmi-lms",
            ("weightKg", CalculationProvenance.FormatDecimal(weightKg)),
            ("heightCm", CalculationProvenance.FormatDecimal(heightCm)),
            ("ageDays", age.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("sex", sexAtBirth.ToString()));

        if (!age.IsPediatric)
        {
            return CalculationOutcome.Failure<PediatricBmiZScoreResult>(
                "PEDIATRIC_LMS_NOT_APPLICABLE_TO_ADULTS",
                "Pediatric WHO/CDC BMI-for-age Z-scores apply only to patients under 18 years; use adult BMI classifications for >= 18 years.",
                provenanceId,
                PediatricLmsCatalog.Citation);
        }

        if (!ValidateAnthropometricInputs(weightKg, heightCm, null, out string? errorCode, out string? errorMessage))
        {
            return CalculationOutcome.Failure<PediatricBmiZScoreResult>(errorCode!, errorMessage!, provenanceId, PediatricLmsCatalog.Citation);
        }

        decimal heightMeters = heightCm / 100m;
        decimal exactBmi = weightKg / (heightMeters * heightMeters);
        PediatricBmiZScoreResult result = PediatricLmsCatalog.EvaluatePediatricBmi(exactBmi, age, sexAtBirth);
        return CalculationOutcome.Success(result, provenanceId, PediatricLmsCatalog.Citation);
    }

    /// <summary>
    /// Computes <c>HOMA-IR</c> (<c>Glucose_mmol_L * Insulin_uIU_mL / 22.5</c>) from canonical fasting inputs.
    /// </summary>
    /// <param name="fastingGlucoseMmolPerL">Fasting plasma glucose in <c>mmol/L</c>.</param>
    /// <param name="fastingInsulinUiuPerMl">Fasting serum insulin in <c>uIU/mL</c>.</param>
    /// <param name="age">Patient's exact chronological age at specimen collection.</param>
    /// <param name="fastingStatus">Documented specimen fasting status.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="HomaIrResult"/>.</returns>
    public static CalculationOutcome<HomaIrResult> ComputeHomaIr(
        decimal fastingGlucoseMmolPerL,
        decimal fastingInsulinUiuPerMl,
        ExactClinicalAge age,
        FastingStatus fastingStatus = FastingStatus.Fasting) =>
        ComputeHomaIr(fastingGlucoseMmolPerL, "mmol/L", fastingInsulinUiuPerMl, "uIU/mL", age, fastingStatus);

    /// <summary>
    /// Computes <c>HOMA-IR</c> after normalizing glucose (<c>mmol/L</c> or <c>mg/dL</c>) and insulin (<c>uIU/mL</c>, <c>mIU/L</c>, or <c>pmol/L</c>) units and validating fasting state.
    /// </summary>
    /// <param name="fastingGlucose">Fasting glucose value (<see cref="decimal"/>).</param>
    /// <param name="glucoseUnit">Glucose unit (<c>mmol/L</c> or <c>mg/dL</c>).</param>
    /// <param name="fastingInsulin">Fasting insulin value (<see cref="decimal"/>).</param>
    /// <param name="insulinUnit">Insulin unit (<c>uIU/mL</c>, <c>mIU/L</c>, or <c>pmol/L</c>).</param>
    /// <param name="age">Patient's exact chronological age at specimen collection.</param>
    /// <param name="fastingStatus">Documented specimen fasting status.</param>
    /// <param name="valueComparator">Relational comparator (must be <c>"="</c>).</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="HomaIrResult"/>.</returns>
    public static CalculationOutcome<HomaIrResult> ComputeHomaIr(
        decimal fastingGlucose,
        string glucoseUnit,
        decimal fastingInsulin,
        string insulinUnit,
        ExactClinicalAge age,
        FastingStatus fastingStatus = FastingStatus.Fasting,
        string valueComparator = "=")
    {
        ArgumentNullException.ThrowIfNull(age);
        string provenanceId = CalculationProvenance.ComputeId(
            "homa-ir",
            ("glu", CalculationProvenance.FormatDecimal(fastingGlucose)),
            ("gluUnit", glucoseUnit ?? string.Empty),
            ("ins", CalculationProvenance.FormatDecimal(fastingInsulin)),
            ("insUnit", insulinUnit ?? string.Empty),
            ("fasting", fastingStatus.ToString()),
            ("ageDays", age.TotalDays.ToString(CultureInfo.InvariantCulture)));

        if (fastingStatus == FastingStatus.NonFasting)
        {
            return CalculationOutcome.Failure<HomaIrResult>("NON_FASTING_SPECIMEN_INVALID_FOR_HOMAIR", "HOMA-IR is invalid on non-fasting postprandial specimens.", provenanceId, HomaIrCitation);
        }

        if (!string.Equals(valueComparator, "=", StringComparison.Ordinal))
        {
            return CalculationOutcome.Failure<HomaIrResult>("CENSORED_INEQUALITY_INPUT", "HOMA-IR requires uncensored exact glucose and insulin measurements.", provenanceId, HomaIrCitation);
        }

        if (fastingGlucose <= 0m || fastingInsulin <= 0m)
        {
            return CalculationOutcome.Failure<HomaIrResult>("NON_POSITIVE_HOMAIR_INPUT", "Fasting glucose and insulin must be strictly positive.", provenanceId, HomaIrCitation);
        }

        CalculationOutcome<decimal> gluMmol = UcumUnitConverter.Convert(_glucoseLoinc, fastingGlucose, glucoseUnit ?? string.Empty, "mmol/L");
        CalculationOutcome<decimal> insUiu = UcumUnitConverter.Convert(_insulinLoinc, fastingInsulin, insulinUnit ?? string.Empty, "uIU/mL");
        if (!gluMmol.IsSuccess || !insUiu.IsSuccess)
        {
            return CalculationOutcome.Failure<HomaIrResult>(
                gluMmol.ErrorCode ?? insUiu.ErrorCode ?? "INCOMPATIBLE_ANALYTE_OR_UNIT",
                gluMmol.ErrorMessage ?? insUiu.ErrorMessage ?? "Incompatible glucose or insulin unit for HOMA-IR.",
                provenanceId,
                HomaIrCitation);
        }

        decimal homaIr = DecimalMath.Round((gluMmol.Value * insUiu.Value) / 22.5m, 2);
        var caveats = new List<string>();
        if (fastingStatus == FastingStatus.Unknown)
        {
            caveats.Add("UNCONFIRMED_FASTING_STATE");
        }

        if (age.IsPediatric)
        {
            caveats.Add("PEDIATRIC_PUBERTAL_HOMAIR_SHIFT");
        }

        return CalculationOutcome.Success(new HomaIrResult(homaIr, DecimalMath.Round(gluMmol.Value, 2), DecimalMath.Round(insUiu.Value, 2), caveats), provenanceId, HomaIrCitation);
    }

    /// <summary>
    /// Computes Non-HDL Cholesterol (<c>TC - HDL-C</c>) with NHLBI pediatric (<c>&lt; 18y</c>) vs adult atherogenic risk classification.
    /// </summary>
    /// <param name="totalCholesterol">Total cholesterol value (<see cref="decimal"/>).</param>
    /// <param name="hdlCholesterol">HDL cholesterol value (<see cref="decimal"/>).</param>
    /// <param name="unit">Shared lipid unit (<c>mmol/L</c> or <c>mg/dL</c>).</param>
    /// <param name="age">Patient's exact chronological age at specimen collection.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="NonHdlCholesterolResult"/>.</returns>
    public static CalculationOutcome<NonHdlCholesterolResult> ComputeNonHdlCholesterol(
        decimal totalCholesterol,
        decimal hdlCholesterol,
        string unit,
        ExactClinicalAge age)
    {
        ArgumentNullException.ThrowIfNull(age);
        string provenanceId = CalculationProvenance.ComputeId(
            "non-hdl-cholesterol",
            ("tc", CalculationProvenance.FormatDecimal(totalCholesterol)),
            ("hdl", CalculationProvenance.FormatDecimal(hdlCholesterol)),
            ("unit", unit ?? string.Empty),
            ("ageDays", age.TotalDays.ToString(CultureInfo.InvariantCulture)));

        if (totalCholesterol <= 0m || hdlCholesterol <= 0m)
        {
            return CalculationOutcome.Failure<NonHdlCholesterolResult>("NON_POSITIVE_LIPID_INPUT", "Total cholesterol and HDL cholesterol must be strictly positive.", provenanceId, NonHdlCitation);
        }

        if (totalCholesterol <= hdlCholesterol)
        {
            return CalculationOutcome.Failure<NonHdlCholesterolResult>("IMPLAUSIBLE_LIPID_PAIR_TC_LE_HDL", "Total cholesterol must exceed HDL cholesterol.", provenanceId, NonHdlCitation);
        }

        CalculationOutcome<decimal> tcMmol = UcumUnitConverter.Convert(_cholesterolLoinc, totalCholesterol, unit ?? string.Empty, "mmol/L");
        CalculationOutcome<decimal> hdlMmol = UcumUnitConverter.Convert(_cholesterolLoinc, hdlCholesterol, unit ?? string.Empty, "mmol/L");
        if (!tcMmol.IsSuccess || !hdlMmol.IsSuccess)
        {
            return CalculationOutcome.Failure<NonHdlCholesterolResult>(
                tcMmol.ErrorCode ?? hdlMmol.ErrorCode ?? "INCOMPATIBLE_ANALYTE_OR_UNIT",
                tcMmol.ErrorMessage ?? hdlMmol.ErrorMessage ?? "Incompatible cholesterol unit.",
                provenanceId,
                NonHdlCitation);
        }

        decimal nonHdlMmol = DecimalMath.Round(tcMmol.Value - hdlMmol.Value, 2);
        decimal nonHdlMgDl = DecimalMath.Round(nonHdlMmol * 38.67m, 1);
        string classification = ClassifyNonHdlCholesterol(nonHdlMmol, age.IsPediatric);
        return CalculationOutcome.Success(new NonHdlCholesterolResult(nonHdlMmol, nonHdlMgDl, classification, []), provenanceId, NonHdlCitation);
    }

    /// <summary>
    /// Computes the adult (<c>&gt;= 18y</c>) Fibrosis-4 (<c>FIB-4</c>) index (<c>Age * AST / (Platelets * sqrt(ALT))</c>), strictly rejecting pediatric patients (<c>&lt; 18y</c>) and noting reduced specificity/sensitivity under age 35.
    /// </summary>
    /// <param name="age">Patient's exact chronological age at specimen collection.</param>
    /// <param name="astUnitsPerL">AST catalytic activity in <c>U/L</c> (<c>&gt; 0m</c>).</param>
    /// <param name="altUnitsPerL">ALT catalytic activity in <c>U/L</c> (<c>&gt; 0m</c>).</param>
    /// <param name="platelets10E9PerL">Platelet count in <c>10*9/L</c> (<c>&gt; 0m</c>).</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="Fib4Result"/>.</returns>
    public static CalculationOutcome<Fib4Result> ComputeFib4Index(
        ExactClinicalAge age,
        decimal astUnitsPerL,
        decimal altUnitsPerL,
        decimal platelets10E9PerL)
    {
        ArgumentNullException.ThrowIfNull(age);
        string provenanceId = CalculationProvenance.ComputeId(
            "fib4-index",
            ("ageY", age.Years.ToString(CultureInfo.InvariantCulture)),
            ("ast", CalculationProvenance.FormatDecimal(astUnitsPerL)),
            ("alt", CalculationProvenance.FormatDecimal(altUnitsPerL)),
            ("plt", CalculationProvenance.FormatDecimal(platelets10E9PerL)));

        if (age.IsPediatric)
        {
            return CalculationOutcome.Failure<Fib4Result>(
                "FIB4_CONTRAINDICATED_IN_PEDIATRICS",
                "FIB-4 incorporates chronological age in the numerator and is strictly invalid in pediatric patients (< 18 years).",
                provenanceId,
                Fib4Citation);
        }

        if (astUnitsPerL <= 0m || altUnitsPerL <= 0m || platelets10E9PerL <= 0m)
        {
            return CalculationOutcome.Failure<Fib4Result>(
                "NON_POSITIVE_FIB4_INPUT",
                "AST, ALT, and platelet count must all be strictly positive to compute FIB-4.",
                provenanceId,
                Fib4Citation);
        }

        decimal fib4 = DecimalMath.Round((age.Years * astUnitsPerL) / (platelets10E9PerL * DecimalMath.Sqrt(altUnitsPerL)), 2);
        var caveats = new List<string>();
        if (age.Years < 35)
        {
            caveats.Add("FIB4_LOW_SENSITIVITY_UNDER_35Y");
        }
        else if (age.Years >= 65)
        {
            caveats.Add("FIB4_AGE_ADJUSTED_CUTOFF_OVER_65Y");
        }

        decimal lowCutoff = age.Years >= 65 ? 2.00m : 1.30m;
        string stage = ClassifyFib4Stage(fib4, lowCutoff);

        return CalculationOutcome.Success(new Fib4Result(fib4, stage, caveats), provenanceId, Fib4Citation);
    }

    /// <summary>
    /// Computes Ordinary Least Squares (<c>OLS</c>) daily/monthly/annualized slope, absolute delta, percent change, and clinical significance flags across a longitudinal observation series.
    /// </summary>
    /// <param name="observations">Quantitative observations (ordered chronologically during evaluation).</param>
    /// <param name="trendKind">Domain trend category controlling clinical-significance rules.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="LongitudinalTrendResult"/>.</returns>
    public static CalculationOutcome<LongitudinalTrendResult> ComputeLongitudinalTrend(
        IReadOnlyList<LongitudinalPointInput> observations,
        LongitudinalTrendKind trendKind = LongitudinalTrendKind.GenericBiomarker)
    {
        ArgumentNullException.ThrowIfNull(observations);

        string firstTs = observations.Count > 0 ? observations[0].TimestampUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) : "empty";
        string lastTs = observations.Count > 0 ? observations[^1].TimestampUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) : "empty";
        string provenanceId = CalculationProvenance.ComputeId(
            "longitudinal-ols-trend",
            ("count", observations.Count.ToString(CultureInfo.InvariantCulture)),
            ("kind", trendKind.ToString()),
            ("firstTs", firstTs),
            ("lastTs", lastTs));

        return LongitudinalTrendCalculatorCore.Compute(observations, trendKind, provenanceId);
    }

    /// <summary>
    /// Computes pediatric weight-based (<c>mg/kg</c>) single and daily dose bounds from the curated formulary, strictly capped at adult maximum ceilings and rejecting contraindicated pediatric agents.
    /// </summary>
    /// <param name="substanceKeyOrRxCui">Substance name or RxCUI (for example, <c>"paracetamol"</c>, <c>"161"</c>, <c>"ibuprofen"</c>, <c>"aspirin"</c>).</param>
    /// <param name="weightKg">Current patient weight in kilograms (<see cref="decimal"/>).</param>
    /// <param name="currentAge">Patient's current chronological age.</param>
    /// <param name="weightAge">Optional age of the weight measurement for staleness verification.</param>
    /// <param name="liquidConcentrationMgPerMl">Optional oral suspension concentration in <c>mg/mL</c>.</param>
    /// <param name="egfrMlMinPer173M2">Optional patient eGFR for renal dosing caution checks.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="PediatricDoseBoundsResult"/>.</returns>
    public static CalculationOutcome<PediatricDoseBoundsResult> ComputePediatricWeightBasedDoseBounds(
        string substanceKeyOrRxCui,
        decimal? weightKg,
        ExactClinicalAge currentAge,
        TimeSpan? weightAge = null,
        decimal? liquidConcentrationMgPerMl = null,
        decimal? egfrMlMinPer173M2 = null)
    {
        ArgumentNullException.ThrowIfNull(currentAge);
        string provenanceId = CalculationProvenance.ComputeId(
            "pediatric-mg-kg-bounds",
            ("agent", substanceKeyOrRxCui ?? string.Empty),
            ("weightKg", CalculationProvenance.FormatNullableDecimal(weightKg)),
            ("ageDays", currentAge.TotalDays.ToString(CultureInfo.InvariantCulture)));

        if (string.IsNullOrWhiteSpace(substanceKeyOrRxCui))
        {
            return CalculationOutcome.Failure<PediatricDoseBoundsResult>("MISSING_SUBSTANCE_IDENTIFIER", "Substance identifier or RxCUI is required.", provenanceId, PediatricFormularyCatalog.DefaultCitation);
        }

        if (!currentAge.IsPediatric)
        {
            return CalculationOutcome.Failure<PediatricDoseBoundsResult>("PATIENT_NOT_PEDIATRIC", "Pediatric mg/kg dosing bounds apply only to patients under 18 years.", provenanceId, PediatricFormularyCatalog.DefaultCitation);
        }

        if (PediatricFormularyCatalog.TryGetContraindication(substanceKeyOrRxCui, currentAge.Years, currentAge.TotalDays, out string contraCode, out string contraMsg))
        {
            return CalculationOutcome.Failure<PediatricDoseBoundsResult>(contraCode, contraMsg, provenanceId, PediatricFormularyCatalog.DefaultCitation);
        }

        if (!PediatricFormularyCatalog.TryGetDrugRule(substanceKeyOrRxCui, out PediatricDrugRule? rule) || rule is null)
        {
            return CalculationOutcome.Failure<PediatricDoseBoundsResult>(
                "UNREGISTERED_PEDIATRIC_FORMULARY_AGENT",
                string.Create(CultureInfo.InvariantCulture, $"Substance '{substanceKeyOrRxCui}' has no curated pediatric mg/kg safety envelope registered."),
                provenanceId,
                PediatricFormularyCatalog.DefaultCitation);
        }

        return ComputePediatricWeightBasedDoseBounds(rule, weightKg, currentAge, weightAge, liquidConcentrationMgPerMl, egfrMlMinPer173M2);
    }

    /// <summary>
    /// Computes pediatric weight-based (<c>mg/kg</c>) single and daily dose bounds against an explicit <see cref="PediatricDrugRule"/>, strictly clamping at <c>AdultMaxSingleDoseMg</c> and <c>AdultMaxDailyDoseMg</c>.
    /// </summary>
    /// <param name="drugRule">Validated <see cref="PediatricDrugRule"/>.</param>
    /// <param name="weightKg">Current patient weight in kilograms (<see cref="decimal"/>).</param>
    /// <param name="currentAge">Patient's current chronological age.</param>
    /// <param name="weightAge">Optional age of the weight measurement for staleness verification.</param>
    /// <param name="liquidConcentrationMgPerMl">Optional oral suspension concentration in <c>mg/mL</c>.</param>
    /// <param name="egfrMlMinPer173M2">Optional patient eGFR for renal dosing caution checks.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the <see cref="PediatricDoseBoundsResult"/>.</returns>
    public static CalculationOutcome<PediatricDoseBoundsResult> ComputePediatricWeightBasedDoseBounds(
        PediatricDrugRule drugRule,
        decimal? weightKg,
        ExactClinicalAge currentAge,
        TimeSpan? weightAge = null,
        decimal? liquidConcentrationMgPerMl = null,
        decimal? egfrMlMinPer173M2 = null)
    {
        ArgumentNullException.ThrowIfNull(drugRule);
        ArgumentNullException.ThrowIfNull(currentAge);

        string provenanceId = CalculationProvenance.ComputeId(
            "pediatric-mg-kg-rule",
            ("drug", drugRule.SubstanceKey),
            ("weightKg", CalculationProvenance.FormatNullableDecimal(weightKg)),
            ("ageDays", currentAge.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("conc", CalculationProvenance.FormatNullableDecimal(liquidConcentrationMgPerMl)));

        if (!ValidatePediatricDosingPreconditions(drugRule, weightKg, currentAge, weightAge, liquidConcentrationMgPerMl, out string? errorCode, out string? errorMessage))
        {
            return CalculationOutcome.Failure<PediatricDoseBoundsResult>(errorCode!, errorMessage!, provenanceId, drugRule.Citation);
        }

        decimal verifiedWeight = weightKg!.Value;
        decimal rawMinSingle = verifiedWeight * drugRule.MinMgPerKgPerDose;
        decimal rawMaxSingle = verifiedWeight * drugRule.MaxMgPerKgPerDose;
        decimal rawMaxDaily = verifiedWeight * drugRule.MaxMgPerKgPerDay;

        decimal cappedMinSingle = DecimalMath.Round(decimal.Min(rawMinSingle, drugRule.AdultMaxSingleDoseMg), 2);
        decimal cappedMaxSingle = DecimalMath.Round(decimal.Min(rawMaxSingle, drugRule.AdultMaxSingleDoseMg), 2);
        decimal cappedMaxDaily = DecimalMath.Round(decimal.Min(rawMaxDaily, drugRule.AdultMaxDailyDoseMg), 2);
        bool capped = rawMaxSingle > drugRule.AdultMaxSingleDoseMg || rawMaxDaily > drugRule.AdultMaxDailyDoseMg;

        decimal? volMinMl = liquidConcentrationMgPerMl.HasValue ? DecimalMath.Round(cappedMinSingle / liquidConcentrationMgPerMl.Value, 2) : null;
        decimal? volMaxMl = liquidConcentrationMgPerMl.HasValue ? DecimalMath.Round(cappedMaxSingle / liquidConcentrationMgPerMl.Value, 2) : null;

        var caveats = new List<string>();
        if (capped)
        {
            caveats.Add("CLAMPED_AT_ADULT_MAXIMUM_DOSE_CEILING");
        }

        if (drugRule.MinimumEgfrMlMinPer173M2.HasValue && egfrMlMinPer173M2.HasValue && egfrMlMinPer173M2.Value < drugRule.MinimumEgfrMlMinPer173M2.Value)
        {
            caveats.Add("RENAL_IMPAIRMENT_DOSE_ADJUSTMENT_REQUIRED");
        }

        return CalculationOutcome.Success(
            new PediatricDoseBoundsResult(drugRule.CanonicalNameEn, verifiedWeight, cappedMinSingle, cappedMaxSingle, cappedMaxDaily, volMinMl, volMaxMl, capped, caveats),
            provenanceId,
            drugRule.Citation);
    }

    /// <summary>
    /// Detects active medication and supplement washout overlaps (such as Biotin within 72h/168h prior to immunoassay blood draw for TSH, troponin, C-peptide, or steroid hormones).
    /// </summary>
    /// <param name="loincCode">Laboratory <see cref="LoincCode"/> being evaluated.</param>
    /// <param name="specimenCollectedAtUtc">UTC specimen collection timestamp.</param>
    /// <param name="regimens">Patient's recorded medication and supplement regimens.</param>
    /// <param name="assayMethodology">Optional analytical assay methodology.</param>
    /// <param name="patientEgfrMlMinPer173M2">Optional patient eGFR (extends biotin washout to 168h when <c>&lt; 60</c>).</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying detected <see cref="LabInterferenceAlert"/> entries.</returns>
    public static CalculationOutcome<IReadOnlyList<LabInterferenceAlert>> EvaluateLabInterferences(
        LoincCode loincCode,
        DateTimeOffset specimenCollectedAtUtc,
        IReadOnlyList<MedicationRegimenRecord> regimens,
        AssayMethodology? assayMethodology = null,
        decimal? patientEgfrMlMinPer173M2 = null)
    {
        ArgumentNullException.ThrowIfNull(loincCode);
        ArgumentNullException.ThrowIfNull(regimens);

        string provenanceId = CalculationProvenance.ComputeId(
            "lab-interferences",
            ("loinc", loincCode.Value),
            ("specimenUtc", specimenCollectedAtUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            ("regimenCount", regimens.Count.ToString(CultureInfo.InvariantCulture)),
            ("egfr", CalculationProvenance.FormatNullableDecimal(patientEgfrMlMinPer173M2)));

        IReadOnlyList<LabInterferenceAlert> alerts = LabInterferenceEvaluatorCore.Evaluate(
            loincCode,
            specimenCollectedAtUtc,
            assayMethodology,
            regimens,
            patientEgfrMlMinPer173M2);

        return CalculationOutcome.Success(alerts, provenanceId, LabInterferenceEvaluatorCore.Citation);
    }

    /// <summary>
    /// Detects active medication and supplement washout overlaps for a <see cref="LabObservationRecord"/>.
    /// </summary>
    /// <param name="observation">The laboratory observation record.</param>
    /// <param name="regimens">Patient's recorded medication and supplement regimens.</param>
    /// <param name="patientEgfrMlMinPer173M2">Optional patient eGFR.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying detected <see cref="LabInterferenceAlert"/> entries.</returns>
    public static CalculationOutcome<IReadOnlyList<LabInterferenceAlert>> EvaluateLabInterferences(
        LabObservationRecord observation,
        IReadOnlyList<MedicationRegimenRecord> regimens,
        decimal? patientEgfrMlMinPer173M2 = null)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ArgumentNullException.ThrowIfNull(regimens);

        if (observation.LoincCode is null)
        {
            string unmappedProvenance = CalculationProvenance.ComputeId(
                "lab-interferences",
                ("obsId", observation.ObservationId.ToString("D", CultureInfo.InvariantCulture)));
            return CalculationOutcome.Success<IReadOnlyList<LabInterferenceAlert>>([], unmappedProvenance, LabInterferenceEvaluatorCore.Citation);
        }

        return EvaluateLabInterferences(
            observation.LoincCode,
            observation.SpecimenCollectedAtUtc,
            regimens,
            observation.AssayMethodology,
            patientEgfrMlMinPer173M2);
    }

    private static decimal EvaluateCkdEpi2021Core(decimal scrMgDl, int ageYears, bool isFemale)
    {
        decimal kappa = isFemale ? 0.7m : 0.9m;
        decimal alpha = isFemale ? -0.241m : -0.302m;
        decimal sexFactor = isFemale ? 1.012m : 1.000m;

        decimal ratio = scrMgDl / kappa;
        decimal minTerm = DecimalMath.Pow(decimal.Min(ratio, 1.0m), alpha);
        decimal maxTerm = DecimalMath.Pow(decimal.Max(ratio, 1.0m), -1.200m);
        decimal ageTerm = DecimalMath.PowInt(0.9938m, ageYears);
        return DecimalMath.Round(142m * minTerm * maxTerm * ageTerm * sexFactor, 2);
    }

    private static bool TryResolveCreatinineMgDl(
        decimal serumCreatinine,
        string? unit,
        string valueComparator,
        out decimal scrMgDl,
        out string? errorCode,
        out string? errorMessage)
    {
        scrMgDl = 0m;
        errorCode = null;
        errorMessage = null;

        if (!string.Equals(valueComparator, "=", StringComparison.Ordinal))
        {
            errorCode = "CENSORED_INEQUALITY_INPUT";
            errorMessage = "eGFR equations require an exact uncensored serum creatinine concentration.";
            return false;
        }

        if (serumCreatinine <= 0m)
        {
            errorCode = "INVALID_SERUM_CREATININE_VALUE";
            errorMessage = "Serum creatinine must be strictly greater than zero.";
            return false;
        }

        CalculationOutcome<decimal> converted = UcumUnitConverter.Convert(_creatinineLoinc, serumCreatinine, unit ?? string.Empty, "mg/dL");
        if (!converted.IsSuccess || converted.Value <= 0m)
        {
            errorCode = converted.ErrorCode ?? "INCOMPATIBLE_CREATININE_UNIT";
            errorMessage = converted.ErrorMessage ?? "Serum creatinine unit must be mg/dL or umol/L.";
            return false;
        }

        scrMgDl = converted.Value;
        return true;
    }

    private static bool ValidateSchwartzHeight(
        decimal? heightCm,
        int ageYears,
        TimeSpan? heightAgeAtSpecimen,
        out string? errorCode,
        out string? errorMessage)
    {
        errorCode = null;
        errorMessage = null;

        if (!heightCm.HasValue || heightCm.Value <= 0m || heightCm.Value > 260m)
        {
            errorCode = "RECENT_HEIGHT_REQUIRED_FOR_SCHWARTZ_EGFR";
            errorMessage = "Standing height (cm > 0) is required to compute Pediatric Bedside Schwartz eGFR; adult CKD-EPI fallback is forbidden.";
            return false;
        }

        if (heightAgeAtSpecimen.HasValue)
        {
            int maxDays = ageYears < 12 ? 90 : 180;
            if (heightAgeAtSpecimen.Value.Duration() > TimeSpan.FromDays(maxDays))
            {
                errorCode = "STALE_HEIGHT_FOR_SCHWARTZ_EGFR";
                errorMessage = string.Create(CultureInfo.InvariantCulture, $"Standing height measurement exceeds the {maxDays}-day freshness limit for pediatric eGFR.");
                return false;
            }
        }

        return true;
    }

    private static List<string> BuildSchwartzCaveats(ExactClinicalAge age, AssayMethodology? assayMethodology)
    {
        var caveats = new List<string>();
        if (assayMethodology == AssayMethodology.JaffeCreatinine)
        {
            caveats.Add("JAFFE_ASSAY_OVERESTIMATES_SCR_IN_PEDIATRICS");
        }

        if (age.Years == 17)
        {
            caveats.Add("ADOLESCENT_ADULT_GFR_TRANSITION_WINDOW");
        }

        return caveats;
    }

    private static string ClassifyKdigoGfrStage(decimal egfr) =>
        egfr switch
        {
            >= 90m => "G1",
            >= 60m => "G2",
            >= 45m => "G3a",
            >= 30m => "G3b",
            >= 15m => "G4",
            _ => "G5",
        };

    private static bool ValidateAnthropometricInputs(
        decimal weightKg,
        decimal heightCm,
        decimal? waistCm,
        out string? errorCode,
        out string? errorMessage)
    {
        errorCode = null;
        errorMessage = null;

        if (weightKg is < 0.3m or > 450m)
        {
            errorCode = "INVALID_WEIGHT_KG";
            errorMessage = "Body weight must be within [0.3, 450.0] kg.";
            return false;
        }

        if (heightCm is < 20m or > 260m)
        {
            errorCode = "INVALID_HEIGHT_CM";
            errorMessage = "Height/length must be within [20.0, 260.0] cm.";
            return false;
        }

        if (waistCm.HasValue && waistCm.Value is < 20m or > 250m)
        {
            errorCode = "INVALID_WAIST_CM";
            errorMessage = "Waist circumference must be within [20.0, 250.0] cm.";
            return false;
        }

        return true;
    }

    private static string ClassifyAdultWhoBmi(decimal bmi) =>
        bmi switch
        {
            < 18.5m => "UNDERWEIGHT",
            < 25.0m => "NORMAL_WEIGHT",
            < 30.0m => "OVERWEIGHT",
            < 35.0m => "OBESITY_CLASS_I",
            < 40.0m => "OBESITY_CLASS_II",
            _ => "OBESITY_CLASS_III",
        };

    private static string ClassifyNonHdlCholesterol(decimal nonHdlMmol, bool isPediatric)
    {
        if (isPediatric)
        {
            return nonHdlMmol switch
            {
                < 3.10m => "PEDIATRIC_ACCEPTABLE_LT_120_MG_DL",
                < 3.75m => "PEDIATRIC_BORDERLINE_HIGH_120_144_MG_DL",
                _ => "PEDIATRIC_HIGH_GE_145_MG_DL",
            };
        }

        return nonHdlMmol switch
        {
            < 3.37m => "ADULT_DESIRABLE_LT_130_MG_DL",
            < 4.14m => "ADULT_NEAR_OPTIMAL_130_159_MG_DL",
            < 4.91m => "ADULT_BORDERLINE_HIGH_160_189_MG_DL",
            _ => "ADULT_HIGH_GE_190_MG_DL",
        };
    }

    private static bool ValidatePediatricDosingPreconditions(
        PediatricDrugRule drugRule,
        decimal? weightKg,
        ExactClinicalAge currentAge,
        TimeSpan? weightAge,
        decimal? liquidConcentrationMgPerMl,
        out string? errorCode,
        out string? errorMessage)
    {
        errorCode = null;
        errorMessage = null;

        if (!currentAge.IsPediatric)
        {
            errorCode = "PATIENT_NOT_PEDIATRIC";
            errorMessage = "Pediatric mg/kg dosing bounds apply only to patients under 18 years.";
            return false;
        }

        if (currentAge.TotalDays < drugRule.MinimumAgeDays)
        {
            errorCode = "PEDIATRIC_AGE_BELOW_DRUG_MINIMUM";
            errorMessage = string.Create(CultureInfo.InvariantCulture, $"{drugRule.CanonicalNameEn} requires minimum chronological age >= {drugRule.MinimumAgeDays} days.");
            return false;
        }

        if (!weightKg.HasValue || weightKg.Value <= 0m || weightKg.Value > 250m)
        {
            errorCode = "CURRENT_WEIGHT_REQUIRED_FOR_PEDIATRIC_MG_KG_SAFETY";
            errorMessage = "A positive verified body weight (kg) is mandatory before computing pediatric mg/kg dosing bounds.";
            return false;
        }

        if (weightAge.HasValue && IsWeightStaleForPediatricAge(currentAge, weightAge.Value))
        {
            errorCode = "STALE_WEIGHT_FOR_PEDIATRIC_DOSING";
            errorMessage = "Recorded body weight is stale relative to pediatric growth velocity; obtain a fresh weight measurement.";
            return false;
        }

        if (liquidConcentrationMgPerMl.HasValue && liquidConcentrationMgPerMl.Value <= 0m)
        {
            errorCode = "INVALID_LIQUID_CONCENTRATION_MG_PER_ML";
            errorMessage = "Liquid suspension concentration (mg/mL) must be strictly positive.";
            return false;
        }

        return true;
    }

    private static string ClassifyFib4Stage(decimal fib4, decimal lowCutoff)
    {
        if (fib4 < lowCutoff)
        {
            return "LOW_FIBROSIS_RISK";
        }

        return fib4 <= 2.67m ? "INDETERMINATE_FIBROSIS_RISK" : "HIGH_ADVANCED_FIBROSIS_RISK";
    }

    private static bool IsWeightStaleForPediatricAge(ExactClinicalAge age, TimeSpan weightAge)
    {
        int maxAllowedDays;
        if (age.TotalDays <= 28)
        {
            maxAllowedDays = 14;
        }
        else if (age.Years < 1)
        {
            maxAllowedDays = 30;
        }
        else if (age.Years < 6)
        {
            maxAllowedDays = 90;
        }
        else
        {
            maxAllowedDays = 180;
        }

        return weightAge.Duration() > TimeSpan.FromDays(maxAllowedDays);
    }
}
