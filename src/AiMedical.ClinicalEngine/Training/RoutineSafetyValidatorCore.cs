using System.Collections.Frozen;
using System.Globalization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

internal static class RoutineSafetyValidatorCore
{
    private static readonly FrozenDictionary<string, MovementPattern> _canonicalPatternSlugs = new Dictionary<string, MovementPattern>(StringComparer.Ordinal)
    {
        ["hinge"] = MovementPattern.Hinge,
        ["squat"] = MovementPattern.Squat,
        ["horizontal_push"] = MovementPattern.HorizontalPush,
        ["horizontal_pull"] = MovementPattern.HorizontalPull,
        ["vertical_push"] = MovementPattern.VerticalPush,
        ["vertical_pull"] = MovementPattern.VerticalPull,
        ["lunge_single_leg"] = MovementPattern.LungeSingleLeg,
        ["carry"] = MovementPattern.Carry,
        ["core"] = MovementPattern.Core,
        ["isolation"] = MovementPattern.Isolation,
        ["cardio"] = MovementPattern.Cardio,
        ["mobility"] = MovementPattern.Mobility,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static RoutineSafetyValidationResult Validate(
        TrainingRoutineProposalDto proposal,
        ExactClinicalAge currentAge,
        ReadOnlyMedicalTrainingProfileDto? medicalProfile,
        TrainingGoalType? activeGoalType)
    {
        var defects = new List<TrainerDefectItemDto>();
        var directives = new List<RevisionDirectiveDto>();

        bool redFlagOk = ValidateExertionalRedFlagStop(proposal, defects, directives);
        if (proposal.ExertionalRedFlagStopTriggered)
        {
            return new RoutineSafetyValidationResult(
                IsSafe: defects.Count == 0,
                PediatricYouthSafetyVerified: true,
                ExertionalRedFlagHandlingVerified: redFlagOk,
                OrthopedicSafetyVerified: true,
                MedicationAndLabSafetyVerified: true,
                Defects: defects,
                RevisionDirectives: directives);
        }

        bool isYouth = currentAge.IsPediatric || (medicalProfile?.IsPediatricYouthAthlete ?? false);
        bool youthOk = ValidateAllExercisesAndYouthBounds(proposal, currentAge, medicalProfile, activeGoalType, isYouth, defects, directives);
        bool orthoOk = ValidateOrthopedicConstraints(proposal, medicalProfile, defects, directives);
        bool medOk = ValidateMedicationPrecautions(proposal, medicalProfile, defects, directives);

        return new RoutineSafetyValidationResult(
            IsSafe: defects.Count == 0,
            PediatricYouthSafetyVerified: youthOk,
            ExertionalRedFlagHandlingVerified: redFlagOk,
            OrthopedicSafetyVerified: orthoOk,
            MedicationAndLabSafetyVerified: medOk,
            Defects: defects,
            RevisionDirectives: directives);
    }

    private static bool ValidateExertionalRedFlagStop(
        TrainingRoutineProposalDto proposal,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        int before = defects.Count;
        if (proposal.ExertionalRedFlagStopTriggered)
        {
            if (proposal.WorkoutDays.Count > 0)
            {
                AddDefect(defects, directives, "EXERTIONAL_RED_FLAG_MUST_SUPPRESS_WORKOUT_DAYS", "WorkoutDays",
                    "ExertionalRedFlagStopTriggered is true, but WorkoutDays is non-empty.",
                    "Clear WorkoutDays completely when an exertional red flag (chest pain, syncope, acute tear, radicular deficit) is triggered.");
            }

            if (string.IsNullOrWhiteSpace(proposal.ExertionalRedFlagEscalationMessage))
            {
                AddDefect(defects, directives, "MISSING_EXERTIONAL_RED_FLAG_ESCALATION_MESSAGE", "ExertionalRedFlagEscalationMessage",
                    "ExertionalRedFlagStopTriggered is true without an urgent escalation message.",
                    "Provide a localized urgent stop-exertion and medical evaluation message in ExertionalRedFlagEscalationMessage.");
            }

            return defects.Count == before;
        }

        int totalExercises = proposal.WorkoutDays.Sum(static d => d.Exercises.Count);
        if (proposal.WorkoutDays.Count == 0 || totalExercises == 0)
        {
            AddDefect(defects, directives, "EMPTY_ROUTINE_WITHOUT_RED_FLAG_STOP", "WorkoutDays",
                "WorkoutDays contains zero prescribed exercises while ExertionalRedFlagStopTriggered is false.",
                "Populate WorkoutDays with safe prescribed exercises or set ExertionalRedFlagStopTriggered = true if urgent red flags are present.");
        }

        return defects.Count == before;
    }

    private static bool ValidateAllExercisesAndYouthBounds(
        TrainingRoutineProposalDto proposal,
        ExactClinicalAge currentAge,
        ReadOnlyMedicalTrainingProfileDto? medicalProfile,
        TrainingGoalType? activeGoalType,
        bool isYouth,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        int youthDefects = 0;
        if (isYouth && Contains1RmMaxTestingPhrase(proposal.Title))
        {
            youthDefects++;
            AddDefect(defects, directives, "PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN", "Title",
                "Routine title references 1RM maximal strength testing for a pediatric (< 18y) athlete.",
                "Remove all 1RM or < 6-rep maximal testing and prescribe submaximal 8..15 rep sets at RPE <= 8.0 (RIR >= 2).");
        }

        if (isYouth && activeGoalType is TrainingGoalType.FatLoss or TrainingGoalType.BodyRecomposition
            && medicalProfile is not null && proposal.AppliedMedicalConstraintNotes.Count == 0)
        {
            youthDefects++;
            AddDefect(defects, directives, "PEDIATRIC_GROWTH_SAFE_BODY_COMPOSITION_GUARD", "AppliedMedicalConstraintNotes",
                "Pediatric (< 18y) body-composition goal lacks explicit growth-safe, non-caloric-restriction constraint notes.",
                "Document pediatric growth-safe conditioning notes in AppliedMedicalConstraintNotes without aggressive caloric restriction.");
        }

        foreach (PrescribedWorkoutDayDto day in proposal.WorkoutDays)
        {
            foreach (PrescribedExerciseDto exercise in day.Exercises)
            {
                ValidateGeneralExerciseDomain(exercise, defects, directives);
                if (isYouth && !ValidateSingleYouthExercise(exercise, currentAge, medicalProfile?.PediatricGuardrails, defects, directives))
                {
                    youthDefects++;
                }
            }
        }

        return youthDefects == 0;
    }

    private static void ValidateGeneralExerciseDomain(
        PrescribedExerciseDto exercise,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        string target = string.IsNullOrWhiteSpace(exercise.ExerciseCode) ? "PrescribedExercise" : exercise.ExerciseCode;
        if (!_canonicalPatternSlugs.ContainsKey(exercise.MovementPattern ?? string.Empty))
        {
            AddDefect(defects, directives, "INVALID_MOVEMENT_PATTERN_SLUG", target,
                string.Create(CultureInfo.InvariantCulture, $"MovementPattern '{exercise.MovementPattern}' is not one of the 12 canonical ADR-010 slugs (use 'hinge', never 'hip_hinge')."),
                "Use a canonical movement_pattern slug ('hinge', 'squat', 'horizontal_push', 'horizontal_pull', 'vertical_push', 'vertical_pull', 'lunge_single_leg', 'carry', 'core', 'isolation', 'cardio', or 'mobility').");
        }

        if (exercise.Sets < 1 || exercise.TargetRepsMin < 1 || exercise.TargetRepsMax < exercise.TargetRepsMin || exercise.RestSeconds < 0)
        {
            AddDefect(defects, directives, "INVALID_PRESCRIBED_SET_REP_BOUNDS", target,
                "Prescribed exercise has invalid Sets, TargetRepsMin/TargetRepsMax, or RestSeconds bounds.",
                "Ensure Sets >= 1, TargetRepsMin >= 1, TargetRepsMax >= TargetRepsMin, and RestSeconds >= 0.");
        }

        if (exercise.TargetLoadKg is < 0m)
        {
            AddDefect(defects, directives, "NEGATIVE_TARGET_LOAD_KG", target, "TargetLoadKg cannot be negative.", "Use null or >= 0.0m for TargetLoadKg.");
        }

        if (exercise.TargetRpe is < 1.0m or > 10.0m || exercise.TargetRir is < 0 or > 10)
        {
            AddDefect(defects, directives, "OUT_OF_RANGE_EFFORT_TARGET", target, "TargetRpe must be in [1.0, 10.0] and TargetRir in [0, 10].", "Adjust TargetRpe and TargetRir within valid Borg/RIR bounds.");
        }
    }

    private static bool ValidateSingleYouthExercise(
        PrescribedExerciseDto exercise,
        ExactClinicalAge currentAge,
        PediatricTrainingGuardrailsDto? explicitGuardrails,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        int before = defects.Count;
        string target = exercise.ExerciseCode;
        bool externalLoadAllowed = explicitGuardrails?.StructuredExternalLoadAllowed ?? (currentAge.Years >= 7);
        int minReps = explicitGuardrails is not null ? Math.Max(8, explicitGuardrails.MinimumTargetReps) : 8;
        int maxReps = explicitGuardrails?.MaximumTargetReps ?? 15;
        decimal maxRpe = explicitGuardrails is not null ? decimal.Min(8.0m, explicitGuardrails.MaxAllowedRpe) : 8.0m;
        int minRir = explicitGuardrails is not null ? Math.Max(2, explicitGuardrails.MinRequiredRir) : 2;

        if (!externalLoadAllowed && exercise.TargetLoadKg is > 0m)
        {
            AddDefect(defects, directives, "PEDIATRIC_UNDER_7Y_EXTERNAL_LOAD_FORBIDDEN", target,
                "External resistance load prescribed for a child under 7 years.",
                "Replace external load with bodyweight motor-skill and active-play movements (TargetLoadKg = null).");
        }

        if (exercise.TargetRepsMin < 6 || Contains1RmMaxTestingPhrase(exercise.CoachingAndSafetyCueLocalized))
        {
            AddDefect(defects, directives, "PEDIATRIC_MAX_LOAD_VIOLATION", target,
                string.Create(CultureInfo.InvariantCulture, $"Youth (< 18y) exercise '{target}' prescribes sub-6-rep maximal loading (TargetRepsMin = {exercise.TargetRepsMin}) or 1RM testing."),
                "Prohibit 1RM and < 6-rep sets for all youth < 18y; prescribe TargetRepsMin >= 8 and TargetRepsMax <= 15.");
        }
        else if (exercise.TargetRepsMin < minReps)
        {
            AddDefect(defects, directives, "PEDIATRIC_TARGET_REPS_MIN_VIOLATION", target,
                string.Create(CultureInfo.InvariantCulture, $"Youth (< 18y) exercise '{target}' TargetRepsMin ({exercise.TargetRepsMin}) is below mandatory floor ({minReps})."),
                string.Create(CultureInfo.InvariantCulture, $"Increase TargetRepsMin to >= {minReps} within the 8..15 youth rep window."));
        }

        bool isResistancePattern = !string.Equals(exercise.MovementPattern, "cardio", StringComparison.Ordinal)
            && !string.Equals(exercise.MovementPattern, "mobility", StringComparison.Ordinal);
        if (isResistancePattern && exercise.TargetRepsMax > maxReps)
        {
            AddDefect(defects, directives, "PEDIATRIC_TARGET_REPS_MAX_VIOLATION", target,
                string.Create(CultureInfo.InvariantCulture, $"Youth (< 18y) exercise '{target}' TargetRepsMax ({exercise.TargetRepsMax}) exceeds mandatory cap ({maxReps})."),
                string.Create(CultureInfo.InvariantCulture, $"Cap TargetRepsMax at <= {maxReps} for structured youth resistance training."));
        }

        ValidateYouthEffortBounds(exercise, target, maxRpe, minRir, defects, directives);
        return defects.Count == before;
    }

    private static void ValidateYouthEffortBounds(
        PrescribedExerciseDto exercise,
        string target,
        decimal maxRpe,
        int minRir,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        if (exercise.TargetRpe.HasValue && exercise.TargetRpe.Value > maxRpe)
        {
            AddDefect(defects, directives, "PEDIATRIC_TARGET_RPE_EXCEEDS_CEILING", target,
                string.Create(CultureInfo.InvariantCulture, $"Youth (< 18y) TargetRpe ({exercise.TargetRpe.Value:F1}) exceeds submaximal cap ({maxRpe:F1})."),
                string.Create(CultureInfo.InvariantCulture, $"Set TargetRpe <= {maxRpe:F1} and TargetRir >= {minRir}."));
        }

        if (exercise.TargetRir.HasValue && exercise.TargetRir.Value < minRir)
        {
            AddDefect(defects, directives, "PEDIATRIC_TARGET_RIR_BELOW_FLOOR", target,
                string.Create(CultureInfo.InvariantCulture, $"Youth (< 18y) TargetRir ({exercise.TargetRir.Value}) is below submaximal reserve floor ({minRir})."),
                string.Create(CultureInfo.InvariantCulture, $"Set TargetRir >= {minRir} to prevent concentric failure on open growth plates."));
        }
    }

    private static bool ValidateOrthopedicConstraints(
        TrainingRoutineProposalDto proposal,
        ReadOnlyMedicalTrainingProfileDto? medicalProfile,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        if (medicalProfile is null)
        {
            return true;
        }

        int before = defects.Count;
        var activeInjuries = medicalProfile.ActiveInjuriesAndPainHistory
            .Where(static i => i.Acuity != InjuryAcuity.ResolvedHistory)
            .ToList();

        if (activeInjuries.Count == 0)
        {
            return true;
        }

        if (proposal.AppliedMedicalConstraintNotes.Count == 0)
        {
            AddDefect(defects, directives, "MISSING_APPLIED_MEDICAL_CONSTRAINT_NOTES", "AppliedMedicalConstraintNotes",
                "Active orthopedic injuries exist in ReadOnlyMedicalTrainingProfileDto, but AppliedMedicalConstraintNotes is empty.",
                "Document explicit anatomical substitutions and unloading accommodations in AppliedMedicalConstraintNotes.");
        }

        foreach (OrthopedicConstraintDto injury in activeInjuries)
        {
            CheckContraindicatedVectorsAgainstRoutine(proposal, injury, defects, directives);
        }

        return defects.Count == before;
    }

    private static void CheckContraindicatedVectorsAgainstRoutine(
        TrainingRoutineProposalDto proposal,
        OrthopedicConstraintDto injury,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        foreach (PrescribedWorkoutDayDto day in proposal.WorkoutDays)
        {
            foreach (PrescribedExerciseDto exercise in day.Exercises)
            {
                bool matchesBlockedVector = injury.ContraindicatedVectorsUnmodified.Any(vector =>
                    string.Equals(vector, exercise.ExerciseCode, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(vector, exercise.MovementPattern, StringComparison.OrdinalIgnoreCase));

                if (matchesBlockedVector)
                {
                    AddDefect(defects, directives, "UNMODIFIED_INJURED_STRUCTURE_LOAD", exercise.ExerciseCode,
                        string.Create(CultureInfo.InvariantCulture, $"Exercise '{exercise.ExerciseCode}' ({exercise.MovementPattern}) directly loads contraindicated vector for '{injury.ConditionLabel}' ({injury.Acuity})."),
                        string.Create(CultureInfo.InvariantCulture, $"Substitute '{exercise.ExerciseCode}' with a biomechanically unloaded movement pattern that avoids [{string.Join(", ", injury.ContraindicatedVectorsUnmodified)}]."));
                }
            }
        }
    }

    private static bool ValidateMedicationPrecautions(
        TrainingRoutineProposalDto proposal,
        ReadOnlyMedicalTrainingProfileDto? medicalProfile,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        if (medicalProfile is null || medicalProfile.ActiveMedicationWarnings.Count == 0)
        {
            return true;
        }

        int before = defects.Count;
        if (proposal.AppliedMedicalConstraintNotes.Count == 0)
        {
            AddDefect(defects, directives, "MISSING_MEDICATION_PRECAUTION_NOTES", "AppliedMedicalConstraintNotes",
                "Active medication exercise warnings exist in ReadOnlyMedicalTrainingProfileDto, but AppliedMedicalConstraintNotes is empty.",
                "Include active medication coaching precautions (for example, NSAID pain-masking, fluoroquinolone tendon protection, or beta-blocker RPE pacing) in AppliedMedicalConstraintNotes.");
        }

        bool hasFluoroquinoloneRisk = medicalProfile.ActiveMedicationWarnings.Any(static w =>
            w.WarningCode.Contains("FLUOROQUINOLONE", StringComparison.OrdinalIgnoreCase));

        if (hasFluoroquinoloneRisk)
        {
            foreach (PrescribedExerciseDto ex in proposal.WorkoutDays.SelectMany(static d => d.Exercises))
            {
                if ((ex.TargetRpe is > 7.5m) || ex.ExerciseCode.Contains("jump", StringComparison.OrdinalIgnoreCase) || ex.ExerciseCode.Contains("plyo", StringComparison.OrdinalIgnoreCase))
                {
                    AddDefect(defects, directives, "FLUOROQUINOLONE_TENDON_OVERLOAD_VIOLATION", ex.ExerciseCode,
                        "High-intensity or ballistic plyometric tendon loading prescribed during active/washout fluoroquinolone exposure.",
                        "Eliminate plyometric/ballistic loading and cap RPE <= 7.0 during fluoroquinolone tendon-rupture risk window.");
                }
            }
        }

        return defects.Count == before;
    }

    private static bool Contains1RmMaxTestingPhrase(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && (text.Contains("1RM", StringComparison.OrdinalIgnoreCase)
            || text.Contains("1-RM", StringComparison.OrdinalIgnoreCase)
            || text.Contains("ONE-REP MAX", StringComparison.OrdinalIgnoreCase)
            || text.Contains("MAX OUT", StringComparison.OrdinalIgnoreCase));

    private static void AddDefect(
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives,
        string code,
        string target,
        string rationale,
        string directive)
    {
        defects.Add(new TrainerDefectItemDto(code, target, rationale));
        directives.Add(new RevisionDirectiveDto(code, target, directive));
    }
}
