using System.Globalization;
using AiMedical.Domain.Training;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Training;

namespace AiMedical.Bot.Host.MiniApp.Projectors;

/// <summary>
/// 100% deterministic C# projector building <see cref="UiSurfaceSpecDto"/> (<c>workout_session_tracker</c>)
/// strictly from <see cref="PersonalTrainerSafetyGate"/>-approved routines (<c>SPEC-13</c> Sections 3 &amp; 4.2, <c>F1</c>).
/// Blocked, fallback, or red-flag-stopped turns never emit a UI surface.
/// </summary>
internal static class WorkoutUiSurfaceProjector
{
    /// <summary>
    /// Projects a live workout companion surface from a verified <see cref="PersonalTrainerTurnResultDto"/>.
    /// Returns <see langword="null"/> whenever <see cref="TrainerSafetyVerdictDto.IsApproved"/> is <see langword="false"/>,
    /// deterministic fallback occurred, exertional red flags fired, or no workout days exist.
    /// </summary>
    public static UiSurfaceSpecDto? TryProjectApprovedTurn(
        PersonalTrainerTurnResultDto turnResult,
        bool isPediatric,
        int dayIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(turnResult);
        if (!turnResult.SafetyVerdict.IsApproved
            || turnResult.UsedDeterministicSafeFallback
            || turnResult.ExertionalRedFlags.IsTriggered
            || turnResult.VerifiedRoutineProposal is not { } proposal)
        {
            return null;
        }

        Guid effectiveRoutineId = turnResult.SavedRoutine?.RoutineId ?? proposal.RoutineId;
        return TryProjectApprovedProposal(
            proposal with { RoutineId = effectiveRoutineId },
            turnResult.SafetyVerdict,
            isPediatric,
            dayIndex);
    }

    /// <summary>
    /// Projects a live workout companion surface from a <see cref="TrainingRoutineProposalDto"/> paired with its <see cref="TrainerSafetyVerdictDto"/>.
    /// </summary>
    public static UiSurfaceSpecDto? TryProjectApprovedProposal(
        TrainingRoutineProposalDto proposal,
        TrainerSafetyVerdictDto safetyVerdict,
        bool isPediatric,
        int dayIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(safetyVerdict);

        if (!safetyVerdict.IsApproved
            || proposal.ExertionalRedFlagStopTriggered
            || proposal.WorkoutDays.Count == 0)
        {
            return null;
        }

        int boundedIdx = Math.Clamp(dayIndex, 0, proposal.WorkoutDays.Count - 1);
        PrescribedWorkoutDayDto day = proposal.WorkoutDays[boundedIdx];
        string locale = LanguageMirroringService.NormalizeLocale(proposal.UserLanguageTag);

        List<WorkoutExerciseTrackerItemDto> exercises = day.Exercises
            .Select(MapExerciseItem)
            .ToList();

        var block = new WorkoutSessionTrackerBlockDto(
            BlockId: string.Create(CultureInfo.InvariantCulture, $"workout_day_{day.DayOrder}"),
            RoutineId: proposal.RoutineId,
            DayNumber: day.DayOrder,
            DayTitleLocalized: day.DayTitleLocalized,
            IsPediatric: isPediatric,
            AppliedSafetyNotes: proposal.AppliedMedicalConstraintNotes,
            Exercises: exercises);

        return new UiSurfaceSpecDto(
            Mode: UiSurfaceMode.DisplayAndTrack,
            PrimaryKind: UiPrimaryKind.WorkoutSessionTracker,
            TitleLocalized: proposal.Title,
            SubmitButtonLabelLocalized: LocalizeFinishLabel(locale),
            WorkoutTracker: block);
    }

    /// <summary>
    /// Maps a canonical movement pattern or exercise code to a bundled static SVG identifier (<c>web/miniapp/svg/exercises/*.svg</c>).
    /// </summary>
    public static string MapIllustrationSvgId(string movementPattern, string exerciseCode)
    {
        string pattern = (movementPattern ?? string.Empty).Trim().ToUpperInvariant();
        string code = (exerciseCode ?? string.Empty).Trim().ToUpperInvariant();

        return pattern switch
        {
            "HINGE" => "hinge",
            "SQUAT" => "squat",
            "HORIZONTAL_PUSH" => "horizontal_push",
            "VERTICAL_PUSH" => "vertical_push",
            "HORIZONTAL_PULL" => "horizontal_pull",
            "VERTICAL_PULL" => "vertical_pull",
            "LUNGE_SINGLE_LEG" => "lunge_single_leg",
            "CARRY" or "CORE" => "core_carry",
            "CARDIO" or "MOBILITY" => "mobility_cardio",
            _ when code.Contains("DEADLIFT", StringComparison.Ordinal) || code.Contains("RDL", StringComparison.Ordinal) => "hinge",
            _ when code.Contains("SQUAT", StringComparison.Ordinal) => "squat",
            _ when code.Contains("BENCH", StringComparison.Ordinal) || code.Contains("PUSH", StringComparison.Ordinal) => "horizontal_push",
            _ when code.Contains("ROW", StringComparison.Ordinal) || code.Contains("PULL", StringComparison.Ordinal) => "horizontal_pull",
            _ => "core_carry",
        };
    }

    private static WorkoutExerciseTrackerItemDto MapExerciseItem(PrescribedExerciseDto ex)
    {
        int setCount = Math.Clamp(ex.Sets, 1, 12);
        string? loadText = ex.TargetLoadKg?.ToString(CultureInfo.InvariantCulture);
        string? rpeText = ex.TargetRpe?.ToString(CultureInfo.InvariantCulture);

        List<WorkoutSetTrackerItemDto> sets = new(setCount);
        for (int i = 1; i <= setCount; i++)
        {
            sets.Add(new WorkoutSetTrackerItemDto(
                SetOrder: i,
                TargetRepsMin: ex.TargetRepsMin,
                TargetRepsMax: ex.TargetRepsMax,
                TargetLoadKgText: loadText,
                TargetRpeText: rpeText,
                TargetRir: ex.TargetRir));
        }

        return new WorkoutExerciseTrackerItemDto(
            ExerciseCode: ex.ExerciseCode,
            DisplayName: ex.LocalizedDisplayName,
            MovementPattern: ex.MovementPattern,
            IllustrationSvgId: MapIllustrationSvgId(ex.MovementPattern, ex.ExerciseCode),
            CoachingCueLocalized: ex.CoachingAndSafetyCueLocalized,
            RestSeconds: Math.Clamp(ex.RestSeconds, 15, 600),
            Sets: sets);
    }

    private static string LocalizeFinishLabel(string locale) =>
        locale switch
        {
            LanguageMirroringService.RussianLocale => "Завершить тренировку",
            LanguageMirroringService.CzechLocale => "Dokončit trénink",
            _ => "Finish Session",
        };
}
