using System.Collections.Concurrent;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Training;

namespace AiMedical.Harness.Training;

/// <summary>
/// Thread-safe per-turn execution ledger for <c>PersonalTrainerHarnessOrchestrator</c> tracking mandatory
/// pre-prescription tool invocations (<c>GetTrainingDiaryAnalysisAsync</c> and <c>GetReadOnlyMedicalTrainingProfileAsync</c>),
/// deterministic <c>TrainingAnalyticsCalculator</c> provenance IDs, logged workouts, and sports-medicine <see cref="EvidenceChunk"/>s.
/// </summary>
public sealed class TrainerTurnLedger
{
    private readonly Lock _stateLock = new();
    private readonly ConcurrentDictionary<string, string> _calculations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, EvidenceChunk> _evidenceChunks = new();
    private readonly List<WorkoutLogSummaryDto> _loggedWorkouts = [];
    private readonly List<WorkoutSetUpdatedDto> _updatedSets = [];

    /// <summary>
    /// Gets a value indicating whether <see cref="ITrainerPatientScope.GetTrainingDiaryAnalysisAsync"/> executed in this turn.
    /// </summary>
    public bool DiaryAnalysisCalled { get; private set; }

    /// <summary>
    /// Gets the latest in-turn <see cref="TrainingDiaryAnalysisDto"/> snapshot, or <see langword="null"/> if not yet called.
    /// </summary>
    public TrainingDiaryAnalysisDto? LatestDiaryAnalysis { get; private set; }

    /// <summary>
    /// Gets a value indicating whether <see cref="ITrainerPatientScope.GetReadOnlyMedicalTrainingProfileAsync"/> executed in this turn.
    /// </summary>
    public bool MedicalProfileCalled { get; private set; }

    /// <summary>
    /// Gets the latest in-turn <see cref="ReadOnlyMedicalTrainingProfileDto"/> snapshot, or <see langword="null"/> if not yet called.
    /// </summary>
    public ReadOnlyMedicalTrainingProfileDto? LatestMedicalProfile { get; private set; }

    /// <summary>
    /// Gets the active <see cref="TrainingGoalDto"/> observed or updated during this turn.
    /// </summary>
    public TrainingGoalDto? ActiveGoal { get; private set; }

    /// <summary>
    /// Gets all deterministic <c>TrainingAnalyticsCalculator</c> provenance identifiers recorded during the turn.
    /// </summary>
    public IReadOnlyDictionary<string, string> CalculationsByProvenanceId => _calculations;

    /// <summary>
    /// Gets all sports-medicine <see cref="EvidenceChunk"/> records retrieved during the turn.
    /// </summary>
    public IReadOnlyDictionary<Guid, EvidenceChunk> EvidenceChunksById => _evidenceChunks;

    /// <summary>
    /// Returns a snapshot of workout sessions logged during this turn.
    /// </summary>
    /// <returns>An immutable snapshot of logged workout summaries.</returns>
    public IReadOnlyList<WorkoutLogSummaryDto> GetLoggedWorkouts()
    {
        lock (_stateLock)
        {
            return _loggedWorkouts.ToArray();
        }
    }

    /// <summary>
    /// Returns a snapshot of workout sets updated inline during this turn.
    /// </summary>
    /// <returns>An immutable snapshot of updated workout sets.</returns>
    public IReadOnlyList<WorkoutSetUpdatedDto> GetUpdatedSets()
    {
        lock (_stateLock)
        {
            return _updatedSets.ToArray();
        }
    }

    /// <summary>
    /// Marks <c>GetTrainingDiaryAnalysisAsync</c> completed for the current turn and records all calculation provenance IDs.
    /// </summary>
    /// <param name="analysis">Deterministic diary analysis snapshot.</param>
    public void RecordDiaryAnalysis(TrainingDiaryAnalysisDto analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        lock (_stateLock)
        {
            DiaryAnalysisCalled = true;
            LatestDiaryAnalysis = analysis;
        }

        foreach (string provId in analysis.CalculationProvenanceIds)
        {
            RecordCalculation(provId, "TrainingDiaryAnalysis");
        }
    }

    /// <summary>
    /// Marks <c>GetReadOnlyMedicalTrainingProfileAsync</c> completed for the current turn.
    /// </summary>
    /// <param name="profile">Read-only clinical and orthopedic safety profile.</param>
    public void RecordMedicalProfile(ReadOnlyMedicalTrainingProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        lock (_stateLock)
        {
            MedicalProfileCalled = true;
            LatestMedicalProfile = profile;
        }
    }

    /// <summary>
    /// Records the active training goal in the turn ledger.
    /// </summary>
    /// <param name="goal">Active or newly persisted <see cref="TrainingGoalDto"/>.</param>
    public void RecordActiveGoal(TrainingGoalDto? goal)
    {
        lock (_stateLock)
        {
            ActiveGoal = goal;
        }
    }

    /// <summary>
    /// Records a deterministically parsed and persisted workout session log.
    /// </summary>
    /// <param name="summary">Logged workout summary with <see cref="decimal"/> tonnage and <c>e1RM</c> metrics.</param>
    public void RecordLoggedWorkout(WorkoutLogSummaryDto summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        lock (_stateLock)
        {
            _loggedWorkouts.Add(summary);
        }

        foreach (string provId in summary.CalculationProvenanceIds)
        {
            RecordCalculation(provId, "LoggedWorkoutMetrics");
        }
    }

    /// <summary>
    /// Records an inline workout set update.
    /// </summary>
    /// <param name="updated">Updated workout set result.</param>
    public void RecordUpdatedSet(WorkoutSetUpdatedDto updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        lock (_stateLock)
        {
            _updatedSets.Add(updated);
        }

        RecordCalculation(updated.CalculationProvenanceId, "UpdatedWorkoutSetMetrics");
    }

    /// <summary>
    /// Registers a deterministic calculation provenance ID in the turn ledger.
    /// </summary>
    /// <param name="provenanceId">Calculation provenance ID.</param>
    /// <param name="summary">Calculation label.</param>
    public void RecordCalculation(string provenanceId, string summary)
    {
        if (!string.IsNullOrWhiteSpace(provenanceId))
        {
            _calculations[provenanceId] = summary ?? string.Empty;
        }
    }

    /// <summary>
    /// Registers retrieved sports-medicine <see cref="EvidenceChunk"/> records in the turn ledger.
    /// </summary>
    /// <param name="chunks">Retrieved consensus evidence chunks.</param>
    public void RecordEvidenceChunks(IEnumerable<EvidenceChunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        foreach (EvidenceChunk chunk in chunks)
        {
            _evidenceChunks[chunk.ChunkId] = chunk;
        }
    }
}
