namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic ADA 2026 glycemic stratification, NGSP/IFCC &amp; ADAG <c>eAG</c> conversion, HOMA-IR integration,
/// and HbA1c discordance evaluation result (<c>SPEC-14</c>).
/// </summary>
/// <param name="Stratum">Overall ADA 2026 glycemic diagnostic/control stratum.</param>
/// <param name="FastingGlucoseMgDl">Normalized fasting plasma glucose in <c>mg/dL</c>, if supplied.</param>
/// <param name="FastingGlucoseMmolL">Normalized fasting plasma glucose in <c>mmol/L</c>, if supplied.</param>
/// <param name="HbA1cNgspPercent">Normalized NGSP HbA1c in <c>%</c>, if supplied.</param>
/// <param name="HbA1cIfccMmolMol">Normalized IFCC HbA1c in <c>mmol/mol</c>, if supplied.</param>
/// <param name="EstimatedAvgGlucoseMgDl">ADAG estimated average glucose (<c>eAG</c>) in <c>mg/dL</c> (<c>28.7 * HbA1c% - 46.7</c>).</param>
/// <param name="EstimatedAvgGlucoseMmolL">ADAG estimated average glucose (<c>eAG</c>) in <c>mmol/L</c>.</param>
/// <param name="TwoHourOgttMgDl">Normalized 2-hour 75g OGTT plasma glucose in <c>mg/dL</c>, if supplied.</param>
/// <param name="TwoHourOgttMmolL">Normalized 2-hour 75g OGTT plasma glucose in <c>mmol/L</c>, if supplied.</param>
/// <param name="HomaIr">Optional integrated deterministic <see cref="HomaIrResult"/> when fasting glucose and insulin were supplied.</param>
/// <param name="IsHbA1cDiscordanceSuspected">True when <c>eAG</c> diverges from measured glucose or erythrocyte-turnover confounders invalidate standalone HbA1c reliance.</param>
/// <param name="DiscordanceReasons">Machine-readable reason codes explaining suspected HbA1c discordance and recommended fructosamine/CGM follow-up.</param>
/// <param name="PhenotypeAndSafetyFlags">Structured subtype phenotyping cues (for example, <c>GCK-MODY</c>, <c>LADA/T1D</c> workup) and hypoglycemia/DKA flags.</param>
public sealed record GlycemicAssessmentResult(
    GlycemicStratum Stratum,
    decimal? FastingGlucoseMgDl,
    decimal? FastingGlucoseMmolL,
    decimal? HbA1cNgspPercent,
    decimal? HbA1cIfccMmolMol,
    decimal? EstimatedAvgGlucoseMgDl,
    decimal? EstimatedAvgGlucoseMmolL,
    decimal? TwoHourOgttMgDl,
    decimal? TwoHourOgttMmolL,
    HomaIrResult? HomaIr,
    bool IsHbA1cDiscordanceSuspected,
    IReadOnlyList<string> DiscordanceReasons,
    IReadOnlyList<string> PhenotypeAndSafetyFlags);
