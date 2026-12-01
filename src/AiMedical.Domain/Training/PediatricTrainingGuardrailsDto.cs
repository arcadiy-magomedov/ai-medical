namespace AiMedical.Domain.Training;

/// <summary>
/// Submaximal resistance-training guardrails enforced deterministically whenever <c>ChronologicalAgeYears &lt; 18</c> (ADR-010).
/// </summary>
/// <param name="StructuredExternalLoadAllowed">False for children under 7 years (active play and bodyweight motor skills only); true for ages <c>7..17</c> under adult supervision.</param>
/// <param name="OneRmOrSubSixRepMaxTestingAllowed">Always <see langword="false"/> for all youth <c>&lt; 18</c> years.</param>
/// <param name="MinimumTargetReps">Mandatory minimum prescribed working repetitions (<c>&gt;= 8</c>; <c>10</c> for ages <c>7..11</c>).</param>
/// <param name="MaximumTargetReps">Mandatory maximum prescribed working repetitions (<c>15</c> across structured youth resistance sets).</param>
/// <param name="MaxAllowedRpe">Maximum permitted target RPE (<c>&lt;= 8.0m</c>; <c>7.0m</c> for ages <c>7..11</c>).</param>
/// <param name="MinRequiredRir">Minimum required repetitions in reserve (<c>&gt;= 2</c>; <c>3</c> for ages <c>7..11</c>).</param>
/// <param name="MaxWeeklyLoadIncrementPercent">Maximum weekly external load progression percentage (<see cref="decimal"/>).</param>
/// <param name="GuardCodes">Active pediatric youth guard codes (for example, <c>PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN</c>).</param>
public sealed record PediatricTrainingGuardrailsDto(
    bool StructuredExternalLoadAllowed,
    bool OneRmOrSubSixRepMaxTestingAllowed,
    int MinimumTargetReps,
    int MaximumTargetReps,
    decimal MaxAllowedRpe,
    int MinRequiredRir,
    decimal MaxWeeklyLoadIncrementPercent,
    IReadOnlyList<string> GuardCodes);
