namespace AiMedical.ClinicalEngine.Terminology;

/// <summary>
/// Open-licensed biological variation and analytical imprecision reference entry (<c>SPEC-09</c> &amp; <c>SPEC-10</c> H18, H20, H21, H24).
/// </summary>
/// <param name="AxisAnalyte">Normalized analyte head matching <see cref="LoincAxisEntry.AxisAnalyte"/>.</param>
/// <param name="CvIPercent">Within-subject biological variation coefficient (<c>%</c>).</param>
/// <param name="CvGPercent">Between-subject biological variation coefficient (<c>%</c>).</param>
/// <param name="CvAMinPercent">Lower bound of typical analytical imprecision (<c>%</c>).</param>
/// <param name="CvAMaxPercent">Conservative upper bound of analytical imprecision (<c>%</c>).</param>
/// <param name="IsLogNormal">True when empirical distribution is positively skewed and modeled on <c>ln(x)</c>.</param>
/// <param name="HomeostaticEligible">True when adult stationary homeostatic setpoint estimation is valid.</param>
/// <param name="StabilizationDays">Post-treatment initiation/titration stabilization window in days.</param>
/// <param name="PopulationCenterSi">Prior population center in <paramref name="PopulationUnitUcum"/>.</param>
/// <param name="PopulationUnitUcum">Canonical SI UCUM unit of <paramref name="PopulationCenterSi"/>.</param>
/// <param name="SourceDoi">Primary open-access literature DOI.</param>
/// <param name="License">Redistribution license identifier.</param>
public readonly record struct BiologicalVariationEntry(
    string AxisAnalyte,
    decimal CvIPercent,
    decimal CvGPercent,
    decimal CvAMinPercent,
    decimal CvAMaxPercent,
    bool IsLogNormal,
    bool HomeostaticEligible,
    int StabilizationDays,
    decimal PopulationCenterSi,
    string PopulationUnitUcum,
    string SourceDoi,
    string License);
