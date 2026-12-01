using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Normalized workout-set input for <see cref="TrainingAnalyticsCalculator"/> using exact <see cref="decimal"/> quantities.
/// </summary>
/// <param name="WorkoutSetId">Identifier of the workout set.</param>
/// <param name="SetOrder">1-based set sequence index within the session (<c>&gt;= 1</c>).</param>
/// <param name="ExerciseCode">Canonical <c>snake_case</c> exercise slug (for example, <c>romanian_deadlift</c>).</param>
/// <param name="ExerciseDisplayName">User-facing exercise display name.</param>
/// <param name="MovementPattern">Canonical movement pattern (<see cref="AiMedical.Domain.Training.MovementPattern"/>).</param>
/// <param name="IsUnilateral">True when performed unilaterally per limb.</param>
/// <param name="Reps">Completed repetitions (<c>0..1000</c>).</param>
/// <param name="LoadKg">External load in kilograms (<see cref="decimal"/>), or <see langword="null"/> for unweighted bodyweight/timed sets.</param>
/// <param name="DurationSeconds">Optional duration in seconds (<c>1..86400</c>).</param>
/// <param name="DistanceMeters">Optional distance in meters (<see cref="decimal"/>).</param>
/// <param name="Rir">Optional repetitions in reserve (<c>0..10</c>).</param>
/// <param name="Rpe">Optional rating of perceived exertion (<c>1.0m..10.0m</c>).</param>
/// <param name="PainFlag">True when pain or joint discomfort occurred on this set.</param>
/// <param name="PainLocation">Optional anatomical pain location.</param>
/// <param name="PainSeverity">Optional pain severity (<c>1..10</c>) when <paramref name="PainFlag"/> is <see langword="true"/>.</param>
/// <param name="PainNotes">Optional pain trigger or qualitative notes.</param>
public sealed record WorkoutSetCalculationInput(
    string WorkoutSetId,
    int SetOrder,
    string ExerciseCode,
    string ExerciseDisplayName,
    MovementPattern MovementPattern,
    bool IsUnilateral,
    int Reps,
    decimal? LoadKg,
    int? DurationSeconds = null,
    decimal? DistanceMeters = null,
    int? Rir = null,
    decimal? Rpe = null,
    bool PainFlag = false,
    string? PainLocation = null,
    int? PainSeverity = null,
    string? PainNotes = null)
{
    /// <summary>
    /// Converts a <see cref="LoggedWorkoutSetInputDto"/> into a <see cref="WorkoutSetCalculationInput"/>.
    /// </summary>
    /// <param name="dto">Logged set input DTO.</param>
    /// <param name="workoutSetId">Identifier to bind to the calculation input.</param>
    /// <returns>The mapped <see cref="WorkoutSetCalculationInput"/>.</returns>
    public static WorkoutSetCalculationInput FromLoggedSetInput(LoggedWorkoutSetInputDto dto, string workoutSetId)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentException.ThrowIfNullOrWhiteSpace(workoutSetId);

        return new WorkoutSetCalculationInput(
            WorkoutSetId: workoutSetId,
            SetOrder: dto.SetOrder,
            ExerciseCode: dto.ExerciseCode,
            ExerciseDisplayName: dto.ExerciseDisplayName,
            MovementPattern: dto.MovementPattern,
            IsUnilateral: dto.IsUnilateral,
            Reps: dto.Reps,
            LoadKg: dto.LoadKg,
            DurationSeconds: dto.DurationSeconds,
            DistanceMeters: dto.DistanceMeters,
            Rir: dto.Rir,
            Rpe: dto.Rpe,
            PainFlag: dto.PainFlag,
            PainLocation: dto.PainLocation,
            PainSeverity: dto.PainSeverity,
            PainNotes: dto.PainNotes);
    }

    /// <summary>
    /// Converts a persisted <see cref="WorkoutSetRecordDto"/> into a <see cref="WorkoutSetCalculationInput"/>.
    /// </summary>
    /// <param name="record">Persisted workout set record.</param>
    /// <returns>The mapped <see cref="WorkoutSetCalculationInput"/>.</returns>
    public static WorkoutSetCalculationInput FromSetRecord(WorkoutSetRecordDto record)
    {
        ArgumentNullException.ThrowIfNull(record);

        return new WorkoutSetCalculationInput(
            WorkoutSetId: record.WorkoutSetId.ToString("D", System.Globalization.CultureInfo.InvariantCulture),
            SetOrder: record.SetOrder,
            ExerciseCode: record.ExerciseCode,
            ExerciseDisplayName: record.ExerciseDisplayName,
            MovementPattern: record.MovementPattern,
            IsUnilateral: record.IsUnilateral,
            Reps: record.Reps,
            LoadKg: record.LoadKg,
            DurationSeconds: record.DurationSeconds,
            DistanceMeters: record.DistanceMeters,
            Rir: record.Rir,
            Rpe: record.Rpe,
            PainFlag: record.PainFlag,
            PainLocation: record.PainLocation,
            PainSeverity: record.PainSeverity,
            PainNotes: record.PainNotes);
    }
}
