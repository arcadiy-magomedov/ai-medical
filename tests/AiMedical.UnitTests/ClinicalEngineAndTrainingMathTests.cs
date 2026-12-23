using AiMedical.ClinicalEngine.Calculators;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.ClinicalEngine.Units;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace AiMedical.UnitTests;

[Trait("Tier", "Unit")]
public sealed class ClinicalEngineAndTrainingMathTests
{
    [Theory]
    [InlineData("2345-7", 5.50, "mmol/L", "mg/dL", 99.09)]
    [InlineData("2345-7", 7.00, "mmol/L", "mg/dL", 126.11)]
    [InlineData("4548-4", 53.00, "mmol/mol", "%", 7.00)]
    [InlineData("59261-8", 39.00, "mmol/mol", "%", 5.72)]
    [InlineData("2160-0", 88.42, "µmol/L", "mg/dL", 1.00)]
    [InlineData("2160-0", 132.63, "мкмоль/л", "mg/dL", 1.50)]
    [InlineData("1975-2", 17.104, "umol/L", "mg/dL", 1.00)]
    [InlineData("1975-2", 342.08, "μmol/L", "mg/dL", 20.00)]
    [InlineData("13457-7", 2.59, "mmol/L", "mg/dL", 100.16)]
    [InlineData("1742-6", 0.50, "ukat/L", "U/L", 30.00)]
    [InlineData("6768-6", 4.80, "µkat/L", "U/L", 288.00)]
    public void UcumUnitConverter_BidirectionalRoundTrips_PreservePrecision(
        string loinc,
        double rawInput,
        string sourceUnit,
        string targetUnit,
        double expectedForward)
    {
        var loincCode = new LoincCode(loinc);
        decimal input = (decimal)rawInput;
        decimal expected = (decimal)expectedForward;

        CalculationOutcome<decimal> forward = UcumUnitConverter.Convert(loincCode, input, sourceUnit, targetUnit);
        Assert.True(forward.IsSuccess, forward.ErrorMessage);
        Assert.InRange(decimal.Abs(forward.Value - expected), 0m, 0.05m);

        CalculationOutcome<decimal> reverse = UcumUnitConverter.Convert(loincCode, forward.Value, fromUnit: targetUnit, toUnit: sourceUnit);
        Assert.True(reverse.IsSuccess, reverse.ErrorMessage);

        decimal tolerance = string.Equals(sourceUnit, "mmol/mol", StringComparison.Ordinal) ? 0.05m : decimal.Max(0.001m, input * 0.0005m);
        Assert.InRange(decimal.Abs(reverse.Value - input), 0m, tolerance);
    }

    [Fact]
    public void UcumUnitConverter_HbA1cDelta_CancelsAffineIntercept_AndRejectsIncompatibleDimensions()
    {
        var hba1cLoinc = new LoincCode("4548-4");
        CalculationOutcome<decimal> deltaOutcome = UcumUnitConverter.ConvertDelta(hba1cLoinc, 10.93m, "mmol/mol", "%");
        Assert.True(deltaOutcome.IsSuccess);
        Assert.InRange(decimal.Abs(deltaOutcome.Value - 1.00m), 0m, 0.01m);

        var glucoseLoinc = new LoincCode("2345-7");
        CalculationOutcome<decimal> invalidUnit = UcumUnitConverter.Convert(glucoseLoinc, 5.5m, "mmol/mol", "mg/dL");
        Assert.False(invalidUnit.IsSuccess);
        Assert.Equal("INCOMPATIBLE_ANALYTE_OR_UNIT", invalidUnit.ErrorCode);

        Assert.True(UcumUnitConverter.TryParseLocalizedNumeric("4,85", out string eqCmp, out decimal parsedComma));
        Assert.Equal("=", eqCmp);
        Assert.Equal(4.85m, parsedComma);

        Assert.True(UcumUnitConverter.TryParseLocalizedNumeric("< 0,05", out string ltCmp, out decimal parsedCensored));
        Assert.Equal("<", ltCmp);
        Assert.Equal(0.05m, parsedCensored);
    }

