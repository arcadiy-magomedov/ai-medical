using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

internal static class MultilingualExerciseLexicon
{
    private static readonly FrozenSet<string> _stopWords = new[]
    {
        "DID", "I", "PERFORMED", "COMPLETED", "LOGGED", "TODAY", "YESTERDAY",
        "OF", "AT", "WITH", "FOR", "IN", "ON", "AND", "THEN", "WEIGHT", "LOAD", "BARBELL_WEIGHT",
        "BODYWEIGHT", "BW",
        "СДЕЛАЛ", "СДЕЛАЛА", "ВЫПОЛНИЛ", "ВЫПОЛНИЛА", "СЕГОДНЯ", "ВЧЕРА",
        "ПО", "В", "НА", "С", "СО", "ВЕСОМ", "ВЕС", "СОБСТВЕННЫЙ", "БЕЗ", "ВЕСА", "ПОТОМ",
        "JSEM", "DAL", "DALA", "ODJEL", "ODJELA", "DNES", "SE", "S", "ZATEZI", "PO", "VLASTNI", "VAHA", "PAK",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, ExerciseCatalogEntry> _aliases = BuildAliases();

    private static readonly FrozenDictionary<char, string> _cyrillicTranslit = new Dictionary<char, string>
    {
        ['А'] = "a",
        ['Б'] = "b",
        ['В'] = "v",
        ['Г'] = "g",
        ['Д'] = "d",
        ['Е'] = "e",
        ['Ё'] = "e",
        ['Ж'] = "zh",
        ['З'] = "z",
        ['И'] = "i",
        ['Й'] = "y",
        ['К'] = "k",
        ['Л'] = "l",
        ['М'] = "m",
        ['Н'] = "n",
        ['О'] = "o",
        ['П'] = "p",
        ['Р'] = "r",
        ['С'] = "s",
        ['Т'] = "t",
        ['У'] = "u",
        ['Ф'] = "f",
        ['Х'] = "kh",
        ['Ц'] = "ts",
        ['Ч'] = "ch",
        ['Ш'] = "sh",
        ['Щ'] = "shch",
        ['Ъ'] = "",
        ['Ы'] = "y",
        ['Ь'] = "",
        ['Э'] = "e",
        ['Ю'] = "yu",
        ['Я'] = "ya",
    }.ToFrozenDictionary();

    public static ResolvedExercise Resolve(string rawRemainingPhrase)
    {
        string cleanedDisplay = CleanPhraseTokens(rawRemainingPhrase, out string foldedLookupKey, out bool explicitUnilateral);
        if (_aliases.TryGetValue(foldedLookupKey, out ExerciseCatalogEntry? exact))
        {
            string display = HasNonAsciiLetters(cleanedDisplay) ? cleanedDisplay : exact.CanonicalDisplayNameEn;
            return new ResolvedExercise(exact.ExerciseCode, display, exact.Pattern, explicitUnilateral || exact.DefaultUnilateral);
        }

        foreach ((string aliasKey, ExerciseCatalogEntry entry) in _aliases)
        {
            if (aliasKey.Length >= 4 && ContainsWholePhrase(foldedLookupKey, aliasKey))
            {
                string display = HasNonAsciiLetters(cleanedDisplay) ? cleanedDisplay : entry.CanonicalDisplayNameEn;
                return new ResolvedExercise(entry.ExerciseCode, display, entry.Pattern, explicitUnilateral || entry.DefaultUnilateral);
            }
        }

        string fallbackCode = BuildFallbackSlug(foldedLookupKey);
        MovementPattern inferredPattern = InferPatternFromKeywords(foldedLookupKey);
        string fallbackDisplay = string.IsNullOrWhiteSpace(cleanedDisplay) ? "Logged Exercise" : cleanedDisplay;
        return new ResolvedExercise(fallbackCode, fallbackDisplay, inferredPattern, explicitUnilateral);
    }

    public static bool IsBodyweightKeywordPresent(string rawSegment)
    {
        string folded = FoldUpperAsciiAndCyrillic(rawSegment);
        return folded.Contains("BODYWEIGHT", StringComparison.Ordinal)
            || ContainsWholePhrase(folded, "BW")
            || folded.Contains("БЕЗ ВЕСА", StringComparison.Ordinal)
            || folded.Contains("СОБСТВЕННЫЙ ВЕС", StringComparison.Ordinal)
            || folded.Contains("VLASTNI VAHA", StringComparison.Ordinal);
    }

    private static string CleanPhraseTokens(string raw, out string foldedLookupKey, out bool explicitUnilateral)
    {
        explicitUnilateral = false;
        string normalizedPunct = raw
            .Replace('@', ' ')
            .Replace(':', ' ')
            .Replace('-', ' ')
            .Replace('—', ' ')
            .Replace(',', ' ')
            .Replace('.', ' ')
            .Replace('(', ' ')
            .Replace(')', ' ');

        string[] rawTokens = normalizedPunct.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var keptOriginal = new List<string>(rawTokens.Length);
        var keptFolded = new List<string>(rawTokens.Length);

        foreach (string token in rawTokens)
        {
            string folded = FoldUpperAsciiAndCyrillic(token);
            if (string.IsNullOrWhiteSpace(folded) || _stopWords.Contains(folded))
            {
                continue;
            }

            if (folded is "UNILATERAL" or "SINGLE" or "ОДНОЙ" or "JEDNOU")
            {
                explicitUnilateral = true;
            }

            keptOriginal.Add(token);
            keptFolded.Add(folded);
        }

        foldedLookupKey = string.Join(' ', keptFolded);
        return string.Join(' ', keptOriginal);
    }

    private static string FoldUpperAsciiAndCyrillic(string text)
    {
        string decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
        {
            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            char upper = char.ToUpperInvariant(ch);
            if (upper == 'Ё')
            {
                upper = 'Е';
            }

            if (char.IsLetterOrDigit(upper) || upper == ' ')
            {
                sb.Append(upper);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static bool ContainsWholePhrase(string haystack, string needle)
    {
        int idx = haystack.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0)
        {
            return false;
        }

        bool leftOk = idx == 0 || haystack[idx - 1] == ' ';
        int end = idx + needle.Length;
        bool rightOk = end == haystack.Length || haystack[end] == ' ';
        return leftOk && rightOk;
    }

    private static bool HasNonAsciiLetters(string value) =>
        value.Any(static ch => ch > 127 && char.IsLetter(ch));

    private static string BuildFallbackSlug(string foldedUpper)
    {
        var sb = new StringBuilder(foldedUpper.Length + 8);
        bool lastWasUnderscore = true;

        foreach (char ch in foldedUpper)
        {
            if (char.IsAsciiLetterUpper(ch))
            {
                sb.Append((char)(ch + ('a' - 'A')));
                lastWasUnderscore = false;
            }
            else if (char.IsAsciiDigit(ch))
            {
                sb.Append(ch);
                lastWasUnderscore = false;
            }
            else if (_cyrillicTranslit.TryGetValue(ch, out string? translit))
            {
                if (translit.Length > 0)
                {
                    sb.Append(translit);
                    lastWasUnderscore = false;
                }
            }
            else if (!lastWasUnderscore && sb.Length > 0)
            {
                sb.Append('_');
                lastWasUnderscore = true;
            }
        }

        while (sb.Length > 0 && sb[^1] == '_')
        {
            sb.Length--;
        }

        if (sb.Length > 76)
        {
            sb.Length = 76;
            while (sb.Length > 0 && sb[^1] == '_')
            {
                sb.Length--;
            }
        }

        return sb.Length >= 2 ? sb.ToString() : "logged_exercise";
    }

    private static MovementPattern InferPatternFromKeywords(string folded)
    {
        if (folded.Contains("DEADLIFT", StringComparison.Ordinal) || folded.Contains("RDL", StringComparison.Ordinal) || folded.Contains("HINGE", StringComparison.Ordinal) || folded.Contains("ТЯГА", StringComparison.Ordinal) && folded.Contains("РУМЫН", StringComparison.Ordinal) || folded.Contains("TAH", StringComparison.Ordinal))
        {
            return MovementPattern.Hinge;
        }

        if (folded.Contains("LUNGE", StringComparison.Ordinal) || folded.Contains("SPLIT SQUAT", StringComparison.Ordinal) || folded.Contains("ВЫПАД", StringComparison.Ordinal) || folded.Contains("VYPAD", StringComparison.Ordinal))
        {
            return MovementPattern.LungeSingleLeg;
        }

        if (folded.Contains("SQUAT", StringComparison.Ordinal) || folded.Contains("ПРИСЕД", StringComparison.Ordinal) || folded.Contains("DREP", StringComparison.Ordinal))
        {
            return MovementPattern.Squat;
        }

        if (folded.Contains("OVERHEAD", StringComparison.Ordinal) || folded.Contains("OHP", StringComparison.Ordinal) || folded.Contains("SHOULDER PRESS", StringComparison.Ordinal) || folded.Contains("АРМЕЙСК", StringComparison.Ordinal) || folded.Contains("NAD HLAVU", StringComparison.Ordinal))
        {
            return MovementPattern.VerticalPush;
        }

        if (folded.Contains("BENCH", StringComparison.Ordinal) || folded.Contains("PUSH UP", StringComparison.Ordinal) || folded.Contains("ЖИМ", StringComparison.Ordinal) || folded.Contains("TLAK", StringComparison.Ordinal) || folded.Contains("KLIKY", StringComparison.Ordinal))
        {
            return MovementPattern.HorizontalPush;
        }

        if (folded.Contains("PULL UP", StringComparison.Ordinal) || folded.Contains("PULLDOWN", StringComparison.Ordinal) || folded.Contains("CHIN UP", StringComparison.Ordinal) || folded.Contains("ПОДТЯГ", StringComparison.Ordinal) || folded.Contains("SHYB", StringComparison.Ordinal))
        {
            return MovementPattern.VerticalPull;
        }

        if (folded.Contains("ROW", StringComparison.Ordinal) || folded.Contains("НАКЛОНЕ", StringComparison.Ordinal) || folded.Contains("PRITAH", StringComparison.Ordinal))
        {
            return MovementPattern.HorizontalPull;
        }

        return InferSecondaryPattern(folded);
    }

    private static MovementPattern InferSecondaryPattern(string folded)
    {
        if (folded.Contains("CARRY", StringComparison.Ordinal) || folded.Contains("FARMER", StringComparison.Ordinal) || folded.Contains("ФЕРМЕР", StringComparison.Ordinal))
        {
            return MovementPattern.Carry;
        }

        if (folded.Contains("PLANK", StringComparison.Ordinal) || folded.Contains("CORE", StringComparison.Ordinal) || folded.Contains("ПЛАНК", StringComparison.Ordinal) || folded.Contains("PRKNO", StringComparison.Ordinal))
        {
            return MovementPattern.Core;
        }

        if (folded.Contains("RUN", StringComparison.Ordinal) || folded.Contains("BIKE", StringComparison.Ordinal) || folded.Contains("БЕГ", StringComparison.Ordinal) || folded.Contains("BEH", StringComparison.Ordinal))
        {
            return MovementPattern.Cardio;
        }

        if (folded.Contains("MOBILITY", StringComparison.Ordinal) || folded.Contains("STRETCH", StringComparison.Ordinal) || folded.Contains("РАСТЯЖ", StringComparison.Ordinal))
        {
            return MovementPattern.Mobility;
        }

        return MovementPattern.Isolation;
    }

    private static FrozenDictionary<string, ExerciseCatalogEntry> BuildAliases()
    {
        var map = new Dictionary<string, ExerciseCatalogEntry>(StringComparer.Ordinal);
        AddLowerBodyAliases(map);
        AddUpperBodyAndCoreAliases(map);
        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static void AddLowerBodyAliases(Dictionary<string, ExerciseCatalogEntry> map)
    {
        Register(map, new("romanian_deadlift", "Romanian Deadlift", MovementPattern.Hinge, false),
            ["ROMANIAN DEADLIFT", "ROMANIAN DEAD LIFT", "RDL", "BARBELL RDL", "DB RDL", "РУМЫНСКАЯ ТЯГА", "РУМЫНСКУЮ ТЯГУ", "РУМЫНСКОЙ ТЯГИ", "МЕРТВАЯ ТЯГА", "RUMUNSKY MRTVY TAH"]);
        Register(map, new("conventional_deadlift", "Conventional Deadlift", MovementPattern.Hinge, false),
            ["DEADLIFT", "DEAD LIFT", "CONVENTIONAL DEADLIFT", "BARBELL DEADLIFT", "СТАНОВАЯ ТЯГА", "СТАНОВУЮ ТЯГУ", "MRTVY TAH"]);
        Register(map, new("trap_bar_deadlift", "Trap Bar Deadlift", MovementPattern.Hinge, false),
            ["TRAP BAR DEADLIFT", "HEX BAR DEADLIFT", "ТЯГА ТРЭП ГРИФА", "TRAP BAR MRTVY TAH"]);
        Register(map, new("barbell_hip_thrust", "Barbell Hip Thrust", MovementPattern.Hinge, false),
            ["HIP THRUST", "HIP THRUSTS", "BARBELL HIP THRUST", "ЯГОДИЧНЫЙ МОСТ", "ЯГОДИЧНЫЙ МОСТИК"]);
        Register(map, new("kettlebell_swing", "Kettlebell Swing", MovementPattern.Hinge, false),
            ["KETTLEBELL SWING", "KB SWING", "МАХИ ГИРЕЙ"]);
        Register(map, new("barbell_back_squat", "Barbell Back Squat", MovementPattern.Squat, false),
            ["BACK SQUAT", "BARBELL SQUAT", "SQUAT", "SQUATS", "ПРИСЕД", "ПРИСЕДАНИЯ", "ПРИСЕДАНИЯ СО ШТАНГОЙ", "DREP", "DREPY"]);
        Register(map, new("front_squat", "Front Squat", MovementPattern.Squat, false),
            ["FRONT SQUAT", "ФРОНТАЛЬНЫЙ ПРИСЕД", "ФРОНТАЛЬНЫЕ ПРИСЕДАНИЯ", "CELNI DREP"]);
        Register(map, new("goblet_squat", "Goblet Squat", MovementPattern.Squat, false),
            ["GOBLET SQUAT", "ГОБЛЕТ ПРИСЕД", "GOBLET DREP"]);
        Register(map, new("leg_press", "Leg Press", MovementPattern.Squat, false),
            ["LEG PRESS", "LEGPRESS", "ЖИМ НОГАМИ"]);
        Register(map, new("bulgarian_split_squat", "Bulgarian Split Squat", MovementPattern.LungeSingleLeg, true),
            ["BULGARIAN SPLIT SQUAT", "BSS", "БОЛГАРСКИЕ ВЫПАДЫ", "БОЛГАРСКИЙ СПЛИТ ПРИСЕД", "BULHARSKY DREP"]);
        Register(map, new("walking_lunge", "Walking Lunge", MovementPattern.LungeSingleLeg, true),
            ["WALKING LUNGE", "LUNGES", "LUNGE", "ВЫПАДЫ", "VYPADY"]);
    }

    private static void AddUpperBodyAndCoreAliases(Dictionary<string, ExerciseCatalogEntry> map)
    {
        Register(map, new("barbell_bench_press", "Barbell Bench Press", MovementPattern.HorizontalPush, false),
            ["BENCH PRESS", "BARBELL BENCH PRESS", "BENCH", "BENCHPRESS", "ЖИМ ЛЕЖА", "ЖИМ ШТАНГИ ЛЕЖА", "BENCPres".ToUpperInvariant(), "TLAK NA LAVICI"]);
        Register(map, new("dumbbell_bench_press", "Dumbbell Bench Press", MovementPattern.HorizontalPush, false),
            ["DUMBBELL BENCH PRESS", "DB BENCH PRESS", "ЖИМ ГАНТЕЛЕЙ ЛЕЖА", "TLAKY S JEDNORUCKAMI"]);
        Register(map, new("incline_bench_press", "Incline Bench Press", MovementPattern.HorizontalPush, false),
            ["INCLINE BENCH PRESS", "INCLINE PRESS", "ЖИМ НА НАКЛОННОЙ", "TLAK NA SIKME LAVICI"]);
        Register(map, new("push_up", "Push-Up", MovementPattern.HorizontalPush, false),
            ["PUSH UP", "PUSH UPS", "PUSHUP", "PUSHUPS", "ОТЖИМАНИЯ", "KLIKY"]);
        Register(map, new("barbell_bent_over_row", "Barbell Bent-Over Row", MovementPattern.HorizontalPull, false),
            ["BARBELL ROW", "BENT OVER ROW", "ТЯГА ШТАНГИ В НАКЛОНЕ", "ТЯГА В НАКЛОНЕ", "PRITAHY VELKE CINKY"]);
        Register(map, new("one_arm_dumbbell_row", "One-Arm Dumbbell Row", MovementPattern.HorizontalPull, true),
            ["DUMBBELL ROW", "DB ROW", "ONE ARM ROW", "ТЯГА ГАНТЕЛИ В НАКЛОНЕ", "ТЯГА ГАНТЕЛИ ОДНОЙ РУКОЙ", "PRITAHY JEDNORUCKY"]);
        Register(map, new("seated_cable_row", "Seated Cable Row", MovementPattern.HorizontalPull, false),
            ["SEATED CABLE ROW", "CABLE ROW", "ТЯГА ГОРИЗОНТАЛЬНОГО БЛОКА", "ГОРИЗОНТАЛЬНАЯ ТЯГА", "PRITAHY SPODNI KLADKY"]);
        Register(map, new("overhead_press", "Overhead Press", MovementPattern.VerticalPush, false),
            ["OVERHEAD PRESS", "OHP", "MILITARY PRESS", "SHOULDER PRESS", "АРМЕЙСКИЙ ЖИМ", "ЖИМ СТОЯ", "TLAK NAD HLAVU"]);
        Register(map, new("dip", "Parallel Bar Dip", MovementPattern.VerticalPush, false),
            ["DIP", "DIPS", "ОТЖИМАНИЯ НА БРУСЬЯХ", "БРУСЬЯ", "DIPY", "KLIKY NA BRADLECH"]);
        Register(map, new("pull_up", "Pull-Up", MovementPattern.VerticalPull, false),
            ["PULL UP", "PULL UPS", "PULLUPS", "CHIN UP", "CHIN UPS", "ПОДТЯГИВАНИЯ", "SHYBY", "PRITAHY NA HRAZDE"]);
        Register(map, new("lat_pulldown", "Lat Pulldown", MovementPattern.VerticalPull, false),
            ["LAT PULLDOWN", "PULLDOWN", "ТЯГА ВЕРХНЕГО БЛОКА", "ВЕРТИКАЛЬНАЯ ТЯГА", "STAHOVANI HORNI KLADKY"]);
        Register(map, new("farmers_walk", "Farmer's Walk", MovementPattern.Carry, false),
            ["FARMERS WALK", "FARMER WALK", "FARMER CARRY", "ПРОГУЛКА ФЕРМЕРА", "FARMARSKA CHUZE"]);
        Register(map, new("plank", "Plank", MovementPattern.Core, false),
            ["PLANK", "ПЛАНКА", "PRKNO"]);
        Register(map, new("bicep_curl", "Bicep Curl", MovementPattern.Isolation, false),
            ["BICEP CURL", "BICEPS CURL", "BARBELL CURL", "ПОДЪЕМ НА БИЦЕПС", "СГИБАНИЯ НА БИЦЕПС", "BICEPSOVY ZDVIH"]);
        Register(map, new("lateral_raise", "Lateral Raise", MovementPattern.Isolation, false),
            ["LATERAL RAISE", "LATERAL RAISES", "МАХИ ГАНТЕЛЯМИ В СТОРОНЫ", "UPAZOVANI"]);
    }

    private static void Register(Dictionary<string, ExerciseCatalogEntry> map, ExerciseCatalogEntry entry, ReadOnlySpan<string> aliases)
    {
        foreach (string alias in aliases)
        {
            map[FoldUpperAsciiAndCyrillic(alias)] = entry;
            _ = CleanPhraseTokens(alias, out string stopWordStrippedAliasKey, out _);
            if (!string.IsNullOrWhiteSpace(stopWordStrippedAliasKey))
            {
                map[stopWordStrippedAliasKey] = entry;
            }
        }
    }

    internal sealed record ResolvedExercise(
        string ExerciseCode,
        string DisplayName,
        MovementPattern MovementPattern,
        bool IsUnilateral);

    private sealed record ExerciseCatalogEntry(
        string ExerciseCode,
        string CanonicalDisplayNameEn,
        MovementPattern Pattern,
        bool DefaultUnilateral);
}
