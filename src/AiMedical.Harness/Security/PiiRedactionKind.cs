namespace AiMedical.Harness.Security;

/// <summary>
/// Categorizes direct civil and contact identifier classes scrubbed by <see cref="LlmPromptPiiScrubber"/> prior to LLM inference.
/// </summary>
public enum PiiRedactionKind
{
    /// <summary>
    /// Known patient display name, legal name, alias, or demographic report name header (<c>[PATIENT]</c>).
    /// </summary>
    PatientName = 0,

    /// <summary>
    /// National civil, social-security, medical-record, or health-insurance identifier such as Czech rodne cislo (<c>[REDACTED_ID]</c>).
    /// </summary>
    CivilOrMedicalIdentifier = 1,

    /// <summary>
    /// Direct contact detail, street address, or local/upload filesystem path (<c>[REDACTED_CONTACT]</c>).
    /// </summary>
    ContactOrAddressOrPath = 2,
}
