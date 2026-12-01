namespace AiMedical.Grounding.Security;

/// <summary>
/// Classifies deterministic PHI or query-hygiene violations caught before outbound biomedical search egress.
/// </summary>
public enum PhiViolationKind
{
    /// <summary>
    /// The query string and code filters are empty, blank, or specify a non-positive chunk limit.
    /// </summary>
    EmptyOrInvalidQuery = 0,

    /// <summary>
    /// An email address pattern was detected in the outbound query.
    /// </summary>
    EmailAddressDetected = 1,

    /// <summary>
    /// A telephone number pattern was detected in the outbound query.
    /// </summary>
    PhoneNumberDetected = 2,

    /// <summary>
    /// A Czech national identifier (rodne cislo, <c>&lt;YYMMDD&gt;/&lt;XXXX&gt;</c> or 10-digit equivalent) was detected.
    /// </summary>
    CzechRodneCisloDetected = 3,

    /// <summary>
    /// A national civil or social insurance identifier (such as SSN or SNILS) was detected.
    /// </summary>
    NationalIdentifierDetected = 4,

    /// <summary>
    /// A full calendar or birth-date pattern (<c>yyyy-MM-dd</c>, <c>dd.MM.yyyy</c>, or <c>MM/dd/yyyy</c>) was detected outside bare publication-year filters.
    /// </summary>
    CalendarDateOrBirthDateDetected = 5,

    /// <summary>
    /// A clinical report header or demographic field label (such as <c>Pacient:</c>, <c>Rodne cislo:</c>, <c>Jmeno:</c>, or <c>DOB:</c>) was detected.
    /// </summary>
    PatientHeaderMarkerDetected = 6,

    /// <summary>
    /// A known patient display name or surname from the active blocklist was detected.
    /// </summary>
    BlocklistedPatientNameDetected = 7,

    /// <summary>
    /// Un-pivoted non-English script (Cyrillic, Czech diacritics) or conversational local-language prose was detected.
    /// </summary>
    NonCanonicalLanguageOrScriptDetected = 8,

    /// <summary>
    /// Excessive raw prose length or first-person narrative text was detected instead of a concise canonical query.
    /// </summary>
    ExcessiveQueryLengthOrProseDetected = 9,
}