    [Fact]
    public void EighteenthBirthdayBoundary_MinusOneDay_EnforcesBedsideSchwartz_AndRejectsAdultEquations()
    {
        var dob = new DateOnly(2008, 11, 30);
        var fakeClock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));

        ExactClinicalAge ageMinusOneDay = ExactClinicalAge.FromBirthDate(dob, fakeClock.GetUtcNow());
        Assert.True(ageMinusOneDay.IsPediatric);
        Assert.Equal(17, ageMinusOneDay.Years);

        CalculationOutcome<EgfrCalculationResult> schwartzAt17 = ClinicalCalculators.ComputeEgfrAuto(
            0.70m, "mg/dL", ageMinusOneDay, SexAtBirth.Female, heightCm: 165.0m, heightAgeAtSpecimen: TimeSpan.FromDays(14));
        Assert.True(schwartzAt17.IsSuccess);
        Assert.Equal("Bedside-Schwartz-2009", schwartzAt17.Value!.EquationUsed);
        Assert.InRange(decimal.Abs(schwartzAt17.Value.EgfrMlMinPer173M2 - 97.35m), 0m, 0.05m);

        CalculationOutcome<EgfrCalculationResult> missingHeight = ClinicalCalculators.ComputeEgfrAuto(
            0.70m, "mg/dL", ageMinusOneDay, SexAtBirth.Female, heightCm: null);
        Assert.False(missingHeight.IsSuccess);

        CalculationOutcome<EgfrCalculationResult> forbiddenCkdEpi = ClinicalCalculators.ComputeAdultCkdEpi2021Egfr(
            0.70m, ageMinusOneDay, SexAtBirth.Female);
        Assert.False(forbiddenCkdEpi.IsSuccess);
        Assert.Equal("ADULT_CKD_EPI_FORBIDDEN_IN_PEDIATRICS", forbiddenCkdEpi.ErrorCode);

        CalculationOutcome<Fib4Result> forbiddenFib4 = ClinicalCalculators.ComputeFib4Index(ageMinusOneDay, 28m, 24m, 250m);
        Assert.False(forbiddenFib4.IsSuccess);
        Assert.Equal("FIB4_CONTRAINDICATED_IN_PEDIATRICS", forbiddenFib4.ErrorCode);
    }

    [Fact]
    public void EighteenthBirthdayBoundary_ExactBirthday_SwitchesToRaceFreeCkdEpi2021()
    {
        var dob = new DateOnly(2008, 11, 30);
        var fakeClock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        fakeClock.Advance(TimeSpan.FromDays(1));

        ExactClinicalAge exactEighteen = ExactClinicalAge.FromBirthDate(dob, fakeClock.GetUtcNow());
        Assert.False(exactEighteen.IsPediatric);
        Assert.Equal(18, exactEighteen.Years);
        Assert.Equal(ClinicalMode.Adult, exactEighteen.Mode);

        CalculationOutcome<EgfrCalculationResult> ckdEpiAt18 = ClinicalCalculators.ComputeEgfrAuto(
            0.70m, "mg/dL", exactEighteen, SexAtBirth.Female);
        Assert.True(ckdEpiAt18.IsSuccess);
        Assert.Equal("CKD-EPI-2021", ckdEpiAt18.Value!.EquationUsed);
        Assert.InRange(decimal.Abs(ckdEpiAt18.Value.EgfrMlMinPer173M2 - 128.48m), 0m, 0.05m);

        ExactClinicalAge age65 = ExactClinicalAge.FromBirthDate(new DateOnly(1961, 11, 30), fakeClock.GetUtcNow());
        CalculationOutcome<EgfrCalculationResult> ckdEpi65 = ClinicalCalculators.ComputeAdultCkdEpi2021Egfr(
            132.63m, "µmol/L", age65, SexAtBirth.Male);
        Assert.True(ckdEpi65.IsSuccess);
        Assert.InRange(decimal.Abs(ckdEpi65.Value!.EgfrMlMinPer173M2 - 51.35m), 0m, 0.05m);
    }

    [Fact]
    public void PediatricCaliperIntervals_LmsBmiZScore_AndAdultCappedDosing_Verified()
    {
        var evalDate = new DateOnly(2026, 11, 30);
        ExactClinicalAge child9y = ExactClinicalAge.FromBirthDate(new DateOnly(2017, 11, 30), evalDate);
        ExactClinicalAge adult35y = ExactClinicalAge.FromBirthDate(new DateOnly(1991, 11, 30), evalDate);
        var alpLoinc = new LoincCode("6768-6");
        var lymphLoinc = new LoincCode("731-0");

        CalculationOutcome<ReferenceIntervalEvaluationResult> childAlp = ReferenceIntervalEvaluator.Evaluate(alpLoinc, 4.80m, "µkat/L", child9y, SexAtBirth.Male);
        Assert.Equal(LabAbnormalityClassification.Normal, childAlp.Value!.Classification);
        Assert.Equal(ReferenceRangeSource.PediatricAgeSexFallback, childAlp.Value.RangeSource);

        CalculationOutcome<ReferenceIntervalEvaluationResult> adultAlp = ReferenceIntervalEvaluator.Evaluate(alpLoinc, 4.80m, "µkat/L", adult35y, SexAtBirth.Male);
        Assert.Equal(LabAbnormalityClassification.High, adultAlp.Value!.Classification);

        CalculationOutcome<ReferenceIntervalEvaluationResult> childLymph = ReferenceIntervalEvaluator.Evaluate(lymphLoinc, 4.20m, "10*9/L", child9y, SexAtBirth.Male);
        Assert.Equal(LabAbnormalityClassification.Normal, childLymph.Value!.Classification);

        CalculationOutcome<ReferenceIntervalEvaluationResult> misprintedAdultRef = ReferenceIntervalEvaluator.Evaluate(
            alpLoinc, 4.80m, "µkat/L", child9y, SexAtBirth.Male, labReferenceLow: 0.67m, labReferenceHigh: 2.15m);
        Assert.Contains("SUSPECTED_ADULT_REFERENCE_RANGE_ON_PEDIATRIC_SPECIMEN", misprintedAdultRef.Value!.WarningCodes, StringComparer.Ordinal);

        ExactClinicalAge boy6y = ExactClinicalAge.FromBirthDate(new DateOnly(2020, 11, 30), evalDate);
        CalculationOutcome<PediatricBmiZScoreResult> bmiZ = ClinicalCalculators.ComputePediatricBmiZScore(23.1m, 116.0m, boy6y, SexAtBirth.Male);
        Assert.True(bmiZ.Value!.ZScore > 1.0m && bmiZ.Value.Percentile > 80.0m);

        ExactClinicalAge teen13y = ExactClinicalAge.FromBirthDate(new DateOnly(2013, 5, 30), evalDate);
        CalculationOutcome<PediatricDoseBoundsResult> paracetamolCapped = ClinicalCalculators.ComputePediatricWeightBasedDoseBounds(
            "paracetamol", 75.0m, teen13y, TimeSpan.FromDays(7));
        Assert.True(paracetamolCapped.Value!.WasCappedAtAdultCeiling);
        Assert.Contains("CLAMPED_AT_ADULT_MAXIMUM_DOSE_CEILING", paracetamolCapped.Value.ClinicalCaveatCodes, StringComparer.Ordinal);
        Assert.False(ClinicalCalculators.ComputePediatricWeightBasedDoseBounds("aspirin", 21.0m, boy6y, TimeSpan.FromDays(3)).IsSuccess);
    }

    [Fact]
    public void OlsLongitudinalWeightDrop_AndBiotin72HourImmunoassayInterference_Verified()
    {
        var t0 = new DateTimeOffset(2026, 9, 1, 8, 0, 0, TimeSpan.Zero);
        CalculationOutcome<LongitudinalTrendResult> weightTrend = ClinicalCalculators.ComputeLongitudinalTrend(
            [new LongitudinalPointInput(t0, 72.0m, "kg"), new LongitudinalPointInput(t0.AddDays(45), 70.0m, "kg"), new LongitudinalPointInput(t0.AddDays(90), 68.0m, "kg")],
            LongitudinalTrendKind.BodyWeight);
        Assert.Equal(-4.0000m, weightTrend.Value!.AbsoluteDeltaFromBaseline);
        Assert.Equal(-5.56m, weightTrend.Value.PercentChangeFromBaseline);
        Assert.True(weightTrend.Value.IsClinicallySignificant);
        Assert.Contains("SIGNIFICANT_WEIGHT_LOSS_GE_5PCT_IN_6M", weightTrend.Value.SignificanceAndGuardCodes, StringComparer.Ordinal);

        DateTimeOffset lastDose = new(2026, 11, 27, 8, 0, 0, TimeSpan.Zero);
        MedicationRegimenRecord biotin = CreateBiotinRegimen(lastDose);
        var tshLoinc = new LoincCode("3016-3");
        Assert.Single(ClinicalCalculators.EvaluateLabInterferences(tshLoinc, lastDose.AddDays(-1), [biotin]).Value!);
        Assert.Empty(ClinicalCalculators.EvaluateLabInterferences(tshLoinc, lastDose.AddDays(-31), [biotin]).Value!);

        CalculationOutcome<IReadOnlyList<LabInterferenceAlert>> at71h59m = ClinicalCalculators.EvaluateLabInterferences(
            tshLoinc, lastDose.AddHours(71).AddMinutes(59), [biotin]);
        Assert.Equal("HIGH_RISK_BIOTIN_IMMUNOASSAY_INTERFERENCE", Assert.Single(at71h59m.Value!).InterferenceCode);
        Assert.Equal("falsely_decreased_sandwich_assay", at71h59m.Value![0].PredictedDirection);

        CalculationOutcome<IReadOnlyList<LabInterferenceAlert>> ft4Alert = ClinicalCalculators.EvaluateLabInterferences(
            new LoincCode("3024-7"), lastDose.AddHours(14), [biotin]);
        Assert.Equal("falsely_increased_competitive_assay", Assert.Single(ft4Alert.Value!).PredictedDirection);

        CalculationOutcome<IReadOnlyList<LabInterferenceAlert>> tropAlert = ClinicalCalculators.EvaluateLabInterferences(
            new LoincCode("49563-0"), lastDose.AddHours(24), [biotin]);
        Assert.Equal("CRITICAL_BIOTIN_TROPONIN_FALSE_NEGATIVE_RISK", Assert.Single(tropAlert.Value!).InterferenceCode);

        Assert.Empty(ClinicalCalculators.EvaluateLabInterferences(tshLoinc, lastDose.AddHours(72).AddMinutes(1), [biotin], patientEgfrMlMinPer173M2: 95m).Value!);
        Assert.Single(ClinicalCalculators.EvaluateLabInterferences(tshLoinc, lastDose.AddHours(96), [biotin], patientEgfrMlMinPer173M2: 42m).Value!);
    }

    private static MedicationRegimenRecord CreateBiotinRegimen(DateTimeOffset lastDoseUtc) =>
        new(
            UuidV7.NewUuidV7(lastDoseUtc), UuidV7.NewUuidV7(lastDoseUtc), MedicationItemCategory.Supplement,
            new RxCui("1592"), null, "Biotin", "Biotin 10 mg", 10m, new UcumUnit("mg"), null,
            AdministrationRoute.Oral, "QD", 1m, null, lastDoseUtc.AddDays(-30), lastDoseUtc, lastDoseUtc,
            15m, 72m, lastDoseUtc.AddHours(72), ["biotin_immunoassay"], null, lastDoseUtc.AddDays(-30), lastDoseUtc);
}
