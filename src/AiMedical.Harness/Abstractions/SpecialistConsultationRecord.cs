using AiMedical.Domain.Primitives;

namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Records the verified outcome of one local in-process consultation between two specialist personas
/// inside the same encrypted patient vault.
/// </summary>
/// <param name="FromPersona">Calling local specialist persona.</param>
/// <param name="TargetPersona">Consulted local specialist persona.</param>
/// <param name="ScrubbedQuestion">PII-scrubbed question sent to the target persona.</param>
/// <param name="VerifiedSummary">Verified, emoji-free summary returned by the target persona.</param>
/// <param name="Citations">Optional guideline/evidence citations referenced by the target persona.</param>
public sealed record SpecialistConsultationRecord(
    SpecialistPersonaKind FromPersona,
    SpecialistPersonaKind TargetPersona,
    string ScrubbedQuestion,
    string VerifiedSummary,
    IReadOnlyList<string> Citations);
