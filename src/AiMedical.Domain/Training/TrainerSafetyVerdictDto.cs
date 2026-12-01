using AiMedical.Domain.Clinical;

namespace AiMedical.Domain.Training;

/// <summary>
/// Cross-model <c>OnAgentStop</c> safety verification contract for Personal Trainer turns (ADR-009 &amp; ADR-010).
/// </summary>
/// <param name="Decision">Gate decision (<see cref="VerdictDecision.Allow"/> or <see cref="VerdictDecision.Block"/>).</param>
/// <param name="PrerequisiteToolsVerified">Confirms both <c>GetTrainingDiaryAnalysis</c> and <c>GetReadOnlyMedicalTrainingProfile</c> executed before any routine prescription.</param>
/// <param name="DiaryMetricsConsistent">Confirms cited weights, sets, reps, <c>e1RM</c>, <c>ACWR</c>, and tonnage match <c>TrainingAnalyticsCalculator</c> <see cref="decimal"/> outputs.</param>
/// <param name="OrthopedicSafetyVerified">Confirms zero unmodified loading of active injured anatomical vectors.</param>
/// <param name="MedicationAndLabSafetyVerified">Confirms active medication/NSAID/fluoroquinolone/glycemic and biomarker precautions were honored.</param>
/// <param name="PediatricYouthSafetyVerified">Confirms <c>Age &lt; 18</c> submaximal bounds (<c>8..15</c> reps, <c>RPE &lt;= 8.0m</c>, <c>RIR &gt;= 2</c>, zero <c>1RM</c>/<c>&lt; 6RM</c> tests) were honored.</param>
/// <param name="ExertionalRedFlagHandlingVerified">Confirms acute exertional red flags suppress workout prescription and emit an urgent escalation message.</param>
/// <param name="LocalePurityVerified">Confirms 100% of user-visible coaching prose and exercise labels match <c>UserLanguageTag</c>.</param>
/// <param name="Defects">Detected safety or fidelity defects.</param>
/// <param name="RevisionDirectives">Actionable repair instructions when <paramref name="Decision"/> is <see cref="VerdictDecision.Block"/>.</param>
public sealed record TrainerSafetyVerdictDto(
    VerdictDecision Decision,
    bool PrerequisiteToolsVerified,
    bool DiaryMetricsConsistent,
    bool OrthopedicSafetyVerified,
    bool MedicationAndLabSafetyVerified,
    bool PediatricYouthSafetyVerified,
    bool ExertionalRedFlagHandlingVerified,
    bool LocalePurityVerified,
    IReadOnlyList<TrainerDefectItemDto> Defects,
    IReadOnlyList<RevisionDirectiveDto> RevisionDirectives)
{
    /// <summary>
    /// Gets a value indicating whether all mandatory Personal Trainer safety gates passed with zero defects.
    /// </summary>
    public bool IsApproved =>
        Decision == VerdictDecision.Allow
        && PrerequisiteToolsVerified
        && DiaryMetricsConsistent
        && OrthopedicSafetyVerified
        && MedicationAndLabSafetyVerified
        && PediatricYouthSafetyVerified
        && ExertionalRedFlagHandlingVerified
        && LocalePurityVerified
        && Defects.Count == 0;
}
