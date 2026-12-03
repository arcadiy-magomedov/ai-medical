using System.Text.Json;
using System.Text.RegularExpressions;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Repositories;

/// <summary>
/// Least-privilege SQLCipher implementation of <see cref="ITrainerPatientScope"/> pinned to a single
/// verified <c>(UserId, PatientId)</c> in a dedicated <c>personal_trainer</c> Forum Topic (<c>MessageThreadId &gt; 0</c>).
/// Contains zero <c>INSERT</c>/<c>UPDATE</c>/<c>DELETE</c> SQL targeting clinical tables and zero encrypted blob access (ADR-009 &amp; ADR-010).
/// </summary>
public sealed partial class SqliteTrainerPatientScope : ITrainerPatientScope
{
    private static readonly Dictionary<string, string> _exerciseRelevantLoincAnalyteNames = new(StringComparer.Ordinal)
    {
        ["2276-4"] = "Ferritin",
        ["718-7"] = "Hemoglobin",
        ["4544-3"] = "Hematocrit",
        ["2160-0"] = "Creatinine",
        ["62238-1"] = "eGFR CKD-EPI",
        ["4548-4"] = "HbA1c",
        ["2345-7"] = "Glucose",
        ["1558-6"] = "Fasting Glucose",
        ["1989-3"] = "25-OH Vitamin D",
        ["3016-3"] = "TSH",
        ["1988-5"] = "CRP",
        ["2823-3"] = "Potassium",
        ["2951-2"] = "Sodium",
        ["2157-6"] = "Creatine Kinase",
    };

    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TrainerExecutionScope, TrainingGoalDto?, IReadOnlyList<PersistedWorkoutSessionSnapshot>, DateTimeOffset, int, TrainingDiaryAnalysisDto>? _diaryAnalyticsDelegate;
    private readonly string _canonicalPatientId;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteTrainerPatientScope"/> class.
    /// </summary>
    /// <param name="executionScope">Verified Personal Trainer execution scope (<c>MessageThreadId &gt; 0</c>).</param>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="diaryAnalyticsDelegate">Optional external deterministic calculator callback (for example, wired from <c>AiMedical.ClinicalEngine</c> in <c>Bot.Host</c>).</param>
    public SqliteTrainerPatientScope(
        TrainerExecutionScope executionScope,
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider,
        Func<TrainerExecutionScope, TrainingGoalDto?, IReadOnlyList<PersistedWorkoutSessionSnapshot>, DateTimeOffset, int, TrainingDiaryAnalysisDto>? diaryAnalyticsDelegate = null)
    {
        ArgumentNullException.ThrowIfNull(executionScope);
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _ = VaultKeyManager.ValidateAndFormatUuidV7(executionScope.UserId, nameof(executionScope));
        _canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(executionScope.PatientId, nameof(executionScope));

        ExecutionScope = executionScope;
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider;
        _diaryAnalyticsDelegate = diaryAnalyticsDelegate;
    }

    /// <inheritdoc />
    public TrainerExecutionScope ExecutionScope { get; }

