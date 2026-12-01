using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Deterministic multilingual (<c>EN</c>/<c>RU</c>/<c>CS</c>) natural-language workout feedback parser producing normalized <see cref="LoggedWorkoutSetInputDto"/> rows with exact <see cref="decimal"/> loads and RPE values.
/// </summary>
public static partial class WorkoutFeedbackParser
{
    private const string FormulaKey = "workout-feedback-parser";
    private const string ParserCitation =
        "ADR-009 & ADR-010 Deterministic Multilingual Workout Diary Normalization Grammar (EN/RU/CS -> Canonical MovementPattern & decimal Set Metrics).";

    private const decimal PoundsToKilograms = 0.45359237m;

    /// <summary>
    /// Parses natural-language workout feedback (for example, <c>"did 3 sets of 10 reps of romanian dead lift 80kg"</c>, <c>"RDL 3x10 @ 80 kg RPE 8"</c>, or <c>"румынская тяга 3 подхода по 10 повторений 80 кг"</c>) into structured <see cref="LoggedWorkoutSetInputDto"/> rows.
    /// </summary>
    /// <param name="feedbackText">Raw user workout feedback message.</param>
    /// <param name="startingSetOrder">Initial 1-based set sequence index (<c>&gt;= 1</c>).</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying expanded <see cref="LoggedWorkoutSetInputDto"/> rows.</returns>
    public static CalculationOutcome<IReadOnlyList<LoggedWorkoutSetInputDto>> Parse(
        string feedbackText,
        int startingSetOrder = 1)
    {
        string provenanceId = CalculationProvenance.ComputeId(
            FormulaKey,
            ("text", feedbackText ?? string.Empty),
            ("startOrder", startingSetOrder.ToString(CultureInfo.InvariantCulture)));

        if (startingSetOrder < 1)
        {
            return CalculationOutcome.Failure<IReadOnlyList<LoggedWorkoutSetInputDto>>(
                "INVALID_STARTING_SET_ORDER",
                "Starting set order must be >= 1.",
                provenanceId,
                ParserCitation);
        }

        if (string.IsNullOrWhiteSpace(feedbackText))
        {
            return CalculationOutcome.Failure<IReadOnlyList<LoggedWorkoutSetInputDto>>(
                "EMPTY_WORKOUT_FEEDBACK",
                "Workout feedback text cannot be empty.",
                provenanceId,
                ParserCitation);
        }

        string[] segments = feedbackText.Split(['\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var outputSets = new List<LoggedWorkoutSetInputDto>();
        int nextOrder = startingSetOrder;

        foreach (string segment in segments)
        {
            if (!TryParseSegment(segment, ref nextOrder, outputSets, out string? errorCode, out string? errorMessage))
            {
                return CalculationOutcome.Failure<IReadOnlyList<LoggedWorkoutSetInputDto>>(
                    errorCode ?? "UNPARSEABLE_WORKOUT_FEEDBACK",
                    errorMessage ?? "Could not extract valid exercise sets and repetitions from workout feedback.",
                    provenanceId,
                    ParserCitation);
            }
        }

        if (outputSets.Count == 0)
        {
            return CalculationOutcome.Failure<IReadOnlyList<LoggedWorkoutSetInputDto>>(
                "NO_WORKOUT_SETS_PARSED",
                "No valid workout sets were found in the feedback message.",
                provenanceId,
                ParserCitation);
        }

        return CalculationOutcome.Success<IReadOnlyList<LoggedWorkoutSetInputDto>>(outputSets, provenanceId, ParserCitation);
    }

    private static bool TryParseSegment(
        string segment,
        ref int nextOrder,
        List<LoggedWorkoutSetInputDto> outputSets,
        out string? errorCode,
        out string? errorMessage)
    {
        errorCode = null;
        errorMessage = null;
        string working = segment;

        if (!TryExtractRpeAndRir(ref working, out decimal? rpe, out int? rir, out errorCode, out errorMessage))
        {
            return false;
        }

        ExtractPainAnnotation(ref working, out bool painFlag, out int? painSeverity, out string? painLocation, out string? painNotes);

        if (!TryExtractSetsRepsAndLoad(ref working, segment, out int setCount, out int reps, out decimal? loadKg, out int? durationSeconds, out errorCode, out errorMessage))
        {
            return false;
        }

        MultilingualExerciseLexicon.ResolvedExercise resolved = MultilingualExerciseLexicon.Resolve(working);
        for (int index = 0; index < setCount; index++)
        {
            outputSets.Add(new LoggedWorkoutSetInputDto(
                SetOrder: nextOrder++,
                ExerciseCode: resolved.ExerciseCode,
                ExerciseDisplayName: resolved.DisplayName,
                MovementPattern: resolved.MovementPattern,
                IsUnilateral: resolved.IsUnilateral,
                Reps: reps,
                LoadKg: loadKg,
                DurationSeconds: durationSeconds,
                DistanceMeters: null,
                Rir: rir,
                Rpe: rpe,
                PainFlag: painFlag,
                PainLocation: painLocation,
                PainSeverity: painSeverity,
                PainNotes: painNotes));
        }

        return true;
    }

    private static bool TryExtractRpeAndRir(
        ref string working,
        out decimal? rpe,
        out int? rir,
        out string? errorCode,
        out string? errorMessage)
    {
        rpe = null;
        rir = null;
        errorCode = null;
        errorMessage = null;

        Match rpeMatch = RpeRegex().Match(working);
        if (rpeMatch.Success)
        {
            decimal parsedRpe = ParseDecimalToken(rpeMatch.Groups["rpe"].Value);
            if (parsedRpe is < 1.0m or > 10.0m)
            {
                errorCode = "INVALID_WORKOUT_RPE";
                errorMessage = "Logged RPE must be within [1.0, 10.0].";
                return false;
            }

            rpe = parsedRpe;
            working = ReplaceSpanWithSpace(working, rpeMatch.Index, rpeMatch.Length);
        }

        Match rirMatch = RirRegex().Match(working);
        if (rirMatch.Success)
        {
            string rawRir = rirMatch.Groups["rir1"].Success ? rirMatch.Groups["rir1"].Value : rirMatch.Groups["rir2"].Value;
            int parsedRir = int.Parse(rawRir, CultureInfo.InvariantCulture);
            if (parsedRir is < 0 or > 10)
            {
                errorCode = "INVALID_WORKOUT_RIR";
                errorMessage = "Logged RIR must be within [0, 10].";
                return false;
            }

            rir = parsedRir;
            working = ReplaceSpanWithSpace(working, rirMatch.Index, rirMatch.Length);
        }

        return true;
    }

    private static void ExtractPainAnnotation(
        ref string working,
        out bool painFlag,
        out int? painSeverity,
        out string? painLocation,
        out string? painNotes)
    {
        painFlag = false;
        painSeverity = null;
        painLocation = null;
        painNotes = null;

        Match painMatch = PainRegex().Match(working);
        if (!painMatch.Success)
        {
            return;
        }

        painFlag = true;
        if (painMatch.Groups["sev"].Success && int.TryParse(painMatch.Groups["sev"].Value, CultureInfo.InvariantCulture, out int sev) && sev is >= 1 and <= 10)
        {
            painSeverity = sev;
        }

        if (painMatch.Groups["loc"].Success && !string.IsNullOrWhiteSpace(painMatch.Groups["loc"].Value))
        {
            painLocation = painMatch.Groups["loc"].Value.Trim();
            painNotes = painMatch.Value.Trim();
        }

        working = ReplaceSpanWithSpace(working, painMatch.Index, painMatch.Length);
    }

    private static bool TryExtractSetsRepsAndLoad(
        ref string working,
        string originalSegment,
        out int setCount,
        out int reps,
        out decimal? loadKg,
        out int? durationSeconds,
        out string? errorCode,
        out string? errorMessage)
    {
        setCount = 1;
        reps = 0;
        loadKg = null;
        durationSeconds = null;
        errorCode = null;
        errorMessage = null;

        Match tripleMatch = TripleSetRepLoadRegex().Match(working);
        if (tripleMatch.Success)
        {
            setCount = int.Parse(tripleMatch.Groups["sets"].Value, CultureInfo.InvariantCulture);
            reps = int.Parse(tripleMatch.Groups["reps"].Value, CultureInfo.InvariantCulture);
            loadKg = ConvertParsedLoad(tripleMatch.Groups["load"].Value, tripleMatch.Groups["unit"].Value);
            working = ReplaceSpanWithSpace(working, tripleMatch.Index, tripleMatch.Length);
            return ValidateExtractedWorkDimensions(setCount, reps, loadKg, durationSeconds, out errorCode, out errorMessage);
        }

        ExtractLoadToken(ref working, originalSegment, out loadKg);
        bool matchedCompact = TryExtractCompactSetsByReps(ref working, ref setCount, ref reps);
        if (!matchedCompact)
        {
            ExtractExplicitWordSetsAndReps(ref working, ref setCount, ref reps, ref durationSeconds);
        }

        return ValidateExtractedWorkDimensions(setCount, reps, loadKg, durationSeconds, out errorCode, out errorMessage);
    }

    private static void ExtractLoadToken(ref string working, string originalSegment, out decimal? loadKg)
    {
        loadKg = null;
        Match loadMatch = LoadRegex().Match(working);
        if (loadMatch.Success)
        {
            loadKg = ConvertParsedLoad(loadMatch.Groups["val"].Value, loadMatch.Groups["unit"].Value);
            working = ReplaceSpanWithSpace(working, loadMatch.Index, loadMatch.Length);
            return;
        }

        if (MultilingualExerciseLexicon.IsBodyweightKeywordPresent(originalSegment))
        {
            loadKg = null;
        }
    }

    private static bool TryExtractCompactSetsByReps(ref string working, ref int setCount, ref int reps)
    {
        Match compactMatch = CompactSetsRepsRegex().Match(working);
        if (!compactMatch.Success)
        {
            return false;
        }

        setCount = int.Parse(compactMatch.Groups["sets"].Value, CultureInfo.InvariantCulture);
        reps = int.Parse(compactMatch.Groups["reps"].Value, CultureInfo.InvariantCulture);
        working = ReplaceSpanWithSpace(working, compactMatch.Index, compactMatch.Length);
        return true;
    }

    private static void ExtractExplicitWordSetsAndReps(
        ref string working,
        ref int setCount,
        ref int reps,
        ref int? durationSeconds)
    {
        Match setsMatch = ExplicitSetsRegex().Match(working);
        if (setsMatch.Success)
        {
            setCount = int.Parse(setsMatch.Groups["sets"].Value, CultureInfo.InvariantCulture);
            working = ReplaceSpanWithSpace(working, setsMatch.Index, setsMatch.Length);
        }

        Match repsMatch = ExplicitRepsRegex().Match(working);
        if (repsMatch.Success)
        {
            reps = int.Parse(repsMatch.Groups["reps"].Value, CultureInfo.InvariantCulture);
            working = ReplaceSpanWithSpace(working, repsMatch.Index, repsMatch.Length);
        }

        Match durationMatch = ExplicitDurationRegex().Match(working);
        if (durationMatch.Success)
        {
            int rawDuration = int.Parse(durationMatch.Groups["dur"].Value, CultureInfo.InvariantCulture);
            string unit = durationMatch.Groups["dunit"].Value.ToUpperInvariant();
            bool isMinutes = unit.StartsWith("MIN", StringComparison.Ordinal) || unit.StartsWith("МИН", StringComparison.Ordinal);
            durationSeconds = isMinutes ? rawDuration * 60 : rawDuration;
            working = ReplaceSpanWithSpace(working, durationMatch.Index, durationMatch.Length);
        }
    }

    private static bool ValidateExtractedWorkDimensions(
        int setCount,
        int reps,
        decimal? loadKg,
        int? durationSeconds,
        out string? errorCode,
        out string? errorMessage)
    {
        errorCode = null;
        errorMessage = null;

        if (setCount is < 1 or > 50)
        {
            errorCode = "INVALID_WORKOUT_SET_COUNT";
            errorMessage = "Parsed set count must be between 1 and 50.";
            return false;
        }

        if (reps <= 0 && (!durationSeconds.HasValue || durationSeconds.Value <= 0))
        {
            errorCode = "MISSING_REPS_OR_DURATION";
            errorMessage = "Workout feedback must specify positive repetitions (for example, '3x10' or '3 sets of 10 reps') or duration.";
            return false;
        }

        if (reps > 1000)
        {
            errorCode = "INVALID_WORKOUT_REPS";
            errorMessage = "Repetitions per set cannot exceed 1000.";
            return false;
        }

        if (loadKg.HasValue && loadKg.Value is < 0m or > 1000m)
        {
            errorCode = "INVALID_WORKOUT_LOAD_KG";
            errorMessage = "External load must be within [0.0, 1000.0] kg.";
            return false;
        }

        return true;
    }

    private static decimal ConvertParsedLoad(string rawNumber, string rawUnit)
    {
        decimal numeric = ParseDecimalToken(rawNumber);
        string unitUpper = rawUnit.ToUpperInvariant();
        if (unitUpper.StartsWith("LB", StringComparison.Ordinal) || unitUpper.StartsWith("ФУНТ", StringComparison.Ordinal))
        {
            return DecimalMath.Round(numeric * PoundsToKilograms, 2);
        }

        return DecimalMath.Round(numeric, 2);
    }

    private static decimal ParseDecimalToken(string token) =>
        decimal.Parse(token.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    private static string ReplaceSpanWithSpace(string text, int start, int length) =>
        string.Concat(text.AsSpan(0, start), " ", text.AsSpan(start + length));

    [GeneratedRegex(@"(?:@\s*)?(?<![\p{L}])(?:rpe|рпе)\s*[:=]?\s*(?<rpe>\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 250)]
    private static partial Regex RpeRegex();

    [GeneratedRegex(@"(?:(?<![\p{L}])(?:rir|рир)\s*[:=]?\s*(?<rir1>\d+)|(?<![\p{L}\p{N}])(?<rir2>\d+)\s*(?:rir|рир|в\s+запасе|v\s+rezerv\p{L}*)(?![\p{L}]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 250)]
    private static partial Regex RirRegex();

    [GeneratedRegex(@"(?<![\p{L}])(?:pain|боль|bolest)\s*(?:(?<sev>\d{1,2})\s*/\s*10)?(?:\s+(?:in|at|on|в|на)?\s*(?<loc>[\p{L}_]+(?:\s+[\p{L}_]+){0,2}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 250)]
    private static partial Regex PainRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?<sets>\d+)\s*[xX×*хХ]\s*(?<reps>\d+)\s*[xX×*хХ]\s*(?<load>\d+(?:[.,]\d+)?)\s*(?<unit>kg|kgs|кг|lb|lbs)?(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 250)]
    private static partial Regex TripleSetRepLoadRegex();

    [GeneratedRegex(@"(?:@\s*)?(?<![\p{L}\p{N}-])(?<val>-?\d+(?:[.,]\d+)?)\s*(?<unit>kg|kgs|кг|килограмм\p{L}*|lb|lbs|фунт\p{L}*)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 250)]
    private static partial Regex LoadRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}-])(?<sets>\d+)\s*[xX×*хХ]\s*(?<reps>\d+)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 250)]
    private static partial Regex CompactSetsRepsRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}-])(?<sets>\d+)\s*(?:sets?|подход\p{L}*|сет\p{L}*|séri\p{L}*|seri\p{L}*)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 250)]
    private static partial Regex ExplicitSetsRegex();

    [GeneratedRegex(@"(?:(?<![\p{L}])(?:по|po)\s+)?(?<![\p{L}\p{N}-])(?<reps>\d+)\s*(?:reps?|repetitions?|повтор\p{L}*|раз(?![\p{L}])|opakov\p{L}*|opak\.?)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 250)]
    private static partial Regex ExplicitRepsRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}-])(?<dur>\d+)\s*(?<dunit>sec|secs|seconds?|сек\p{L}*|min|mins|minutes?|мин\p{L}*)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 250)]
    private static partial Regex ExplicitDurationRegex();
}
