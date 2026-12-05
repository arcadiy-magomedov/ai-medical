using AiMedical.ClinicalEngine.Standardization;
using AiMedical.Domain.Standardization;

namespace AiMedical.ClinicalEngine.Longitudinal;

/// <summary>
/// Deterministic stabilization holdout catalog mapping biomarker-modifying medications to analyte-specific
/// equilibrium windows (<c>SPEC-10</c> Part B.1 <c>H21</c>).
/// </summary>
public static class MedicationStabilizationCatalog
{
    private static readonly (string[] DrugTokens, string[] AnalytePrefixes, int HoldoutDays)[] _rules =
    [
        (["atorvastatin", "rosuvastatin", "simvastatin", "pravastatin", "ezetimibe", "pitavastatin"],
            ["cholesterol", "triglyceride", "apolipoprotein b"], 42),
        (["levothyroxine", "liothyronine", "methimazole", "carbimazole", "propylthiouracil", "эутирокс", "тироксин"],
            ["thyrotropin", "thyroxine", "triiodothyronine"], 56),
        (["ferrous", "iron", "ferric", "сорбифер", "мальтофер", "железо"],
            ["ferritin", "iron", "hemoglobin", "reticulocytes"], 56),
        (["metformin", "semaglutide", "empagliflozin", "dapagliflozin", "liraglutide", "tirzepatide", "insulin", "метформин"],
            ["hemoglobin a1c", "glucose"], 84),
        (["allopurinol", "febuxostat", "аллопуринол"],
            ["urate"], 28),
        (["cholecalciferol", "ergocalciferol", "vitamin d", "витамин д", "аквадетрим", "вигантол"],
            ["calcidiol", "25-hydroxyvitamin d"], 56),
    ];

    /// <summary>
    /// Evaluates post-initiation/post-stop stabilization windows and computes the earliest steady-state epoch date.
    /// </summary>
    /// <param name="axisAnalyte">Normalized LOINC axis analyte stem.</param>
    /// <param name="latestObservationDate">Date of the latest observation in the series.</param>
    /// <param name="medications">Patient medication plans.</param>
    /// <param name="activeDrugDisplay">Matched medication currently inside its stabilization holdout, if any.</param>
    /// <param name="epochFloorDate">Earliest date of the current steady-state epoch after completed medication transitions.</param>
    /// <returns><see langword="true"/> if the latest observation falls inside an active therapeutic stabilization window.</returns>
    public static bool EvaluateTherapeuticEpochs(
        string axisAnalyte,
        DateOnly latestObservationDate,
        IReadOnlyList<MedicationPlanRecord>? medications,
        out string? activeDrugDisplay,
        out DateOnly epochFloorDate)
    {
        ArgumentNullException.ThrowIfNull(axisAnalyte);
        activeDrugDisplay = null;
        epochFloorDate = DateOnly.MinValue;
        if (medications is null || medications.Count == 0)
        {
            return false;
        }

        string analyteKey = NameKeyFolder.ToLowerInvariantFast(axisAnalyte.Trim());
        foreach (MedicationPlanRecord plan in medications)
        {
            int holdoutDays = MatchHoldoutDays(analyteKey, plan);
            if (holdoutDays <= 0)
            {
                continue;
            }

            if (CheckTransitionDate(plan.StartedDate, holdoutDays, latestObservationDate, ref epochFloorDate))
            {
                activeDrugDisplay = plan.DisplayName;
                return true;
            }

            if (plan.EndedDate is DateOnly ended && CheckTransitionDate(ended, holdoutDays, latestObservationDate, ref epochFloorDate))
            {
                activeDrugDisplay = plan.DisplayName;
                return true;
            }
        }

        return false;
    }

    private static bool CheckTransitionDate(
        DateOnly? transitionDate,
        int holdoutDays,
        DateOnly latestObsDate,
        ref DateOnly epochFloorDate)
    {
        if (transitionDate is not DateOnly start || start > latestObsDate)
        {
            return false;
        }

        DateOnly stabilizedOn = start.AddDays(holdoutDays);
        if (latestObsDate < stabilizedOn)
        {
            return true;
        }

        if (stabilizedOn > epochFloorDate)
        {
            epochFloorDate = stabilizedOn;
        }

        return false;
    }

    private static int MatchHoldoutDays(string analyteKey, MedicationPlanRecord plan)
    {
        string drugText = NameKeyFolder.ToLowerInvariantFast($"{plan.CanonicalGenericEn} {plan.DisplayName} {plan.ConceptKey}");
        foreach ((string[] drugTokens, string[] analytePrefixes, int days) in _rules)
        {
            if (MatchesAnyPrefix(analyteKey, analytePrefixes) && MatchesAnySubstring(drugText, drugTokens))
            {
                return days;
            }
        }

        return 0;
    }

    private static bool MatchesAnyPrefix(string text, string[] prefixes) =>
        Array.Exists(prefixes, p => text.StartsWith(p, StringComparison.Ordinal));

    private static bool MatchesAnySubstring(string text, string[] tokens) =>
        Array.Exists(tokens, t => text.Contains(t, StringComparison.Ordinal));
}
