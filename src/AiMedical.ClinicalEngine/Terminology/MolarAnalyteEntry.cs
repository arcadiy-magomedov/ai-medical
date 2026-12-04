namespace AiMedical.ClinicalEngine.Terminology;

/// <summary>
/// Analyte molar-mass bridge entry ported from <c>mirobody/res/molar/analytes.tsv</c> (<c>SPEC-09</c>).
/// </summary>
/// <param name="Head">Normalized LOINC analyte head.</param>
/// <param name="CanConvert">True when mass-to-substance conversion is valid (<c>convert</c> or <c>convention</c>).</param>
/// <param name="GramsPerMole">Exact molar mass in <c>g/mol</c> when <paramref name="CanConvert"/> is <see langword="true"/>.</param>
/// <param name="SiPrefersSubstance">True when SI practice reports substance concentration (<c>mmol/L</c>, <c>umol/L</c>).</param>
/// <param name="Note">Provenance or refusal rationale.</param>
public readonly record struct MolarAnalyteEntry(
    string Head,
    bool CanConvert,
    decimal? GramsPerMole,
    bool SiPrefersSubstance,
    string Note);
