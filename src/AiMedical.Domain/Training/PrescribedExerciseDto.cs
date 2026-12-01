namespace AiMedical.Domain.Training;

/// <summary>
/// Verbatim <c>specs/02</c> Section 3.1 contract for a single prescribed exercise inside <see cref="PrescribedWorkoutDayDto"/> (all loads and RPE values use <see cref="decimal"/>).
/// </summary>
/// <param name="ExerciseCode">Canonical <c>snake_case</c> exercise slug.</param>
/// <param name="LocalizedDisplayName">Exercise display name in <c>UserLanguageTag</c>.</param>
/// <param name="MovementPattern">Canonical movement pattern slug (<c>hinge</c>, <c>squat</c>, <c>horizontal_push</c>, <c>horizontal_pull</c>, <c>vertical_push</c>, <c>vertical_pull</c>, <c>lunge_single_leg</c>, <c>carry</c>, <c>core</c>, <c>isolation</c>, <c>cardio</c>, or <c>mobility</c>).</param>
/// <param name="Sets">Prescribed working set count (<c>&gt;= 1</c>).</param>
/// <param name="TargetRepsMin">Minimum prescribed repetitions per set (youth <c>&lt; 18y</c>: <c>&gt;= 8</c>; <c>1RM</c> / <c>&lt; 6</c>-rep max testing prohibited).</param>
/// <param name="TargetRepsMax">Maximum prescribed repetitions per set (youth <c>&lt; 18y</c>: <c>&lt;= 15</c>).</param>
/// <param name="TargetLoadKg">Optional target external load in kilograms (<see cref="decimal"/>, never <see cref="double"/>).</param>
/// <param name="TargetRpe">Optional target RPE (<see cref="decimal"/>; youth <c>&lt; 18y</c>: <c>&lt;= 8.0m</c>).</param>
/// <param name="TargetRir">Optional target repetitions in reserve (youth <c>&lt; 18y</c>: <c>&gt;= 2</c>).</param>
/// <param name="RestSeconds">Prescribed inter-set rest interval in seconds.</param>
/// <param name="CoachingAndSafetyCueLocalized">Optional localized technique and orthopedic safety cue.</param>
public sealed record PrescribedExerciseDto(
    string ExerciseCode,
    string LocalizedDisplayName,
    string MovementPattern,
    int Sets,
    int TargetRepsMin,
    int TargetRepsMax,
    decimal? TargetLoadKg,
    decimal? TargetRpe,
    int? TargetRir,
    int RestSeconds,
    string? CoachingAndSafetyCueLocalized);