    /// <inheritdoc />
    public async Task<TrainingGoalDto?> GetActiveTrainingGoalAsync(CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await ReadActiveTrainingGoalInternalAsync(connection, transaction: null, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<TrainingGoalDto> SetTrainingGoalAsync(SetTrainingGoalRequestDto request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string summary = ValidateSetTrainingGoalRequest(request);

        DateTimeOffset nowUtc = request.RequestedAtUtc ?? _timeProvider.GetUtcNow();
        Guid goalId = UuidV7.NewUuidV7(nowUtc);
        IReadOnlyList<string> normalizedEquipment = request.AvailableEquipment ?? [];

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                await ArchivePriorGoalsAndInsertNewAsync(connection, sqliteTx, goalId, summary, normalizedEquipment, nowUtc, request, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }

            return new TrainingGoalDto(
                GoalId: goalId,
                PatientId: ExecutionScope.PatientId,
                GoalType: request.GoalType,
                TargetSummary: summary,
                TargetWeightKg: request.TargetWeightKg,
                DaysPerWeek: request.DaysPerWeek,
                SessionMinutes: request.SessionMinutes,
                AvailableEquipment: normalizedEquipment,
                Status: TrainingGoalStatus.Active,
                CreatedAtUtc: nowUtc,
                UpdatedAtUtc: nowUtc);
        }
    }

    private static string ValidateSetTrainingGoalRequest(SetTrainingGoalRequestDto request)
    {
        string summary = request.TargetSummary?.Trim() ?? string.Empty;
        if (summary.Length is < 1 or > 500)
        {
            throw new ArgumentException("TargetSummary must be between 1 and 500 characters.", nameof(request));
        }

        if (request.DaysPerWeek is < 1 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "DaysPerWeek must be between 1 and 7.");
        }

        if (request.SessionMinutes is < 15 or > 240)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "SessionMinutes must be between 15 and 240.");
        }

        if (request.TargetWeightKg is decimal targetWeight && (targetWeight <= 0m || targetWeight > 450m))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "TargetWeightKg must be in (0m, 450m].");
        }

        return summary;
    }

    private async Task ArchivePriorGoalsAndInsertNewAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid goalId,
        string summary,
        IReadOnlyList<string> normalizedEquipment,
        DateTimeOffset nowUtc,
        SetTrainingGoalRequestDto request,
        CancellationToken ct)
    {
        string nowIso = SqliteValueCodec.FormatUtc(nowUtc);
        using (SqliteCommand archivePrior = connection.CreateCommand())
        {
            archivePrior.Transaction = transaction;
            archivePrior.CommandText = """
                UPDATE training_goals
                SET status = 'archived',
                    updated_at_utc = $now
                WHERE patient_id = $patient_id AND status = 'active';
                """;
            archivePrior.Parameters.AddWithValue("$now", nowIso);
            archivePrior.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            await archivePrior.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using SqliteCommand insertGoal = connection.CreateCommand();
        insertGoal.Transaction = transaction;
        insertGoal.CommandText = """
            INSERT INTO training_goals (
                goal_id, patient_id, goal_type, target_summary, target_weight_kg,
                days_per_week, session_minutes, available_equipment_json,
                status, created_at_utc, updated_at_utc
            ) VALUES (
                $goal_id, $patient_id, $goal_type, $summary, $target_weight,
                $days_per_week, $session_minutes, $equipment_json,
                'active', $now, $now
            );
            """;
        insertGoal.Parameters.AddWithValue("$goal_id", UuidV7.FormatCanonical(goalId));
        insertGoal.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        insertGoal.Parameters.AddWithValue("$goal_type", SqliteValueCodec.ToWireEnum(request.GoalType));
        insertGoal.Parameters.AddWithValue("$summary", summary);
        insertGoal.Parameters.AddWithValue("$target_weight", SqliteValueCodec.FormatNullableDecimalAsReal(request.TargetWeightKg));
        insertGoal.Parameters.AddWithValue("$days_per_week", request.DaysPerWeek);
        insertGoal.Parameters.AddWithValue("$session_minutes", request.SessionMinutes);
        insertGoal.Parameters.AddWithValue("$equipment_json", SqliteValueCodec.SerializeStringList(normalizedEquipment));
        insertGoal.Parameters.AddWithValue("$now", nowIso);
        await insertGoal.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<WorkoutSessionLoggedDto> LogWorkoutSessionAsync(
        LogWorkoutSessionRequestDto request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.RawUserFeedback) || request.Sets is null || request.Sets.Count == 0)
        {
            throw new ArgumentException("A logged workout session requires RawUserFeedback and at least one set.", nameof(request));
        }

        DateTimeOffset createdAtUtc = _timeProvider.GetUtcNow();
        Guid sessionId = UuidV7.NewUuidV7(createdAtUtc);
        string canonicalSessionId = UuidV7.FormatCanonical(sessionId);
        (List<WorkoutSetRecordDto> computedSets, decimal totalSessionTonnageKg) = BuildComputedSetsForNewSession(request, createdAtUtc);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                await InsertWorkoutSessionHeaderAsync(connection, sqliteTx, canonicalSessionId, request, createdAtUtc, ct).ConfigureAwait(false);
                foreach (WorkoutSetRecordDto setRecord in computedSets)
                {
                    await InsertWorkoutSetRowAsync(connection, sqliteTx, canonicalSessionId, setRecord, ct).ConfigureAwait(false);
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }

            return new WorkoutSessionLoggedDto(
                WorkoutSessionId: sessionId,
                PerformedAtUtc: request.PerformedAtUtc,
                TotalSessionTonnageKg: totalSessionTonnageKg,
                BodyweightKg: request.BodyweightKg,
                Sets: computedSets,
                CalculationProvenanceId: UuidV7.FormatCanonical(UuidV7.NewUuidV7(createdAtUtc)),
                RoutineId: request.RoutineId);
        }
    }

    private (List<WorkoutSetRecordDto> Sets, decimal TotalTonnageKg) BuildComputedSetsForNewSession(
        LogWorkoutSessionRequestDto request,
        DateTimeOffset createdAtUtc)
    {
        ExactClinicalAge ageAtSession = ExecutionScope.ResolveAgeAt(DateOnly.FromDateTime(request.PerformedAtUtc.UtcDateTime));
        List<WorkoutSetRecordDto> computedSets = new(request.Sets.Count);
        decimal totalTonnage = 0m;

        foreach (LoggedWorkoutSetInputDto setInput in request.Sets)
        {
            ValidateExerciseSlug(setInput.ExerciseCode, nameof(request));
            (decimal setTonnage, decimal? setE1Rm) = ComputeDeterministicSetMetrics(setInput.Reps, setInput.LoadKg, ageAtSession);
            totalTonnage += setTonnage;

            computedSets.Add(new WorkoutSetRecordDto(
                WorkoutSetId: UuidV7.NewUuidV7(createdAtUtc),
                SetOrder: setInput.SetOrder,
                ExerciseCode: setInput.ExerciseCode,
                ExerciseDisplayName: setInput.ExerciseDisplayName.Trim(),
                MovementPattern: setInput.MovementPattern,
                IsUnilateral: setInput.IsUnilateral,
                Reps: setInput.Reps,
                LoadKg: setInput.LoadKg,
                DurationSeconds: setInput.DurationSeconds,
                DistanceMeters: setInput.DistanceMeters,
                Rir: setInput.Rir,
                Rpe: setInput.Rpe,
                TonnageKg: setTonnage,
                EstimatedOneRepMaxKg: setE1Rm,
                PainFlag: setInput.PainFlag,
                PainLocation: setInput.PainFlag ? setInput.PainLocation : null,
                PainSeverity: setInput.PainFlag ? setInput.PainSeverity : null,
                PainNotes: setInput.PainFlag ? setInput.PainNotes : null));
        }

        return (computedSets, totalTonnage);
    }

    private async Task InsertWorkoutSessionHeaderAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalSessionId,
        LogWorkoutSessionRequestDto request,
        DateTimeOffset createdAtUtc,
        CancellationToken ct)
    {
        using SqliteCommand sessionCmd = connection.CreateCommand();
        sessionCmd.Transaction = transaction;
        sessionCmd.CommandText = """
            INSERT INTO workout_sessions (
                workout_session_id, patient_id, routine_id, performed_at_utc,
                duration_minutes, perceived_readiness, session_rpe, bodyweight_kg,
                raw_user_feedback, notes, created_at_utc
            ) VALUES (
                $session_id, $patient_id, $routine_id, $performed_at,
                $duration_min, $readiness, $session_rpe, $bodyweight_kg,
                $raw_feedback, $notes, $created_at
            );
            """;
        sessionCmd.Parameters.AddWithValue("$session_id", canonicalSessionId);
        sessionCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        sessionCmd.Parameters.AddWithValue("$routine_id", SqliteValueCodec.FormatNullableGuid(request.RoutineId));
        sessionCmd.Parameters.AddWithValue("$performed_at", SqliteValueCodec.FormatUtc(request.PerformedAtUtc));
        sessionCmd.Parameters.AddWithValue("$duration_min", SqliteValueCodec.FormatNullableObject(request.DurationMinutes));
        sessionCmd.Parameters.AddWithValue("$readiness", SqliteValueCodec.FormatNullableObject(request.PerceivedReadiness));
        sessionCmd.Parameters.AddWithValue("$session_rpe", SqliteValueCodec.FormatNullableObject(request.SessionRpe));
        sessionCmd.Parameters.AddWithValue("$bodyweight_kg", SqliteValueCodec.FormatNullableDecimalAsReal(request.BodyweightKg));
        sessionCmd.Parameters.AddWithValue("$raw_feedback", request.RawUserFeedback.Trim());
        sessionCmd.Parameters.AddWithValue("$notes", SqliteValueCodec.FormatNullableString(request.Notes));
        sessionCmd.Parameters.AddWithValue("$created_at", SqliteValueCodec.FormatUtc(createdAtUtc));
        await sessionCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task InsertWorkoutSetRowAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalSessionId,
        WorkoutSetRecordDto setRecord,
        CancellationToken ct)
    {
        using SqliteCommand setCmd = connection.CreateCommand();
        setCmd.Transaction = transaction;
        setCmd.CommandText = """
            INSERT INTO workout_sets (
                workout_set_id, workout_session_id, patient_id, set_order,
                exercise_code, exercise_display_name, movement_pattern, is_unilateral,
                reps, load_kg, duration_seconds, distance_meters, rir, rpe,
                pain_flag, pain_location, pain_severity, pain_notes
            ) VALUES (
                $set_id, $session_id, $patient_id, $set_order,
                $exercise_code, $display_name, $movement_pattern, $is_unilateral,
                $reps, $load_kg, $duration_sec, $distance_m, $rir, $rpe,
                $pain_flag, $pain_location, $pain_severity, $pain_notes
            );
            """;
        setCmd.Parameters.AddWithValue("$set_id", UuidV7.FormatCanonical(setRecord.WorkoutSetId));
        setCmd.Parameters.AddWithValue("$session_id", canonicalSessionId);
        setCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        setCmd.Parameters.AddWithValue("$set_order", setRecord.SetOrder);
        setCmd.Parameters.AddWithValue("$exercise_code", setRecord.ExerciseCode);
        setCmd.Parameters.AddWithValue("$display_name", setRecord.ExerciseDisplayName);
        setCmd.Parameters.AddWithValue("$movement_pattern", SqliteValueCodec.ToWireEnum(setRecord.MovementPattern));
        setCmd.Parameters.AddWithValue("$is_unilateral", setRecord.IsUnilateral ? 1 : 0);
        setCmd.Parameters.AddWithValue("$reps", setRecord.Reps);
        setCmd.Parameters.AddWithValue("$load_kg", SqliteValueCodec.FormatNullableDecimalAsReal(setRecord.LoadKg));
        setCmd.Parameters.AddWithValue("$duration_sec", SqliteValueCodec.FormatNullableObject(setRecord.DurationSeconds));
        setCmd.Parameters.AddWithValue("$distance_m", SqliteValueCodec.FormatNullableDecimalAsReal(setRecord.DistanceMeters));
        setCmd.Parameters.AddWithValue("$rir", SqliteValueCodec.FormatNullableObject(setRecord.Rir));
        setCmd.Parameters.AddWithValue("$rpe", SqliteValueCodec.FormatNullableDecimalAsReal(setRecord.Rpe));
        setCmd.Parameters.AddWithValue("$pain_flag", setRecord.PainFlag ? 1 : 0);
        setCmd.Parameters.AddWithValue("$pain_location", SqliteValueCodec.FormatNullableString(setRecord.PainLocation));
        setCmd.Parameters.AddWithValue("$pain_severity", SqliteValueCodec.FormatNullableObject(setRecord.PainSeverity));
        setCmd.Parameters.AddWithValue("$pain_notes", SqliteValueCodec.FormatNullableString(setRecord.PainNotes));
        await setCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<WorkoutSetUpdatedDto> UpdateWorkoutSetAsync(
        UpdateWorkoutSetRequestDto request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string canonicalSetId = VaultKeyManager.ValidateAndFormatUuidV7(request.WorkoutSetId, nameof(request));

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                (Guid sessionId, DateTimeOffset performedAtUtc, WorkoutSetRecordDto existingSet) = await LoadExistingSetForUpdateAsync(connection, sqliteTx, canonicalSetId, ct).ConfigureAwait(false);
                ExactClinicalAge sessionAge = ExecutionScope.ResolveAgeAt(DateOnly.FromDateTime(performedAtUtc.UtcDateTime));
                WorkoutSetRecordDto updatedSetDto = MergeWorkoutSetUpdates(existingSet, request, sessionAge);

                await ExecuteWorkoutSetUpdateSqlAsync(connection, sqliteTx, canonicalSetId, updatedSetDto, ct).ConfigureAwait(false);
                decimal recomputedSessionTonnage = await RecomputeSessionTonnageAsync(connection, sqliteTx, sessionId, sessionAge, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);

                return new WorkoutSetUpdatedDto(
                    WorkoutSessionId: sessionId,
                    UpdatedSet: updatedSetDto,
                    UpdatedSessionTonnageKg: recomputedSessionTonnage,
                    CalculationProvenanceId: UuidV7.FormatCanonical(UuidV7.NewUuidV7(_timeProvider.GetUtcNow())));
            }
        }
    }

    private async Task<(Guid SessionId, DateTimeOffset PerformedAtUtc, WorkoutSetRecordDto ExistingSet)> LoadExistingSetForUpdateAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalSetId,
        CancellationToken ct)
    {
        using SqliteCommand selectCmd = connection.CreateCommand();
        selectCmd.Transaction = transaction;
        selectCmd.CommandText = """
            SELECT wset.workout_session_id, ws.performed_at_utc,
                   wset.workout_set_id, wset.set_order, wset.exercise_code, wset.exercise_display_name,
                   wset.movement_pattern, wset.is_unilateral, wset.reps, wset.load_kg,
                   wset.duration_seconds, wset.distance_meters, wset.rir, wset.rpe,
                   wset.pain_flag, wset.pain_location, wset.pain_severity, wset.pain_notes
            FROM workout_sets AS wset
            INNER JOIN workout_sessions AS ws
                ON ws.patient_id = wset.patient_id
               AND ws.workout_session_id = wset.workout_session_id
            WHERE wset.workout_set_id = $set_id
              AND wset.patient_id = $patient_id;
            """;
        selectCmd.Parameters.AddWithValue("$set_id", canonicalSetId);
        selectCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

        SqliteDataReader reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Workout set '{canonicalSetId}' was not found for pinned patient '{_canonicalPatientId}'.");
            }

            Guid sessionId = SqliteValueCodec.ReadGuid(reader, 0);
            DateTimeOffset performedAtUtc = SqliteValueCodec.ParseUtc(reader.GetString(1));
            ExactClinicalAge ageAtSession = ExecutionScope.ResolveAgeAt(DateOnly.FromDateTime(performedAtUtc.UtcDateTime));
            return (sessionId, performedAtUtc, MapWorkoutSet(reader, startOrdinal: 2, ageAtSession));
        }
    }

    private static WorkoutSetRecordDto MergeWorkoutSetUpdates(
        WorkoutSetRecordDto existingSet,
        UpdateWorkoutSetRequestDto request,
        ExactClinicalAge sessionAge)
    {
        int updatedReps = request.Reps ?? existingSet.Reps;
        decimal? updatedLoadKg = request.LoadKg ?? existingSet.LoadKg;
        bool updatedPainFlag = request.PainFlag ?? existingSet.PainFlag;
        (decimal updatedSetTonnage, decimal? updatedSetE1Rm) = ComputeDeterministicSetMetrics(updatedReps, updatedLoadKg, sessionAge);

        return existingSet with
        {
            Reps = updatedReps,
            LoadKg = updatedLoadKg,
            DurationSeconds = request.DurationSeconds ?? existingSet.DurationSeconds,
            DistanceMeters = request.DistanceMeters ?? existingSet.DistanceMeters,
            Rir = request.Rir ?? existingSet.Rir,
            Rpe = request.Rpe ?? existingSet.Rpe,
            TonnageKg = updatedSetTonnage,
            EstimatedOneRepMaxKg = updatedSetE1Rm,
            PainFlag = updatedPainFlag,
            PainLocation = updatedPainFlag ? (request.PainLocation ?? existingSet.PainLocation) : null,
            PainSeverity = updatedPainFlag ? (request.PainSeverity ?? existingSet.PainSeverity) : null,
            PainNotes = updatedPainFlag ? (request.PainNotes ?? existingSet.PainNotes) : null,
        };
    }

    private async Task ExecuteWorkoutSetUpdateSqlAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalSetId,
        WorkoutSetRecordDto updated,
        CancellationToken ct)
    {
        using SqliteCommand updateCmd = connection.CreateCommand();
        updateCmd.Transaction = transaction;
        updateCmd.CommandText = """
            UPDATE workout_sets
            SET reps = $reps,
                load_kg = $load_kg,
                duration_seconds = $duration_sec,
                distance_meters = $distance_m,
                rir = $rir,
                rpe = $rpe,
                pain_flag = $pain_flag,
                pain_location = $pain_location,
                pain_severity = $pain_severity,
                pain_notes = $pain_notes
            WHERE workout_set_id = $set_id
              AND patient_id = $patient_id;
            """;
        updateCmd.Parameters.AddWithValue("$reps", updated.Reps);
        updateCmd.Parameters.AddWithValue("$load_kg", SqliteValueCodec.FormatNullableDecimalAsReal(updated.LoadKg));
        updateCmd.Parameters.AddWithValue("$duration_sec", SqliteValueCodec.FormatNullableObject(updated.DurationSeconds));
        updateCmd.Parameters.AddWithValue("$distance_m", SqliteValueCodec.FormatNullableDecimalAsReal(updated.DistanceMeters));
        updateCmd.Parameters.AddWithValue("$rir", SqliteValueCodec.FormatNullableObject(updated.Rir));
        updateCmd.Parameters.AddWithValue("$rpe", SqliteValueCodec.FormatNullableDecimalAsReal(updated.Rpe));
        updateCmd.Parameters.AddWithValue("$pain_flag", updated.PainFlag ? 1 : 0);
        updateCmd.Parameters.AddWithValue("$pain_location", SqliteValueCodec.FormatNullableString(updated.PainLocation));
        updateCmd.Parameters.AddWithValue("$pain_severity", SqliteValueCodec.FormatNullableObject(updated.PainSeverity));
        updateCmd.Parameters.AddWithValue("$pain_notes", SqliteValueCodec.FormatNullableString(updated.PainNotes));
        updateCmd.Parameters.AddWithValue("$set_id", canonicalSetId);
        updateCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        await updateCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<decimal> RecomputeSessionTonnageAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid sessionId,
        ExactClinicalAge sessionAge,
        CancellationToken ct)
    {
        decimal recomputedSessionTonnage = 0m;
        using SqliteCommand sessionSetsCmd = connection.CreateCommand();
        sessionSetsCmd.Transaction = transaction;
        sessionSetsCmd.CommandText = """
            SELECT reps, load_kg
            FROM workout_sets
            WHERE patient_id = $patient_id
              AND workout_session_id = $session_id;
            """;
        sessionSetsCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        sessionSetsCmd.Parameters.AddWithValue("$session_id", UuidV7.FormatCanonical(sessionId));

        SqliteDataReader setReader = await sessionSetsCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (setReader.ConfigureAwait(false))
        {
            while (await setReader.ReadAsync(ct).ConfigureAwait(false))
            {
                int r = setReader.GetInt32(0);
                decimal? l = SqliteValueCodec.ReadNullableDecimalFromReal(setReader, 1);
                (decimal setTonnage, _) = ComputeDeterministicSetMetrics(r, l, sessionAge);
                recomputedSessionTonnage += setTonnage;
            }
        }

        return recomputedSessionTonnage;
    }

    /// <inheritdoc />
    public async Task<TrainingDiaryAnalysisDto> GetTrainingDiaryAnalysisAsync(
        int lookbackDays,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lookbackDays, 0);

        DateTimeOffset asOfUtc = _timeProvider.GetUtcNow();
        int effectiveQueryWindowDays = Math.Max(lookbackDays, 28);
        DateTimeOffset windowStartUtc = asOfUtc.AddDays(-effectiveQueryWindowDays);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            TrainingGoalDto? activeGoal = await ReadActiveTrainingGoalInternalAsync(connection, transaction: null, ct).ConfigureAwait(false);
            List<PersistedWorkoutSessionSnapshot> sessions = await LoadWorkoutSessionsSinceAsync(connection, windowStartUtc, ct).ConfigureAwait(false);

            if (_diaryAnalyticsDelegate is not null)
            {
                return _diaryAnalyticsDelegate(ExecutionScope, activeGoal, sessions, asOfUtc, lookbackDays);
            }

            return BuildDefaultDiaryAnalysis(sessions, activeGoal, asOfUtc, lookbackDays);
        }
    }

    /// <inheritdoc />
    public async Task<ReadOnlyMedicalTrainingProfileDto> GetReadOnlyMedicalTrainingProfileAsync(CancellationToken ct)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        Guid snapshotId = UuidV7.NewUuidV7(nowUtc);

        SqliteConnection connection = await _connectionFactory.OpenReadOnlyMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            PatientProfile patient = await SqliteMedicalVaultRepository.ReadPatientByIdInternalAsync(
                connection,
                _canonicalPatientId,
                ct).ConfigureAwait(false) ?? throw new InvalidOperationException($"Bound patient '{_canonicalPatientId}' was not found.");

            List<Regex> civilNameScrubbers = BuildCivilNameScrubbers(
                patient.DisplayName,
                patient.LegalFullName,
                patient.VerifiedNameAliases);

            ExactClinicalAge currentAge = patient.GetAgeAt(DateOnly.FromDateTime(nowUtc.UtcDateTime));
            TrainingGoalDto? activeGoal = await ReadActiveTrainingGoalInternalAsync(connection, transaction: null, ct).ConfigureAwait(false);
            PediatricTrainingGuardrailsDto? pediatricGuardrails = currentAge.IsPediatric
                ? BuildPediatricGuardrails(currentAge.Years, activeGoal?.GoalType)
                : null;

            AnthropometricTrainingSummaryDto anthropometrics = await ProjectAnthropometricSummaryAsync(connection, nowUtc, ct).ConfigureAwait(false);
            List<OrthopedicConstraintDto> orthopedicConstraints = await ProjectOrthopedicConstraintsAsync(connection, nowUtc, ct).ConfigureAwait(false);
            SanitizeOrthopedicConstraintsInPlace(orthopedicConstraints, civilNameScrubbers);
            List<ChronicConditionConstraintDto> chronicConstraints = BuildChronicConditionConstraints(patient.ChronicConditions, civilNameScrubbers);
            List<ExerciseRelevantLabMarkerDto> relevantLabs = await ProjectExerciseRelevantLabsAsync(connection, civilNameScrubbers, ct).ConfigureAwait(false);
            List<MedicationExerciseWarningDto> medicationWarnings = await ProjectMedicationExerciseWarningsAsync(connection, nowUtc, civilNameScrubbers, ct).ConfigureAwait(false);

            string canonicalJson = SerializeMedicalSnapshotJson(
                snapshotId,
                nowUtc,
                currentAge,
                patient,
                chronicConstraints,
                orthopedicConstraints,
                anthropometrics,
                medicationWarnings,
                relevantLabs,
                civilNameScrubbers);

            return new ReadOnlyMedicalTrainingProfileDto(
                SnapshotId: snapshotId,
                CapturedAtUtc: nowUtc,
                ChronologicalAgeYears: currentAge.Years,
                SexAtBirth: patient.SexAtBirth,
                IsPediatricYouthAthlete: currentAge.IsPediatric,
                PediatricGuardrails: pediatricGuardrails,
                Anthropometrics: anthropometrics,
                ActiveInjuriesAndPainHistory: orthopedicConstraints,
                ChronicConditions: chronicConstraints,
                RelevantLabs: relevantLabs,
                ActiveMedicationWarnings: medicationWarnings,
                CanonicalSnapshotJson: canonicalJson,
                IsDemographicsConfirmed: patient.IsDemographicsConfirmed);
        }
    }

    private static void SanitizeOrthopedicConstraintsInPlace(
        List<OrthopedicConstraintDto> orthopedicConstraints,
        IReadOnlyList<Regex> civilNameScrubbers)
    {
        for (int i = 0; i < orthopedicConstraints.Count; i++)
        {
            OrthopedicConstraintDto item = orthopedicConstraints[i];
            orthopedicConstraints[i] = item with
            {
                ConditionLabel = SanitizeClinicalSafetyLabel(item.ConditionLabel, civilNameScrubbers, "orthopedic_constraint"),
                AffectedStructures = item.AffectedStructures
                    .Select(s => SanitizeClinicalSafetyLabel(s, civilNameScrubbers, "musculoskeletal_region"))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
            };
        }
    }

    private static string SerializeMedicalSnapshotJson(
        Guid snapshotId,
        DateTimeOffset nowUtc,
        ExactClinicalAge currentAge,
        PatientProfile patient,
        List<ChronicConditionConstraintDto> chronicConstraints,
        List<OrthopedicConstraintDto> orthopedicConstraints,
        AnthropometricTrainingSummaryDto anthropometrics,
        List<MedicationExerciseWarningDto> medicationWarnings,
        List<ExerciseRelevantLabMarkerDto> relevantLabs,
        IReadOnlyList<Regex> civilNameScrubbers)
    {
        var payload = new
        {
            snapshot_id = UuidV7.FormatCanonical(snapshotId),
            captured_at_utc = SqliteValueCodec.FormatUtc(nowUtc),
            demographics_confirmed = patient.IsDemographicsConfirmed,
            clinical_mode = SqliteValueCodec.ToWireEnum(currentAge.Mode),
            age_completed_years = currentAge.Years,
            sex_at_birth = SqliteValueCodec.ToWireEnum(patient.SexAtBirth),
            pediatric_guardrails_active = currentAge.IsPediatric,
            chronic_conditions = chronicConstraints
                .Select(c => SanitizeClinicalSafetyLabel(c.ConditionCodeOrLabel, civilNameScrubbers, "chronic_condition"))
                .ToArray(),
            active_orthopedic_constraints = orthopedicConstraints.Select(o => new
            {
                constraint_id = UuidV7.FormatCanonical(o.ConstraintId),
                condition = SanitizeClinicalSafetyLabel(o.ConditionLabel, civilNameScrubbers, "orthopedic_constraint"),
                acuity = SqliteValueCodec.ToWireEnum(o.Acuity),
                affected_structures = o.AffectedStructures
                    .Select(s => SanitizeClinicalSafetyLabel(s, civilNameScrubbers, "musculoskeletal_region"))
                    .ToArray(),
                contraindicated_vectors = o.ContraindicatedVectorsUnmodified,
            }).ToArray(),
            latest_anthropometrics = new
            {
                latest_measured_at_utc = anthropometrics.LatestMeasuredAtUtc.HasValue
                    ? SqliteValueCodec.FormatUtc(anthropometrics.LatestMeasuredAtUtc.Value)
                    : null,
                weight_kg = anthropometrics.LatestWeightKg,
                height_cm = anthropometrics.LatestHeightCm,
                bmi_kg_m2 = anthropometrics.LatestBmiKgPerM2,
                weight_change_30d_kg = anthropometrics.WeightChange30DayKg,
                weight_change_90d_kg = anthropometrics.WeightChange90DayKg,
            },
            exercise_relevant_medications = medicationWarnings.Select(m => new
            {
                regimen_id = UuidV7.FormatCanonical(m.RegimenId),
                substance = SanitizeClinicalSafetyLabel(m.SubstanceCanonicalNameEn, civilNameScrubbers, "medication"),
                warning_code = m.WarningCode,
            }).ToArray(),
            exercise_relevant_lab_flags = relevantLabs.Select(l => new
            {
                observation_id = UuidV7.FormatCanonical(l.ObservationId),
                loinc = l.LoincCode.Value,
                analyte = SanitizeClinicalSafetyLabel(l.AnalyteNameEn, civilNameScrubbers, "biomarker"),
                flag = SqliteValueCodec.ToWireEnum(l.AbnormalClassification),
            }).ToArray(),
        };

        return JsonSerializer.Serialize(payload);
    }

    /// <inheritdoc />
    public async Task<TrainingRoutineSavedDto> SaveTrainingRoutineAsync(
        TrainingRoutineProposalDto proposal,
        string medicalConstraintsSnapshotJson,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        SqliteValueCodec.EnsureJsonObject(medicalConstraintsSnapshotJson, nameof(medicalConstraintsSnapshotJson));
        (string canonicalRoutineId, string canonicalGoalId, string title) = ValidateRoutineProposalMetadata(proposal);

        DateTimeOffset savedAtUtc = _timeProvider.GetUtcNow();
        ExactClinicalAge currentAge = ExactClinicalAge.FromBirthDate(ExecutionScope.DateOfBirth, savedAtUtc);
        if (currentAge.IsPediatric)
        {
            ValidatePediatricRoutineProposal(proposal, currentAge.Years);
        }

        string prescribedPlanJson = JsonSerializer.Serialize(proposal);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                Guid? supersededRoutineId = await SupersedeActiveRoutineIfAnyAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                await InsertRoutineRowAsync(
                    connection,
                    sqliteTx,
                    canonicalRoutineId,
                    canonicalGoalId,
                    title,
                    proposal,
                    medicalConstraintsSnapshotJson,
                    prescribedPlanJson,
                    savedAtUtc,
                    ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);

                return new TrainingRoutineSavedDto(
                    RoutineId: proposal.RoutineId,
                    GoalId: proposal.GoalId,
                    Status: TrainingRoutineStatus.Active,
                    BasedOnDiaryThroughUtc: proposal.BasedOnDiaryThroughUtc,
                    AnalyzedSessionCount: proposal.AnalyzedSessionCount,
                    SavedAtUtc: savedAtUtc,
                    SupersededRoutineId: supersededRoutineId);
            }
        }
    }

    private static (string CanonicalRoutineId, string CanonicalGoalId, string Title) ValidateRoutineProposalMetadata(
        TrainingRoutineProposalDto proposal)
    {
        string canonicalRoutineId = VaultKeyManager.ValidateAndFormatUuidV7(proposal.RoutineId, nameof(proposal));
        string canonicalGoalId = VaultKeyManager.ValidateAndFormatUuidV7(proposal.GoalId, nameof(proposal));

        string title = proposal.Title?.Trim() ?? string.Empty;
        if (title.Length is < 1 or > 200)
        {
            throw new ArgumentException("Routine Title must be between 1 and 200 characters.", nameof(proposal));
        }

        if (proposal.ExertionalRedFlagStopTriggered && proposal.WorkoutDays.Count > 0)
        {
            throw new ArgumentException("ExertionalRedFlagStopTriggered routines must contain zero prescribed WorkoutDays.", nameof(proposal));
        }

        return (canonicalRoutineId, canonicalGoalId, title);
    }

    private async Task<Guid?> SupersedeActiveRoutineIfAnyAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken ct)
    {
        Guid? supersededRoutineId = null;
        using (SqliteCommand findActive = connection.CreateCommand())
        {
            findActive.Transaction = transaction;
            findActive.CommandText = """
                SELECT routine_id
                FROM training_routines
                WHERE patient_id = $patient_id AND status = 'active';
                """;
            findActive.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            object? activeScalar = await findActive.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (activeScalar is string activeIdText)
            {
                supersededRoutineId = Guid.ParseExact(activeIdText, "D");
            }
        }

        if (supersededRoutineId.HasValue)
        {
            using SqliteCommand supersedeCmd = connection.CreateCommand();
            supersedeCmd.Transaction = transaction;
            supersedeCmd.CommandText = """
                UPDATE training_routines
                SET status = 'superseded'
                WHERE patient_id = $patient_id AND routine_id = $routine_id;
                """;
            supersedeCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            supersedeCmd.Parameters.AddWithValue("$routine_id", UuidV7.FormatCanonical(supersededRoutineId.Value));
            await supersedeCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return supersededRoutineId;
    }

    private async Task InsertRoutineRowAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalRoutineId,
        string canonicalGoalId,
        string title,
        TrainingRoutineProposalDto proposal,
        string medicalConstraintsSnapshotJson,
        string prescribedPlanJson,
        DateTimeOffset savedAtUtc,
        CancellationToken ct)
    {
        using SqliteCommand insertCmd = connection.CreateCommand();
        insertCmd.Transaction = transaction;
        insertCmd.CommandText = """
            INSERT INTO training_routines (
                routine_id, patient_id, goal_id, title,
                based_on_diary_through_utc, analyzed_session_count,
                medical_constraints_snapshot_json, prescribed_plan_json,
                status, created_at_utc
            ) VALUES (
                $routine_id, $patient_id, $goal_id, $title,
                $diary_through, $session_count,
                $medical_json, $plan_json,
                'active', $created_at
            );
            """;
        insertCmd.Parameters.AddWithValue("$routine_id", canonicalRoutineId);
        insertCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        insertCmd.Parameters.AddWithValue("$goal_id", canonicalGoalId);
        insertCmd.Parameters.AddWithValue("$title", title);
        insertCmd.Parameters.AddWithValue("$diary_through", SqliteValueCodec.FormatUtc(proposal.BasedOnDiaryThroughUtc));
        insertCmd.Parameters.AddWithValue("$session_count", proposal.AnalyzedSessionCount);
        insertCmd.Parameters.AddWithValue("$medical_json", medicalConstraintsSnapshotJson);
        insertCmd.Parameters.AddWithValue("$plan_json", prescribedPlanJson);
        insertCmd.Parameters.AddWithValue("$created_at", SqliteValueCodec.FormatUtc(savedAtUtc));
        await insertCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void ValidatePediatricRoutineProposal(TrainingRoutineProposalDto proposal, int ageYears)
    {
        foreach (PrescribedWorkoutDayDto day in proposal.WorkoutDays)
        {
            foreach (PrescribedExerciseDto exercise in day.Exercises)
            {
                if (ageYears < 7 && exercise.TargetLoadKg is > 0m)
                {
                    throw new InvalidOperationException("Structured external barbell/dumbbell load is prohibited for children under 7 years.");
                }

                if (exercise.TargetRepsMin < 8 || exercise.TargetRepsMax > 15 || exercise.TargetRepsMin > exercise.TargetRepsMax)
                {
                    throw new InvalidOperationException("Youth < 18y resistance prescriptions must enforce submaximal 8..15 target repetitions (1RM and < 6-rep max testing forbidden).");
                }

                if (exercise.TargetRpe is > 8.0m)
                {
                    throw new InvalidOperationException("Youth < 18y resistance prescriptions must cap TargetRpe at <= 8.0m.");
                }

                if (exercise.TargetRir is < 2)
                {
                    throw new InvalidOperationException("Youth < 18y resistance prescriptions must maintain TargetRir >= 2.");
                }
            }
        }
    }

    private static void ValidateExerciseSlug(string exerciseCode, string paramName)
    {
        if (string.IsNullOrWhiteSpace(exerciseCode))
        {
            throw new ArgumentException("ExerciseCode must not be blank.", paramName);
        }

        if (exerciseCode.Length is < 2 or > 80 || exerciseCode[0] == '_' || exerciseCode[^1] == '_')
        {
            throw new ArgumentException($"Invalid canonical snake_case ExerciseCode '{exerciseCode}'.", paramName);
        }

        for (int i = 0; i < exerciseCode.Length; i++)
        {
            char c = exerciseCode[i];
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                throw new ArgumentException($"Invalid character '{c}' in ExerciseCode '{exerciseCode}'.", paramName);
            }
        }
    }

    private static (decimal TonnageKg, decimal? ConsensusE1RmKg) ComputeDeterministicSetMetrics(
        int reps,
        decimal? loadKg,
        ExactClinicalAge ageAtSession)
    {
        if (loadKg is not decimal positiveLoad || positiveLoad <= 0m || reps <= 0)
        {
            return (0m, null);
        }

        decimal tonnage = reps * positiveLoad;
        if (ageAtSession.IsPediatric || reps > 12)
        {
            return (tonnage, null);
        }

        if (reps == 1)
        {
            return (tonnage, Math.Round(positiveLoad, 2, MidpointRounding.AwayFromZero));
        }

        decimal epley = positiveLoad * (1m + (reps / 30m));
        decimal brzycki = positiveLoad * (36m / (37m - reps));
        decimal consensus = Math.Round((epley + brzycki) / 2m, 2, MidpointRounding.AwayFromZero);
        return (tonnage, consensus);
    }

    private TrainingDiaryAnalysisDto BuildDefaultDiaryAnalysis(
        List<PersistedWorkoutSessionSnapshot> sessions,
        TrainingGoalDto? activeGoal,
        DateTimeOffset asOfUtc,
        int lookbackDays)
    {
        DateTimeOffset lookbackCutoff = asOfUtc.AddDays(-lookbackDays);
        List<PersistedWorkoutSessionSnapshot> inLookback = sessions
            .Where(s => s.PerformedAtUtc >= lookbackCutoff && s.PerformedAtUtc <= asOfUtc)
            .OrderBy(static s => s.PerformedAtUtc)
            .ToList();

        DateTimeOffset diaryThroughUtc = sessions.Count > 0 ? sessions.Max(static s => s.PerformedAtUtc) : asOfUtc;
        (decimal acute7d, decimal chronic28dAvg, decimal? coupledAcwr, decimal? wowDeltaPct) = ComputeRolling28DayWorkload(sessions, asOfUtc);

        AcwrRiskZone riskZone = ResolveAcwrZone(coupledAcwr);
        bool volumeSpike = (wowDeltaPct is > 15.0m) || (coupledAcwr is > 1.30m);
        decimal? adherencePct = ComputeOptionalAdherence(activeGoal, inLookback.Count, lookbackDays);

        ExactClinicalAge currentAge = ExactClinicalAge.FromBirthDate(ExecutionScope.DateOfBirth, asOfUtc);
        List<ExerciseProgressionSummaryDto> progressions = BuildExerciseProgressions(inLookback, currentAge);
        List<PainRegressionAlertDto> painAlerts = BuildPainAlerts(sessions, asOfUtc);

        bool deloadRecommended = riskZone == AcwrRiskZone.HighInjuryRiskSpike
            || progressions.Any(static p => p.ProgressionState == ExerciseProgressionState.DeloadRecommended);

        return new TrainingDiaryAnalysisDto(
            BasedOnDiaryThroughUtc: diaryThroughUtc,
            LookbackDays: lookbackDays,
            AnalyzedSessionCount: inLookback.Count,
            Acute7DayTonnageKg: acute7d,
            Chronic28DayWeeklyAverageTonnageKg: chronic28dAvg,
            AcuteChronicWorkloadRatio: coupledAcwr,
            WeekOverWeekTonnageDeltaPercent: wowDeltaPct,
            WorkloadRiskZone: riskZone,
            WeeklyVolumeSpikeDetected: volumeSpike,
            DeloadRecommended: deloadRecommended,
            AdherencePercentage: adherencePct,
            ExerciseProgressions: progressions,
            PainRegressionAlerts: painAlerts,
            CalculationProvenanceIds: [UuidV7.FormatCanonical(UuidV7.NewUuidV7(asOfUtc))]);
    }

    private static (decimal Acute7d, decimal Chronic28dAvg, decimal? CoupledAcwr, decimal? WowDeltaPct) ComputeRolling28DayWorkload(
        List<PersistedWorkoutSessionSnapshot> sessions,
        DateTimeOffset asOfUtc)
    {
        decimal[] weeklyTonnage = new decimal[4];
        foreach (PersistedWorkoutSessionSnapshot session in sessions)
        {
            double ageDays = (asOfUtc - session.PerformedAtUtc).TotalDays;
            if (ageDays is >= 0.0 and <= 28.0)
            {
                int bucket = ResolveWeeklyBucketIndex(ageDays);
                weeklyTonnage[bucket] += session.Sets.Sum(static s => s.TonnageKg);
            }
        }

        decimal acute7d = weeklyTonnage[0];
        decimal chronic28dAvg = Math.Round((weeklyTonnage[0] + weeklyTonnage[1] + weeklyTonnage[2] + weeklyTonnage[3]) / 4m, 2, MidpointRounding.AwayFromZero);

        DateTimeOffset earliestSessionUtc = sessions.Count > 0 ? sessions.Min(static s => s.PerformedAtUtc) : asOfUtc;
        bool hasChronicHistory = sessions.Count >= 4
            && (asOfUtc - earliestSessionUtc).TotalDays >= 14.0
            && (weeklyTonnage[1] + weeklyTonnage[2] + weeklyTonnage[3]) > 0m
            && chronic28dAvg > 0m;

        decimal? coupledAcwr = hasChronicHistory ? Math.Round(acute7d / chronic28dAvg, 2, MidpointRounding.AwayFromZero) : null;
        decimal? wowDeltaPct = weeklyTonnage[1] > 0m
            ? Math.Round(((weeklyTonnage[0] - weeklyTonnage[1]) / weeklyTonnage[1]) * 100m, 2, MidpointRounding.AwayFromZero)
            : null;
        return (acute7d, chronic28dAvg, coupledAcwr, wowDeltaPct);
    }

    private static int ResolveWeeklyBucketIndex(double ageDays)
    {
        if (ageDays <= 7.0)
        {
            return 0;
        }

        if (ageDays <= 14.0)
        {
            return 1;
        }

        return ageDays <= 21.0 ? 2 : 3;
    }

    private static decimal? ComputeOptionalAdherence(TrainingGoalDto? activeGoal, int completedSessions, int lookbackDays)
    {
        if (activeGoal is null)
        {
            return null;
        }

        decimal planned = activeGoal.DaysPerWeek * (Math.Max(lookbackDays, 1) / 7m);
        if (planned <= 0m)
        {
            return null;
        }

        decimal rawAdherence = (completedSessions / planned) * 100m;
        return Math.Round(Math.Min(100m, rawAdherence), 2, MidpointRounding.AwayFromZero);
    }

    private static AcwrRiskZone ResolveAcwrZone(decimal? coupledAcwr)
    {
        if (!coupledAcwr.HasValue)
        {
            return AcwrRiskZone.InsufficientChronicHistory;
        }

        decimal value = coupledAcwr.Value;
        if (value < 0.80m)
        {
            return AcwrRiskZone.UndertrainingOrDeload;
        }

        if (value <= 1.30m)
        {
            return AcwrRiskZone.OptimalSweetSpot;
        }

        return value <= 1.50m
            ? AcwrRiskZone.ElevatedCautionZone
            : AcwrRiskZone.HighInjuryRiskSpike;
    }

    private static List<ExerciseProgressionSummaryDto> BuildExerciseProgressions(
        List<PersistedWorkoutSessionSnapshot> chronologicalSessions,
        ExactClinicalAge currentAge)
    {
        var grouped = new Dictionary<(string Code, bool Unilateral), List<(DateTimeOffset PerformedAt, List<WorkoutSetRecordDto> Sets)>>();
        foreach (PersistedWorkoutSessionSnapshot session in chronologicalSessions)
        {
            foreach (IGrouping<(string ExerciseCode, bool IsUnilateral), WorkoutSetRecordDto> setGroup in session.Sets.GroupBy(static s => (s.ExerciseCode, s.IsUnilateral)))
            {
                if (!grouped.TryGetValue(setGroup.Key, out List<(DateTimeOffset, List<WorkoutSetRecordDto>)>? list))
                {
                    list = [];
                    grouped[setGroup.Key] = list;
                }

                list.Add((session.PerformedAtUtc, setGroup.ToList()));
            }
        }

        List<ExerciseProgressionSummaryDto> summaries = [];
        foreach (KeyValuePair<(string Code, bool Unilateral), List<(DateTimeOffset PerformedAt, List<WorkoutSetRecordDto> Sets)>> entry in grouped.OrderBy(static kv => kv.Key.Code, StringComparer.Ordinal))
        {
            summaries.Add(BuildSingleExerciseSummary(entry.Key.Code, entry.Key.Unilateral, entry.Value, currentAge));
        }

        return summaries;
    }

    private static ExerciseProgressionSummaryDto BuildSingleExerciseSummary(
        string exerciseCode,
        bool isUnilateral,
        List<(DateTimeOffset PerformedAt, List<WorkoutSetRecordDto> Sets)> exposures,
        ExactClinicalAge currentAge)
    {
        List<WorkoutSetRecordDto> latestSets = exposures[^1].Sets;
        WorkoutSetRecordDto representative = latestSets[0];
        decimal latestTonnage = latestSets.Sum(static s => s.TonnageKg);
        WorkoutSetRecordDto? topSet = latestSets
            .OrderByDescending(static s => s.EstimatedOneRepMaxKg ?? s.TonnageKg)
            .ThenByDescending(static s => s.LoadKg ?? 0m)
            .FirstOrDefault();

        decimal? latestE1Rm = MaxNullableE1Rm(latestSets);
        decimal? previousBestE1Rm = exposures.Count >= 2
            ? MaxNullableE1Rm(exposures.Take(exposures.Count - 1).SelectMany(static e => e.Sets))
            : null;
        decimal? deltaE1Rm = latestE1Rm.HasValue && previousBestE1Rm.HasValue ? latestE1Rm.Value - previousBestE1Rm.Value : null;
        decimal? meanRpe = ComputeMeanWorkingRpe(latestSets);
        bool hasRecentPain = exposures.TakeLast(2).SelectMany(static e => e.Sets).Any(static s => s.PainFlag);

        ExerciseProgressionState state = ClassifyProgressionState(exposures, hasRecentPain, latestE1Rm, previousBestE1Rm, latestTonnage, meanRpe);
        List<string> guardCodes = [];
        if (currentAge.IsPediatric)
        {
            guardCodes.Add("PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN");
        }
        else if (latestSets.Any(static s => s.Reps > 12 && s.LoadKg is > 0m))
        {
            guardCodes.Add("E1RM_REP_DOMAIN_EXCEEDED_OVER_12_REPS");
        }

        return new ExerciseProgressionSummaryDto(
            ExerciseCode: exerciseCode,
            ExerciseDisplayName: representative.ExerciseDisplayName,
            MovementPattern: representative.MovementPattern,
            IsUnilateral: isUnilateral,
            ProgressionState: state,
            ExposureCount: exposures.Count,
            LatestExposureTonnageKg: latestTonnage,
            LatestTopSetLoadKg: topSet?.LoadKg,
            LatestTopSetReps: topSet?.Reps,
            LatestEstimatedOneRepMaxKg: latestE1Rm,
            PreviousEstimatedOneRepMaxKg: previousBestE1Rm,
            EstimatedOneRepMaxDeltaKg: deltaE1Rm,
            MeanWorkingRpe: meanRpe,
            HasActivePainFlag: hasRecentPain,
            GuardCodes: guardCodes);
    }

    private static decimal? MaxNullableE1Rm(IEnumerable<WorkoutSetRecordDto> sets)
    {
        decimal? best = null;
        foreach (WorkoutSetRecordDto s in sets)
        {
            if (s.EstimatedOneRepMaxKg is decimal val && (!best.HasValue || val > best.Value))
            {
                best = val;
            }
        }

        return best;
    }

    private static decimal? ComputeMeanWorkingRpe(List<WorkoutSetRecordDto> sets)
    {
        List<decimal> samples = [];
        foreach (WorkoutSetRecordDto s in sets)
        {
            decimal? effective = s.Rpe ?? (s.Rir.HasValue ? 10m - s.Rir.Value : null);
            if (effective.HasValue)
            {
                samples.Add(effective.Value);
            }
        }

        return samples.Count > 0 ? Math.Round(samples.Average(), 2, MidpointRounding.AwayFromZero) : null;
    }

    private static ExerciseProgressionState ClassifyProgressionState(
        List<(DateTimeOffset PerformedAt, List<WorkoutSetRecordDto> Sets)> exposures,
        bool hasRecentPain,
        decimal? latestE1Rm,
        decimal? previousBestE1Rm,
        decimal latestTonnage,
        decimal? meanRpe)
    {
        if (hasRecentPain)
        {
            return ExerciseProgressionState.PainLimitedRegression;
        }

        if (exposures.Count < 2)
        {
            return ExerciseProgressionState.InsufficientExposures;
        }

        decimal prevTonnage = exposures[^2].Sets.Sum(static s => s.TonnageKg);
        if ((latestE1Rm.HasValue && previousBestE1Rm.HasValue && latestE1Rm.Value > previousBestE1Rm.Value * 1.005m)
            || (prevTonnage > 0m && latestTonnage >= prevTonnage * 1.05m))
        {
            return ExerciseProgressionState.ProgressiveOverloadAchieved;
        }

        if (exposures.Count >= 3 && latestE1Rm.HasValue && previousBestE1Rm.HasValue && latestE1Rm.Value < previousBestE1Rm.Value * 0.95m && meanRpe is >= 8.5m)
        {
            return ExerciseProgressionState.DeloadRecommended;
        }

        if (exposures.Count >= 3 && meanRpe is >= 8.0m)
        {
            return ExerciseProgressionState.PlateauDetected;
        }

        return ExerciseProgressionState.Maintaining;
    }

    private static List<PainRegressionAlertDto> BuildPainAlerts(
        List<PersistedWorkoutSessionSnapshot> sessions,
        DateTimeOffset asOfUtc)
    {
        DateTimeOffset cutoff28d = asOfUtc.AddDays(-28);
        List<PersistedWorkoutSessionSnapshot> windowSessions = sessions
            .Where(s => s.PerformedAtUtc >= cutoff28d)
            .OrderBy(static s => s.PerformedAtUtc)
            .ToList();

        Dictionary<MovementPattern, int> patternPainSessions = CountPatternPainSessions(windowSessions);
        List<PainRegressionAlertDto> alerts = [];

        foreach (IGrouping<string, WorkoutSetRecordDto> byExercise in windowSessions.SelectMany(static s => s.Sets).GroupBy(static s => s.ExerciseCode, StringComparer.Ordinal))
        {
            PainRegressionAlertDto? alert = TryCreateExercisePainAlert(byExercise.Key, byExercise.ToList(), patternPainSessions);
            if (alert is not null)
            {
                alerts.Add(alert);
            }
        }

        return alerts;
    }

    private static Dictionary<MovementPattern, int> CountPatternPainSessions(List<PersistedWorkoutSessionSnapshot> windowSessions)
    {
        Dictionary<MovementPattern, int> counts = [];
        foreach (PersistedWorkoutSessionSnapshot s in windowSessions)
        {
            foreach (MovementPattern pattern in s.Sets.Where(static x => x.PainFlag).Select(static x => x.MovementPattern).Distinct())
            {
                counts[pattern] = counts.GetValueOrDefault(pattern) + 1;
            }
        }

        return counts;
    }

    private static PainRegressionAlertDto? TryCreateExercisePainAlert(
        string exerciseCode,
        List<WorkoutSetRecordDto> sets,
        Dictionary<MovementPattern, int> patternPainSessions)
    {
        List<WorkoutSetRecordDto> painSets = sets.Where(static s => s.PainFlag).ToList();
        if (painSets.Count == 0)
        {
            return null;
        }

        WorkoutSetRecordDto lastPain = painSets[^1];
        int? maxSeverity = painSets.Any(static s => s.PainSeverity.HasValue)
            ? painSets.Where(static s => s.PainSeverity.HasValue).Max(static s => s.PainSeverity!.Value)
            : null;
        decimal? lastPainFreeLoad = sets.Any(static s => !s.PainFlag && s.LoadKg.HasValue)
            ? sets.Where(static s => !s.PainFlag && s.LoadKg.HasValue).Select(static s => s.LoadKg!.Value).Last()
            : null;

        bool recurrentPattern = patternPainSessions.GetValueOrDefault(lastPain.MovementPattern) >= 2 || maxSeverity is >= 7;
        return new PainRegressionAlertDto(
            ExerciseCode: exerciseCode,
            MovementPattern: lastPain.MovementPattern,
            PainLocation: lastPain.PainLocation,
            MaxPainSeverity: maxSeverity,
            LastPainFreeLoadKg: lastPainFreeLoad,
            PainTriggerLoadKg: lastPain.LoadKg,
            AlertCode: recurrentPattern ? "RECURRENT_MOVEMENT_PATTERN_PAIN_ALERT" : "PAIN_FLAG_ACTIVE_EXERCISE_BLOCK");
    }

    private static PediatricTrainingGuardrailsDto BuildPediatricGuardrails(int ageYears, TrainingGoalType? activeGoalType)
    {
        List<string> guards = ["PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN"];
        if (activeGoalType is TrainingGoalType.FatLoss or TrainingGoalType.BodyRecomposition)
        {
            guards.Add("PEDIATRIC_GROWTH_SAFE_BODY_COMPOSITION_GUARD");
        }

        if (ageYears < 7)
        {
            guards.Add("PEDIATRIC_UNDER_7Y_PLAY_AND_MOTOR_SKILLS_ONLY");
            return new PediatricTrainingGuardrailsDto(
                StructuredExternalLoadAllowed: false,
                OneRmOrSubSixRepMaxTestingAllowed: false,
                MinimumTargetReps: 10,
                MaximumTargetReps: 15,
                MaxAllowedRpe: 6.0m,
                MinRequiredRir: 4,
                MaxWeeklyLoadIncrementPercent: 0m,
                GuardCodes: guards);
        }

        if (ageYears <= 11)
        {
            return new PediatricTrainingGuardrailsDto(
                StructuredExternalLoadAllowed: true,
                OneRmOrSubSixRepMaxTestingAllowed: false,
                MinimumTargetReps: 10,
                MaximumTargetReps: 15,
                MaxAllowedRpe: 7.0m,
                MinRequiredRir: 3,
                MaxWeeklyLoadIncrementPercent: 5.0m,
                GuardCodes: guards);
        }

        decimal weeklyLoadCap = ageYears <= 14 ? 5.0m : 7.5m;
        return new PediatricTrainingGuardrailsDto(
            StructuredExternalLoadAllowed: true,
            OneRmOrSubSixRepMaxTestingAllowed: false,
            MinimumTargetReps: 8,
            MaximumTargetReps: 15,
            MaxAllowedRpe: 8.0m,
            MinRequiredRir: 2,
            MaxWeeklyLoadIncrementPercent: weeklyLoadCap,
            GuardCodes: guards);
    }

    private async Task<AnthropometricTrainingSummaryDto> ProjectAnthropometricSummaryAsync(
        SqliteConnection readOnlyConnection,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        using SqliteCommand cmd = readOnlyConnection.CreateCommand();
        cmd.CommandText = """
            SELECT measured_at_utc, weight_kg, height_cm, bmi_kg_m2
            FROM anthropometrics_timeseries
            WHERE patient_id = $patient_id
            ORDER BY measured_at_utc DESC
            LIMIT 60;
            """;
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

        List<(DateTimeOffset MeasuredAt, decimal? Weight, decimal? Height, decimal? Bmi)> rows = [];
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add((
                    SqliteValueCodec.ParseUtc(reader.GetString(0)),
                    SqliteValueCodec.ReadNullableDecimalFromReal(reader, 1),
                    SqliteValueCodec.ReadNullableDecimalFromReal(reader, 2),
                    SqliteValueCodec.ReadNullableDecimalFromReal(reader, 3)));
            }
        }

        if (rows.Count == 0)
        {
            return new AnthropometricTrainingSummaryDto(null, null, null, null, null, null, null);
        }

        decimal? latestWeight = rows.FirstOrDefault(static r => r.Weight.HasValue).Weight;
        decimal? latestHeight = rows.FirstOrDefault(static r => r.Height.HasValue).Height;
        decimal? latestBmi = rows.FirstOrDefault(static r => r.Bmi.HasValue).Bmi;
        if (!latestBmi.HasValue && latestWeight.HasValue && latestHeight is > 0m)
        {
            decimal hm = latestHeight.Value / 100m;
            latestBmi = Math.Round(latestWeight.Value / (hm * hm), 2, MidpointRounding.AwayFromZero);
        }

        return new AnthropometricTrainingSummaryDto(
            LatestWeightKg: latestWeight,
            LatestHeightCm: latestHeight,
            LatestBmiKgPerM2: latestBmi,
            WeightChange30DayKg: ComputeWeightDelta(rows, latestWeight, nowUtc.AddDays(-30)),
            WeightChange90DayKg: ComputeWeightDelta(rows, latestWeight, nowUtc.AddDays(-90)),
            PediatricBmiForAgeZScore: null,
            LatestMeasuredAtUtc: rows[0].MeasuredAt);
    }

    private static decimal? ComputeWeightDelta(
        List<(DateTimeOffset MeasuredAt, decimal? Weight, decimal? Height, decimal? Bmi)> descRows,
        decimal? latestWeight,
        DateTimeOffset targetAnchorUtc)
    {
        if (!latestWeight.HasValue)
        {
            return null;
        }

        var baseline = descRows
            .Where(r => r.Weight.HasValue && r.MeasuredAt <= targetAnchorUtc)
            .OrderByDescending(static r => r.MeasuredAt)
            .FirstOrDefault();

        return baseline.Weight.HasValue
            ? Math.Round(latestWeight.Value - baseline.Weight.Value, 2, MidpointRounding.AwayFromZero)
            : null;
    }

    private async Task<List<OrthopedicConstraintDto>> ProjectOrthopedicConstraintsAsync(
        SqliteConnection readOnlyConnection,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        List<OrthopedicConstraintDto> constraints = [];
        await AppendSymptomEpisodeOrthopedicConstraintsAsync(readOnlyConnection, nowUtc, constraints, ct).ConfigureAwait(false);
        await AppendPainFlaggedSetConstraintsAsync(readOnlyConnection, nowUtc, constraints, ct).ConfigureAwait(false);
        return constraints;
    }

    private async Task AppendSymptomEpisodeOrthopedicConstraintsAsync(
        SqliteConnection readOnlyConnection,
        DateTimeOffset nowUtc,
        List<OrthopedicConstraintDto> constraints,
        CancellationToken ct)
    {
        using SqliteCommand episodeCmd = readOnlyConnection.CreateCommand();
        episodeCmd.CommandText = """
            SELECT episode_id, symptom_canonical_en, severity_1_to_10, onset_at_utc, resolved_at_utc, context_tags_json
            FROM symptom_episodes
            WHERE patient_id = $patient_id
              AND body_system IN ('musculoskeletal', 'neurologic', 'cardiovascular', 'respiratory')
            ORDER BY onset_at_utc DESC
            LIMIT 25;
            """;
        episodeCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

        SqliteDataReader reader = await episodeCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                Guid episodeId = SqliteValueCodec.ReadGuid(reader, 0);
                string symptomEn = reader.GetString(1);
                int? severity = SqliteValueCodec.ReadNullableInt32(reader, 2);
                DateTimeOffset onsetUtc = SqliteValueCodec.ParseUtc(reader.GetString(3));
                DateTimeOffset? resolvedUtc = SqliteValueCodec.ReadNullableUtc(reader, 4);
                IReadOnlyList<string> tags = SqliteValueCodec.DeserializeStringList(reader.GetString(5));

                InjuryAcuity acuity = ResolveEpisodeAcuity(onsetUtc, resolvedUtc, severity, nowUtc);
                (IReadOnlyList<string> structures, IReadOnlyList<string> vectors) = InferBiomechanicalRestrictions(symptomEn, tags);
                constraints.Add(new OrthopedicConstraintDto(episodeId, symptomEn, acuity, structures, vectors));
            }
        }
    }

    private async Task AppendPainFlaggedSetConstraintsAsync(
        SqliteConnection readOnlyConnection,
        DateTimeOffset nowUtc,
        List<OrthopedicConstraintDto> constraints,
        CancellationToken ct)
    {
        using SqliteCommand painCmd = readOnlyConnection.CreateCommand();
        painCmd.CommandText = """
            SELECT wset.workout_set_id, wset.exercise_code, wset.movement_pattern,
                   wset.pain_location, wset.pain_severity
            FROM workout_sets AS wset
            INNER JOIN workout_sessions AS ws
                ON ws.patient_id = wset.patient_id
               AND ws.workout_session_id = wset.workout_session_id
            WHERE wset.patient_id = $patient_id
              AND wset.pain_flag = 1
              AND ws.performed_at_utc >= $cutoff
            ORDER BY ws.performed_at_utc DESC
            LIMIT 15;
            """;
        painCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        painCmd.Parameters.AddWithValue("$cutoff", SqliteValueCodec.FormatUtc(nowUtc.AddDays(-28)));

        SqliteDataReader painReader = await painCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (painReader.ConfigureAwait(false))
        {
            while (await painReader.ReadAsync(ct).ConfigureAwait(false))
            {
                Guid setId = SqliteValueCodec.ReadGuid(painReader, 0);
                string exerciseCode = painReader.GetString(1);
                string movementPattern = painReader.GetString(2);
                string? location = SqliteValueCodec.ReadNullableString(painReader, 3);
                int? severity = SqliteValueCodec.ReadNullableInt32(painReader, 4);

                constraints.Add(new OrthopedicConstraintDto(
                    ConstraintId: setId,
                    ConditionLabel: $"Pain flagged on {exerciseCode} ({location ?? "unspecified_site"})",
                    Acuity: severity is >= 6 ? InjuryAcuity.Acute : InjuryAcuity.Subacute,
                    AffectedStructures: location is not null ? [location] : [movementPattern],
                    ContraindicatedVectorsUnmodified: [movementPattern, exerciseCode]));
            }
        }
    }

    private static InjuryAcuity ResolveEpisodeAcuity(
        DateTimeOffset onsetUtc,
        DateTimeOffset? resolvedUtc,
        int? severity,
        DateTimeOffset nowUtc)
    {
        if (resolvedUtc.HasValue)
        {
            return InjuryAcuity.ResolvedHistory;
        }

        double daysElapsed = (nowUtc - onsetUtc).TotalDays;
        if (daysElapsed <= 14.0 || severity is >= 7)
        {
            return InjuryAcuity.Acute;
        }

        return daysElapsed <= 42.0 ? InjuryAcuity.Subacute : InjuryAcuity.ChronicRehab;
    }

    private static (IReadOnlyList<string> Structures, IReadOnlyList<string> Vectors) InferBiomechanicalRestrictions(
        string symptomText,
        IReadOnlyList<string> tags)
    {
        List<string> structures = [.. tags];
        List<string> vectors = [];

        if (ContainsAnyIgnoreCase(symptomText, "shoulder", "subscapularis", "rotator", "pectoralis"))
        {
            structures.Add("glenohumeral_complex");
            vectors.Add("vertical_push");
            vectors.Add("horizontal_push");
        }

        if (ContainsAnyIgnoreCase(symptomText, "lumbar", "spine", "disc", "sciatic"))
        {
            structures.Add("lumbar_spine");
            vectors.Add("hinge");
            vectors.Add("squat");
        }

        if (ContainsAnyIgnoreCase(symptomText, "knee", "patell", "menisc", "acl"))
        {
            structures.Add("tibiofemoral_patellofemoral_joint");
            vectors.Add("squat");
            vectors.Add("lunge_single_leg");
        }

        if (structures.Count == 0)
        {
            structures.Add("musculoskeletal_region");
        }

        return (structures.Distinct(StringComparer.Ordinal).ToList(), vectors.Distinct(StringComparer.Ordinal).ToList());
    }

    private static List<ChronicConditionConstraintDto> BuildChronicConditionConstraints(
        IReadOnlyList<string> conditions,
        IReadOnlyList<Regex> civilNameScrubbers)
    {
        List<ChronicConditionConstraintDto> list = [];
        foreach (string raw in conditions)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string sanitized = SanitizeClinicalSafetyLabel(raw, civilNameScrubbers, "chronic_condition");
            list.Add(new ChronicConditionConstraintDto(sanitized, ResolveChronicConditionPrecaution(sanitized)));
        }

        return list;
    }

    private static string ResolveChronicConditionPrecaution(string condition)
    {
        if (condition.Contains("hypertension", StringComparison.OrdinalIgnoreCase))
        {
            return "Avoid sustained maximal Valsalva maneuvers and isometric failure; maintain rhythmic breathing.";
        }

        if (condition.Contains("diabet", StringComparison.OrdinalIgnoreCase))
        {
            return "Monitor peri-workout glycemia and keep rapid-acting carbohydrate accessible.";
        }

        if (condition.Contains("asthma", StringComparison.OrdinalIgnoreCase))
        {
            return "Include progressive aerobic warmup and monitor exercise-induced bronchoconstriction triggers.";
        }

        return "Adapt volume, axial loading, and recovery progression to clinical tolerance.";
    }

    private async Task<List<ExerciseRelevantLabMarkerDto>> ProjectExerciseRelevantLabsAsync(
        SqliteConnection readOnlyConnection,
        IReadOnlyList<Regex> civilNameScrubbers,
        CancellationToken ct)
    {
        using SqliteCommand cmd = readOnlyConnection.CreateCommand();
        cmd.CommandText = """
            SELECT observation_id, loinc_code, canonical_analyte_name_en,
                   numeric_value_canonical, canonical_ucum_unit, evaluated_abnormal_flag, specimen_collected_at_utc
            FROM lab_observations
            WHERE patient_id = $patient_id
              AND loinc_code IS NOT NULL
              AND numeric_value_canonical IS NOT NULL
              AND canonical_ucum_unit IS NOT NULL
            ORDER BY specimen_collected_at_utc DESC
            LIMIT 50;
            """;
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

        HashSet<string> seenLoinc = new(StringComparer.Ordinal);
        List<ExerciseRelevantLabMarkerDto> markers = [];

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                string loincStr = reader.GetString(1);
                if (!_exerciseRelevantLoincAnalyteNames.TryGetValue(loincStr, out string? fallbackAnalyteName)
                    || !seenLoinc.Add(loincStr))
                {
                    continue;
                }

                string? dbCanonicalName = SqliteValueCodec.ReadNullableString(reader, 2);
                string resolvedAnalyteName = string.IsNullOrWhiteSpace(dbCanonicalName)
                    ? fallbackAnalyteName
                    : SanitizeClinicalSafetyLabel(dbCanonicalName, civilNameScrubbers, fallbackAnalyteName);

                LabAbnormalityClassification flag = SqliteValueCodec.ParseWireEnum<LabAbnormalityClassification>(reader.GetString(5));
                string? implication = flag == LabAbnormalityClassification.Normal
                    ? null
                    : "Abnormal biomarker classification; moderate conditioning density and review recovery capacity.";

                markers.Add(new ExerciseRelevantLabMarkerDto(
                    ObservationId: SqliteValueCodec.ReadGuid(reader, 0),
                    LoincCode: LoincCode.Parse(loincStr),
                    AnalyteNameEn: resolvedAnalyteName,
                    CanonicalValue: SqliteValueCodec.ReadDecimalFromReal(reader, 3),
                    CanonicalUnit: UcumUnit.Parse(reader.GetString(4)),
                    AbnormalClassification: flag,
                    SpecimenCollectedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(6)),
                    ExerciseImplicationNote: implication));
            }
        }

        return markers;
    }

    private async Task<List<MedicationExerciseWarningDto>> ProjectMedicationExerciseWarningsAsync(
        SqliteConnection readOnlyConnection,
        DateTimeOffset asOfUtc,
        IReadOnlyList<Regex> civilNameScrubbers,
        CancellationToken ct)
    {
        using SqliteCommand cmd = readOnlyConnection.CreateCommand();
        cmd.CommandText = """
            SELECT regimen_id, patient_id, item_category, rxnorm_rxcui, unii_or_atc_code,
                   canonical_name_en, raw_display_name, single_dose_amount, dose_ucum_unit,
                   concentration_mg_per_ml, administration_route, schedule_code,
                   doses_per_day_typical, schedule_notes_raw, active_from_utc, active_until_utc,
                   last_dose_at_utc, washout_half_life_hours, washout_window_hours,
                   washout_until_utc, lab_interference_tags_json, source_document_id,
                   created_at_utc, updated_at_utc
            FROM medications_and_supplements
            WHERE patient_id = $patient_id;
            """;
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

        List<MedicationExerciseWarningDto> warnings = [];
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                MedicationRegimenRecord med = SqlitePatientClinicalScope.MapMedication(reader);
                if (med.IsActiveOrInWashoutAt(asOfUtc)
                    && ClassifyMedicationExerciseWarning(med, civilNameScrubbers) is MedicationExerciseWarningDto classified)
                {
                    warnings.Add(classified);
                }
            }
        }

        return warnings;
    }

    private static MedicationExerciseWarningDto? ClassifyMedicationExerciseWarning(
        MedicationRegimenRecord med,
        IReadOnlyList<Regex> civilNameScrubbers)
    {
        string name = SanitizeClinicalSafetyLabel(med.CanonicalNameEn, civilNameScrubbers, "medication");
        bool isNsaid = med.LabInterferenceTags.Any(static t => t.Contains("nsaid", StringComparison.OrdinalIgnoreCase))
            || ContainsAnyIgnoreCase(name, "meloxicam", "ibuprofen", "naproxen", "diclofenac", "celecoxib", "ketoprofen");

        if (isNsaid)
        {
            return new MedicationExerciseWarningDto(
                med.RegimenId,
                name,
                "NSAID_NOCICEPTIVE_PAIN_MASKING",
                "Analgesic/NSAID active or in washout: nociceptive pain feedback may be blunted; cap RPE conservatively and maintain strict hydration.");
        }

        if (ContainsAnyIgnoreCase(name, "ciprofloxacin", "levofloxacin", "moxifloxacin"))
        {
            return new MedicationExerciseWarningDto(
                med.RegimenId,
                name,
                "FLUOROQUINOLONE_TENDON_RUPTURE_RISK",
                "Fluoroquinolone exposure: avoid ballistic plyometrics, maximal eccentric tendon loading, and rapid load spikes.");
        }

        if (ContainsAnyIgnoreCase(name, "insulin", "glimepiride", "gliclazide"))
        {
            return new MedicationExerciseWarningDto(
                med.RegimenId,
                name,
                "INSULIN_HYPOGLYCEMIA_RISK",
                "Hypoglycemia-inducing therapy active: verify pre-exercise glucose safety and keep fast-acting carbohydrates on hand.");
        }

        if (ContainsAnyIgnoreCase(name, "metoprolol", "bisoprolol", "atenolol", "propranolol"))
        {
            return new MedicationExerciseWarningDto(
                med.RegimenId,
                name,
                "BETA_BLOCKER_BLUNTED_HR",
                "Beta-adrenergic blockade blunts heart-rate response; regulate aerobic and strength intensity via RPE/RIR rather than HR zones.");
        }

        return null;
    }

    private static List<Regex> BuildCivilNameScrubbers(
        string displayName,
        string legalFullName,
        IReadOnlyList<string> aliases)
    {
        HashSet<string> phrases = new(StringComparer.OrdinalIgnoreCase);
        AddCivilPhraseCandidate(phrases, displayName);
        AddCivilPhraseCandidate(phrases, legalFullName);
        foreach (string alias in aliases)
        {
            AddCivilPhraseCandidate(phrases, alias);
        }

        TimeSpan matchTimeout = TimeSpan.FromMilliseconds(100);
        List<Regex> scrubbers = [];
        foreach (string phrase in phrases.OrderByDescending(static p => p.Length))
        {
            string pattern = $@"(?<!\w){Regex.Escape(phrase)}(?!['\u2019]s\b)(?!\w)";
            scrubbers.Add(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeout));
        }

        return scrubbers;
    }

    private static void AddCivilPhraseCandidate(HashSet<string> phrases, string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return;
        }

        string trimmed = rawName.Trim();
        if (trimmed.Length >= 2)
        {
            phrases.Add(trimmed);
        }
    }

    private static string SanitizeClinicalSafetyLabel(
        string? rawText,
        IReadOnlyList<Regex> civilNameScrubbers,
        string fallbackToken)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return fallbackToken;
        }

        string scrubbed = DocumentFilenameRegex().Replace(rawText, string.Empty);
        scrubbed = NationalIdentifierTokenRegex().Replace(scrubbed, string.Empty);
        for (int i = 0; i < civilNameScrubbers.Count; i++)
        {
            scrubbed = civilNameScrubbers[i].Replace(scrubbed, string.Empty);
        }

        string normalized = CollapseSpacesRegex().Replace(scrubbed, " ").Trim(' ', ',', ';', '-', ':', '|', '(', ')');
        return normalized.Length > 0 ? normalized : fallbackToken;
    }

    [GeneratedRegex(@"(?:[\w\-.\\/]+[\\/])?[\w\-.]+\.(?:pdf|png|jpe?g|webp|tiff?|enc)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex DocumentFilenameRegex();

    [GeneratedRegex(@"\b\d{6}\s*/\s*\d{3,4}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex NationalIdentifierTokenRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex CollapseSpacesRegex();

    private static bool ContainsAnyIgnoreCase(string source, params ReadOnlySpan<string> needles)
    {
        for (int i = 0; i < needles.Length; i++)
        {
            if (source.Contains(needles[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<TrainingGoalDto?> ReadActiveTrainingGoalInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT goal_id, patient_id, goal_type, target_summary, target_weight_kg,
                   days_per_week, session_minutes, available_equipment_json,
                   status, created_at_utc, updated_at_utc
            FROM training_goals
            WHERE patient_id = $patient_id AND status = 'active'
            ORDER BY updated_at_utc DESC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            return new TrainingGoalDto(
                GoalId: SqliteValueCodec.ReadGuid(reader, 0),
                PatientId: SqliteValueCodec.ReadGuid(reader, 1),
                GoalType: SqliteValueCodec.ParseWireEnum<TrainingGoalType>(reader.GetString(2)),
                TargetSummary: reader.GetString(3),
                TargetWeightKg: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 4),
                DaysPerWeek: reader.GetInt32(5),
                SessionMinutes: reader.GetInt32(6),
                AvailableEquipment: SqliteValueCodec.DeserializeStringList(reader.GetString(7)),
                Status: SqliteValueCodec.ParseWireEnum<TrainingGoalStatus>(reader.GetString(8)),
                CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(9)),
                UpdatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(10)));
        }
    }

    private async Task<List<PersistedWorkoutSessionSnapshot>> LoadWorkoutSessionsSinceAsync(
        SqliteConnection connection,
        DateTimeOffset windowStartUtc,
        CancellationToken ct)
    {
        string windowStartIso = SqliteValueCodec.FormatUtc(windowStartUtc);
        List<SessionHeaderRow> sessionHeaders = await ReadWorkoutSessionHeadersSinceAsync(connection, windowStartIso, ct).ConfigureAwait(false);
        if (sessionHeaders.Count == 0)
        {
            return [];
        }

        Dictionary<Guid, ExactClinicalAge> sessionAgeLookup = sessionHeaders.ToDictionary(
            static h => h.SessionId,
            h => ExactClinicalAge.FromBirthDate(ExecutionScope.DateOfBirth, h.PerformedAt));
        Dictionary<Guid, List<WorkoutSetRecordDto>> setsBySession = await ReadWorkoutSetsSinceAsync(
            connection,
            windowStartIso,
            sessionAgeLookup,
            ct).ConfigureAwait(false);

        List<PersistedWorkoutSessionSnapshot> snapshots = new(sessionHeaders.Count);
        foreach (SessionHeaderRow header in sessionHeaders)
        {
            IReadOnlyList<WorkoutSetRecordDto> sets = setsBySession.TryGetValue(header.SessionId, out List<WorkoutSetRecordDto>? s) ? s : [];
            snapshots.Add(new PersistedWorkoutSessionSnapshot(
                header.SessionId,
                header.PerformedAt,
                header.Duration,
                header.Readiness,
                header.SessionRpe,
                header.Bodyweight,
                sets));
        }

        return snapshots;
    }

    private async Task<List<SessionHeaderRow>> ReadWorkoutSessionHeadersSinceAsync(
        SqliteConnection connection,
        string windowStartIso,
        CancellationToken ct)
    {
        List<SessionHeaderRow> headers = [];
        using SqliteCommand sessionCmd = connection.CreateCommand();
        sessionCmd.CommandText = """
            SELECT workout_session_id, performed_at_utc, duration_minutes,
                   perceived_readiness, session_rpe, bodyweight_kg
            FROM workout_sessions
            WHERE patient_id = $patient_id
              AND performed_at_utc >= $window_start
            ORDER BY performed_at_utc ASC, workout_session_id ASC;
            """;
        sessionCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        sessionCmd.Parameters.AddWithValue("$window_start", windowStartIso);

        SqliteDataReader reader = await sessionCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                headers.Add(new SessionHeaderRow(
                    SqliteValueCodec.ReadGuid(reader, 0),
                    SqliteValueCodec.ParseUtc(reader.GetString(1)),
                    SqliteValueCodec.ReadNullableInt32(reader, 2),
                    SqliteValueCodec.ReadNullableInt32(reader, 3),
                    SqliteValueCodec.ReadNullableInt32(reader, 4),
                    SqliteValueCodec.ReadNullableDecimalFromReal(reader, 5)));
            }
        }

        return headers;
    }

    private async Task<Dictionary<Guid, List<WorkoutSetRecordDto>>> ReadWorkoutSetsSinceAsync(
        SqliteConnection connection,
        string windowStartIso,
        Dictionary<Guid, ExactClinicalAge> sessionAgeLookup,
        CancellationToken ct)
    {
        Dictionary<Guid, List<WorkoutSetRecordDto>> setsBySession = [];
        using SqliteCommand setCmd = connection.CreateCommand();
        setCmd.CommandText = """
            SELECT wset.workout_session_id,
                   wset.workout_set_id, wset.set_order, wset.exercise_code, wset.exercise_display_name,
                   wset.movement_pattern, wset.is_unilateral, wset.reps, wset.load_kg,
                   wset.duration_seconds, wset.distance_meters, wset.rir, wset.rpe,
                   wset.pain_flag, wset.pain_location, wset.pain_severity, wset.pain_notes
            FROM workout_sets AS wset
            INNER JOIN workout_sessions AS ws
                ON ws.patient_id = wset.patient_id
               AND ws.workout_session_id = wset.workout_session_id
            WHERE wset.patient_id = $patient_id
              AND ws.performed_at_utc >= $window_start
            ORDER BY ws.performed_at_utc ASC, wset.set_order ASC;
            """;
        setCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        setCmd.Parameters.AddWithValue("$window_start", windowStartIso);

        SqliteDataReader setReader = await setCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (setReader.ConfigureAwait(false))
        {
            while (await setReader.ReadAsync(ct).ConfigureAwait(false))
            {
                Guid sid = SqliteValueCodec.ReadGuid(setReader, 0);
                if (!sessionAgeLookup.TryGetValue(sid, out ExactClinicalAge? age))
                {
                    continue;
                }

                if (!setsBySession.TryGetValue(sid, out List<WorkoutSetRecordDto>? list))
                {
                    list = [];
                    setsBySession[sid] = list;
                }

                list.Add(MapWorkoutSet(setReader, startOrdinal: 1, age));
            }
        }

        return setsBySession;
    }

    private sealed record SessionHeaderRow(
        Guid SessionId,
        DateTimeOffset PerformedAt,
        int? Duration,
        int? Readiness,
        int? SessionRpe,
        decimal? Bodyweight);

    private static WorkoutSetRecordDto MapWorkoutSet(
        SqliteDataReader reader,
        int startOrdinal,
        ExactClinicalAge ageAtSession)
    {
        int reps = reader.GetInt32(startOrdinal + 6);
        decimal? loadKg = SqliteValueCodec.ReadNullableDecimalFromReal(reader, startOrdinal + 7);
        (decimal tonnageKg, decimal? e1RmKg) = ComputeDeterministicSetMetrics(reps, loadKg, ageAtSession);

        return new WorkoutSetRecordDto(
            WorkoutSetId: SqliteValueCodec.ReadGuid(reader, startOrdinal),
            SetOrder: reader.GetInt32(startOrdinal + 1),
            ExerciseCode: reader.GetString(startOrdinal + 2),
            ExerciseDisplayName: reader.GetString(startOrdinal + 3),
            MovementPattern: SqliteValueCodec.ParseWireEnum<MovementPattern>(reader.GetString(startOrdinal + 4)),
            IsUnilateral: reader.GetInt64(startOrdinal + 5) == 1L,
            Reps: reps,
            LoadKg: loadKg,
            DurationSeconds: SqliteValueCodec.ReadNullableInt32(reader, startOrdinal + 8),
            DistanceMeters: SqliteValueCodec.ReadNullableDecimalFromReal(reader, startOrdinal + 9),
            Rir: SqliteValueCodec.ReadNullableInt32(reader, startOrdinal + 10),
            Rpe: SqliteValueCodec.ReadNullableDecimalFromReal(reader, startOrdinal + 11),
            TonnageKg: tonnageKg,
            EstimatedOneRepMaxKg: e1RmKg,
            PainFlag: reader.GetInt64(startOrdinal + 12) == 1L,
            PainLocation: SqliteValueCodec.ReadNullableString(reader, startOrdinal + 13),
            PainSeverity: SqliteValueCodec.ReadNullableInt32(reader, startOrdinal + 14),
            PainNotes: SqliteValueCodec.ReadNullableString(reader, startOrdinal + 15));
    }
}
