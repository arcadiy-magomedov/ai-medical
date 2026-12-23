using System.Collections.Frozen;
using AiMedical.ClinicalEngine.Internal;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Calculators;

internal static class LabInterferenceEvaluatorCore
{
    public const string Citation =
        "FDA Safety Communication: Biotin (Vitamin B7) May Interfere with Lab Tests (2017, updated 2019); CLSI EP07 Interference Testing in Clinical Chemistry, 3rd ed.; Grimsey P et al., Int J Pharmacokinet. 2017;2(4):247-256.";

    private static readonly FrozenSet<string> _troponinLoincs = new[]
    {
        "10839-9", "49563-0", "6598-7", "67151-1",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> _biotinSandwichLoincs = new[]
    {
        "3016-3",  // TSH
        "1986-9",  // C-peptide
        "20448-7", // Insulin
        "2731-8",  // Intact PTH
        "10501-5", // LH
        "15067-2", // FSH
        "2842-3",  // Prolactin
        "19080-1", // hCG
        "2857-1",  // PSA
        "2276-4",  // Ferritin (immunoassay)
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> _biotinCompetitiveLoincs = new[]
    {
        "3024-7", // Free T4
        "3051-0", // Free T3
        "3026-2", // Total T4
        "3053-6", // Total T3
        "2143-6", // Cortisol (steroid hormone)
        "2243-4", // Estradiol (steroid hormone)
        "2986-8", // Testosterone (steroid hormone)
        "2839-9", // Progesterone (steroid hormone)
        "2191-5", // DHEA-S (steroid hormone)
        "1989-3", // 25-OH Vitamin D
        "62292-8",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> _creatinineLoincs = new[]
    {
        "2160-0", "38483-4",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> _ironPanelLoincs = new[]
    {
        "2498-4", "2502-3",
    }.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlyList<LabInterferenceAlert> Evaluate(
        LoincCode loincCode,
        DateTimeOffset specimenCollectedAtUtc,
        AssayMethodology? assayMethodology,
        IReadOnlyList<MedicationRegimenRecord> regimens,
        decimal? patientEgfrMlMinPer173M2)
    {
        var alerts = new List<LabInterferenceAlert>();
        foreach (MedicationRegimenRecord regimen in regimens)
        {
            if (specimenCollectedAtUtc < regimen.ActiveFromUtc)
            {
                continue;
            }

            TryEvaluateBiotin(regimen, loincCode, specimenCollectedAtUtc, assayMethodology, patientEgfrMlMinPer173M2, alerts);
            TryEvaluateCreatine(regimen, loincCode, specimenCollectedAtUtc, alerts);
            TryEvaluateOralIron(regimen, loincCode, specimenCollectedAtUtc, alerts);
        }

        return alerts;
    }

    private static void TryEvaluateBiotin(
        MedicationRegimenRecord regimen,
        LoincCode loincCode,
        DateTimeOffset specimenCollectedAtUtc,
        AssayMethodology? assayMethodology,
        decimal? patientEgfr,
        List<LabInterferenceAlert> alerts)
    {
        if (!IsBiotinRegimen(regimen))
        {
            return;
        }

        if (assayMethodology is AssayMethodology.LcMsMs or AssayMethodology.Enzymatic or AssayMethodology.IonSelectiveElectrode)
        {
            return;
        }

        string code = loincCode.Value;
        bool isTroponin = _troponinLoincs.Contains(code);
        bool isSandwich = _biotinSandwichLoincs.Contains(code);
        bool isCompetitive = _biotinCompetitiveLoincs.Contains(code);
        if (!isTroponin && !isSandwich && !isCompetitive)
        {
            return;
        }

        decimal dailyDoseMg = EstimateDailyDoseMg(regimen);
        decimal requiredWashoutHours = dailyDoseMg > 10m || patientEgfr is < 60m
            ? 168m
            : decimal.Max(72m, regimen.WashoutWindowHours);

        if (!IsWithinWashoutWindow(regimen, specimenCollectedAtUtc, requiredWashoutHours, out decimal? elapsedHours))
        {
            return;
        }

        alerts.Add(CreateBiotinAlert(regimen, loincCode, isTroponin, isSandwich, requiredWashoutHours, elapsedHours));
    }

    private static LabInterferenceAlert CreateBiotinAlert(
        MedicationRegimenRecord regimen,
        LoincCode loincCode,
        bool isTroponin,
        bool isSandwich,
        decimal requiredWashoutHours,
        decimal? elapsedHours)
    {
        if (isTroponin)
        {
            return new LabInterferenceAlert(
                regimen.RegimenId,
                regimen.CanonicalNameEn,
                loincCode,
                "CRITICAL_BIOTIN_TROPONIN_FALSE_NEGATIVE_RISK",
                "falsely_decreased_sandwich_assay",
                requiredWashoutHours,
                elapsedHours,
                "FDA Safety Alert: Exogenous biotin can falsely depress streptavidin-biotin cardiac troponin immunoassays and mask acute myocardial injury.");
        }

        string direction = isSandwich ? "falsely_decreased_sandwich_assay" : "falsely_increased_competitive_assay";
        return new LabInterferenceAlert(
            regimen.RegimenId,
            regimen.CanonicalNameEn,
            loincCode,
            "HIGH_RISK_BIOTIN_IMMUNOASSAY_INTERFERENCE",
            direction,
            requiredWashoutHours,
            elapsedHours,
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"Exogenous biotin interferes with streptavidin-biotin immunoassays ({direction}); repeat after >= {requiredWashoutHours:F0}h biotin washout before clinical action."));
    }

    private static void TryEvaluateCreatine(
        MedicationRegimenRecord regimen,
        LoincCode loincCode,
        DateTimeOffset specimenCollectedAtUtc,
        List<LabInterferenceAlert> alerts)
    {
        if (!_creatinineLoincs.Contains(loincCode.Value) || !IsCreatineRegimen(regimen))
        {
            return;
        }

        decimal washoutHours = regimen.WashoutWindowHours > 0m ? regimen.WashoutWindowHours : 168m;
        if (!IsWithinWashoutWindow(regimen, specimenCollectedAtUtc, washoutHours, out decimal? elapsedHours))
        {
            return;
        }

        alerts.Add(new LabInterferenceAlert(
            regimen.RegimenId,
            regimen.CanonicalNameEn,
            loincCode,
            "EXOGENOUS_CREATINE_CONFOUNDER",
            "benign_non_renal_serum_creatinine_elevation",
            washoutHours,
            elapsedHours,
            "Oral creatine supplementation elevates serum creatinine and underestimates creatinine-based eGFR without intrinsic kidney injury; consider Cystatin C confirmation."));
    }

    private static void TryEvaluateOralIron(
        MedicationRegimenRecord regimen,
        LoincCode loincCode,
        DateTimeOffset specimenCollectedAtUtc,
        List<LabInterferenceAlert> alerts)
    {
        if (!_ironPanelLoincs.Contains(loincCode.Value) || !IsOralIronRegimen(regimen))
        {
            return;
        }

        decimal washoutHours = regimen.WashoutWindowHours > 0m ? regimen.WashoutWindowHours : 24m;
        if (!IsWithinWashoutWindow(regimen, specimenCollectedAtUtc, washoutHours, out decimal? elapsedHours))
        {
            return;
        }

        alerts.Add(new LabInterferenceAlert(
            regimen.RegimenId,
            regimen.CanonicalNameEn,
            loincCode,
            "RECENT_IRON_DOSE_PREANALYTICAL_FLAG",
            "transiently_elevated_serum_iron_and_tsat",
            washoutHours,
            elapsedHours,
            "Oral iron ingested within 24 hours prior to blood collection transiently spikes serum iron and transferrin saturation; ferritin remains unaffected."));
    }

    private static bool IsWithinWashoutWindow(
        MedicationRegimenRecord regimen,
        DateTimeOffset specimenCollectedAtUtc,
        decimal requiredWashoutHours,
        out decimal? elapsedHours)
    {
        DateTimeOffset? anchor = regimen.LastDoseAtUtc ?? regimen.ActiveUntilUtc;
        // A later dose or stop cannot rule out exposure at the time of an earlier draw.
        if (anchor.HasValue && anchor <= specimenCollectedAtUtc)
        {
            TimeSpan delta = specimenCollectedAtUtc - anchor.Value;
            decimal hours = (decimal)delta.Ticks / TimeSpan.TicksPerHour;
            elapsedHours = DecimalMath.Round(hours, 2);
            return hours >= 0m && hours < requiredWashoutHours;
        }

        elapsedHours = null;
        return regimen.IsActiveOrInWashoutAt(specimenCollectedAtUtc);
    }

    private static decimal EstimateDailyDoseMg(MedicationRegimenRecord regimen)
    {
        if (!regimen.SingleDoseAmount.HasValue || regimen.SingleDoseAmount.Value <= 0m)
        {
            return 0m;
        }

        decimal unitMultiplierToMg = regimen.DoseUnit?.Value.ToUpperInvariant() switch
        {
            "UG" or "MCG" => 0.001m,
            "G" => 1000m,
            _ => 1m,
        };

        decimal dosesPerDay = regimen.DosesPerDayTypical is > 0m ? regimen.DosesPerDayTypical.Value : 1m;
        return regimen.SingleDoseAmount.Value * unitMultiplierToMg * dosesPerDay;
    }

    private static bool IsBiotinRegimen(MedicationRegimenRecord regimen) =>
        HasTag(regimen, "biotin_immunoassay")
        || HasTag(regimen, "streptavidin_biotin_immunoassay")
        || string.Equals(regimen.RxCui?.Value, "1592", StringComparison.Ordinal)
        || regimen.CanonicalNameEn.Contains("biotin", StringComparison.OrdinalIgnoreCase);

    private static bool IsCreatineRegimen(MedicationRegimenRecord regimen) =>
        HasTag(regimen, "creatine_serum_creatinine")
        || regimen.CanonicalNameEn.Contains("creatine", StringComparison.OrdinalIgnoreCase);

    private static bool IsOralIronRegimen(MedicationRegimenRecord regimen) =>
        HasTag(regimen, "oral_iron_serum_iron")
        || regimen.CanonicalNameEn.Contains("ferrous", StringComparison.OrdinalIgnoreCase)
        || regimen.CanonicalNameEn.Contains("iron", StringComparison.OrdinalIgnoreCase);

    private static bool HasTag(MedicationRegimenRecord regimen, string expectedTag) =>
        regimen.LabInterferenceTags.Any(tag => string.Equals(tag, expectedTag, StringComparison.OrdinalIgnoreCase));
}
