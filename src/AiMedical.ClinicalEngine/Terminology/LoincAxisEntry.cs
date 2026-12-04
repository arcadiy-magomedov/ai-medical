namespace AiMedical.ClinicalEngine.Terminology;

/// <summary>
/// Verbatim six-axis LOINC 2.83 metadata and commonness rank for one clinical observation code (<c>SPEC-09</c>).
/// </summary>
/// <param name="Code">LOINC code (for example <c>"22748-8"</c>).</param>
/// <param name="Component">Folded LOINC COMPONENT axis.</param>
/// <param name="Property">LOINC PROPERTY axis (for example <c>"SCnc"</c>, <c>"MCnc"</c>).</param>
/// <param name="Scale">LOINC SCALE_TYP axis (for example <c>"Qn"</c>, <c>"Ord"</c>).</param>
/// <param name="System">LOINC SYSTEM specimen axis (for example <c>"Ser/Plas"</c>, <c>"Bld"</c>, <c>"Urine"</c>).</param>
/// <param name="Method">LOINC METHOD_TYP axis.</param>
/// <param name="TimeAspect">LOINC TIME_ASPCT axis (for example <c>"Pt"</c>, <c>"24H"</c>).</param>
/// <param name="LoincClass">LOINC CLASS code.</param>
/// <param name="AxisAnalyte">Folded analyte stem used by <c>molar/analytes.tsv</c> and biological variation tables.</param>
/// <param name="ExampleUcumUnits">Example UCUM unit string published by LOINC.</param>
/// <param name="CommonTestRank">LOINC common-test rank (lower is more common).</param>
/// <param name="LongCommonName">Verbatim LOINC <c>LONG_COMMON_NAME</c>.</param>
public readonly record struct LoincAxisEntry(
    string Code,
    string Component,
    string Property,
    string Scale,
    string System,
    string Method,
    string TimeAspect,
    string LoincClass,
    string AxisAnalyte,
    string ExampleUcumUnits,
    int CommonTestRank,
    string LongCommonName);
