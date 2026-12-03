using AiMedical.Domain.Primitives;

namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Bounded in-process local consultation broker allowing specialist personas (General Physician, Personal Trainer,
/// Nutritionist, Diabetologist) to consult each other locally within the same verified patient vault while enforcing
/// strict recursion depth and loop-prevention caps.
/// </summary>
public interface ISpecialistConsultationBroker
{
    /// <summary>
    /// Gets the current consultation nesting depth (<c>0</c> for the top-level user turn).
    /// </summary>
    int CurrentDepth { get; }

    /// <summary>
    /// Gets the maximum permitted consultation nesting depth (<c>&gt;= 1</c>) to prevent recursive persona loops.
    /// </summary>
    int MaxDepth { get; }

    /// <summary>
    /// Gets the ordered list of local specialist consultations completed during the active turn.
    /// </summary>
    IReadOnlyList<SpecialistConsultationRecord> CompletedConsultations { get; }

    /// <summary>
    /// Invokes <paramref name="targetPersona"/> locally for a PII-scrubbed consultation on behalf of <paramref name="fromPersona"/>.
    /// </summary>
    /// <param name="fromPersona">Calling specialist persona.</param>
    /// <param name="targetPersona">Target specialist persona (must differ from <paramref name="fromPersona"/>).</param>
    /// <param name="scrubbedQuestion">PII-scrubbed clinical, nutrition, glycemic, or training question.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The verified <see cref="SpecialistConsultationRecord"/>.</returns>
    Task<SpecialistConsultationRecord> ConsultAsync(
        SpecialistPersonaKind fromPersona,
        SpecialistPersonaKind targetPersona,
        string scrubbedQuestion,
        CancellationToken ct = default);
}
