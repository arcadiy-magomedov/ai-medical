namespace AiMedical.Domain.Standardization;

/// <summary>
/// Pure offline lexical standardization and unit/molar unification port (<c>SPEC-09</c>).
/// </summary>
public interface IStandardizationEngine
{
    /// <summary>
    /// Gets the stamped terminology and UCUM bundle version string.
    /// </summary>
    string BundleVersion { get; }

    /// <summary>
    /// Runs the 8-stage deterministic standardization pipeline on a candidate reading, symptom, or condition.
    /// </summary>
    /// <param name="input">Candidate observation draft.</param>
    /// <returns>The deterministic <see cref="StandardizedReadingResult"/>.</returns>
    StandardizedReadingResult Standardize(StandardizationDraftInput input);
}
