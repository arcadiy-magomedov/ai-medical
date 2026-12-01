using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Deterministic youth (<c>&lt; 18y</c>) submaximal resistance-training guardrails resolved from <c>ExactClinicalAge</c> (ADR-010).
/// </summary>
/// <param name="IsPediatric">True whenever <c>Years &lt; 18</c>.</param>
/// <param name="StructuredExternalLoadAllowed">False for children under 7 years; true for ages <c>7..17</c> under adult supervision and technique mastery.</param>
/// <param name="OneRmOrSubSixRepMaxTestingAllowed">Always <see langword="false"/> when <paramref name="IsPediatric"/> is <see langword="true"/>.</param>
/// <param name="MinimumTargetReps">Mandatory minimum prescribed repetitions (<c>&gt;= 8</c>; <c>10</c> for ages <c>7..11</c>) when pediatric.</param>
/// <param name="MaximumTargetReps">Mandatory maximum prescribed repetitions (<c>15</c>) for structured youth resistance sets.</param>
/// <param name="MaxAllowedRpe">Maximum permitted target RPE (<c>&lt;= 8.0m</c>; <c>7.0m</c> for ages <c>7..11</c>) when pediatric.</param>
/// <param name="MinRequiredRir">Minimum required repetitions in reserve (<c>&gt;= 2</c>; <c>3</c> for ages <c>7..11</c>) when pediatric.</param>
/// <param name="MaxWeeklyLoadIncrementPct">Maximum weekly external load progression percentage (<see cref="decimal"/>).</param>
/// <param name="GuardCodes">Active youth protection guard codes.</param>
/// <param name="CalculationProvenanceId">Deterministic SHA-256 calculation provenance identifier.</param>
public sealed record PediatricTrainingEnvelope(
    bool IsPediatric,
    bool StructuredExternalLoadAllowed,
    bool OneRmOrSubSixRepMaxTestingAllowed,
    int? MinimumTargetReps,
    int? MaximumTargetReps,
    decimal? MaxAllowedRpe,
    int? MinRequiredRir,
    decimal MaxWeeklyLoadIncrementPct,
    IReadOnlyList<string> GuardCodes,
    string CalculationProvenanceId)
{
    /// <summary>
    /// Converts this envelope into a <see cref="PediatricTrainingGuardrailsDto"/> when <see cref="IsPediatric"/> is <see langword="true"/>; otherwise returns <see langword="null"/>.
    /// </summary>
    /// <returns>The mapped <see cref="PediatricTrainingGuardrailsDto"/>, or <see langword="null"/> for adults.</returns>
    public PediatricTrainingGuardrailsDto? ToGuardrailsDto() =>
        IsPediatric
            ? new PediatricTrainingGuardrailsDto(
                StructuredExternalLoadAllowed: StructuredExternalLoadAllowed,
                OneRmOrSubSixRepMaxTestingAllowed: OneRmOrSubSixRepMaxTestingAllowed,
                MinimumTargetReps: MinimumTargetReps ?? 8,
                MaximumTargetReps: MaximumTargetReps ?? 15,
                MaxAllowedRpe: MaxAllowedRpe ?? 8.0m,
                MinRequiredRir: MinRequiredRir ?? 2,
                MaxWeeklyLoadIncrementPercent: MaxWeeklyLoadIncrementPct,
                GuardCodes: GuardCodes)
            : null;
}
