namespace AiMedical.ClinicalEngine.Terminology;

/// <summary>
/// Verbatim <c>ICPC-3</c> symptom (<c>S</c>) or condition (<c>D</c>) concept entry (<c>SPEC-09</c>).
/// </summary>
/// <param name="Code">Verbatim ICPC-3 code (for example <c>"NS01"</c> or <c>"KD73"</c>).</param>
/// <param name="PreferredTermEn">Verbatim WONCA English preferred term (unmodified per CC BY-ND 4.0).</param>
/// <param name="IsCondition">True for diagnosis/condition (<c>D</c>) codes; false for symptom/complaint (<c>S</c>) codes.</param>
public readonly record struct Icpc3ConceptEntry(
    string Code,
    string PreferredTermEn,
    bool IsCondition);
