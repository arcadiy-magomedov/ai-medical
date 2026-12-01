using System.Collections.Frozen;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.ReferenceRanges;

internal static class CuratedReferenceIntervalCatalog
{
    private const int PediatricUpperSentinelDays = 6574;
    private static readonly FrozenDictionary<string, AnalyteIntervalTable> _tables = BuildCatalog();

    public static bool TryGetCanonicalUnit(string loincCode, out string canonicalUnit)
    {
        if (_tables.TryGetValue(loincCode, out AnalyteIntervalTable? table))
        {
            canonicalUnit = table.CanonicalUnit;
            return true;
        }

        canonicalUnit = string.Empty;
        return false;
    }

    public static (decimal? Low, decimal? High) LookupBounds(
        LoincCode? loincCode,
        ExactClinicalAge age,
        SexAtBirth sex,
        List<string> warnings)
    {
        if (loincCode is null || !_tables.TryGetValue(loincCode.Value, out AnalyteIntervalTable? table))
        {
            return (null, null);
        }

        if (sex != SexAtBirth.Intersex)
        {
            IntervalStratum? match = table.Match(age, sex);
            return match.HasValue ? (match.Value.Low, match.Value.High) : (null, null);
        }

        return LookupIntersexUnionBounds(table, age, warnings);
    }

    private static (decimal? Low, decimal? High) LookupIntersexUnionBounds(
        AnalyteIntervalTable table,
        ExactClinicalAge age,
        List<string> warnings)
    {
        IntervalStratum? maleMatch = table.Match(age, SexAtBirth.Male);
        IntervalStratum? femaleMatch = table.Match(age, SexAtBirth.Female);
        if (maleMatch is null && femaleMatch is null)
        {
            return (null, null);
        }

        if (maleMatch is not null && femaleMatch is not null
            && (maleMatch.Value.Low != femaleMatch.Value.Low || maleMatch.Value.High != femaleMatch.Value.High))
        {
            warnings.Add("SEX_SPECIFIC_RANGE_AMBIGUOUS");
            decimal? unionLow = maleMatch.Value.Low.HasValue && femaleMatch.Value.Low.HasValue
                ? decimal.Min(maleMatch.Value.Low.Value, femaleMatch.Value.Low.Value)
                : maleMatch.Value.Low ?? femaleMatch.Value.Low;
            decimal? unionHigh = maleMatch.Value.High.HasValue && femaleMatch.Value.High.HasValue
                ? decimal.Max(maleMatch.Value.High.Value, femaleMatch.Value.High.Value)
                : maleMatch.Value.High ?? femaleMatch.Value.High;
            return (unionLow, unionHigh);
        }

        IntervalStratum single = maleMatch ?? femaleMatch!.Value;
        return (single.Low, single.High);
    }

    private static FrozenDictionary<string, AnalyteIntervalTable> BuildCatalog()
    {
        var map = new Dictionary<string, AnalyteIntervalTable>(StringComparer.Ordinal);
        AddPediatricCriticalAnalytes(map);
        AddHematologyAndElectrolytes(map);
        AddHepaticAndRenalAnalytes(map);
        AddLipidsAndGlycemicAnalytes(map);
        AddEndocrineAndCardiacAnalytes(map);
        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static void AddPediatricCriticalAnalytes(Dictionary<string, AnalyteIntervalTable> map)
    {
        map["6768-6"] = new AnalyteIntervalTable("U/L",
        [
            IntervalStratum.BothSexes(0, 28, 90m, 273m),
            IntervalStratum.BothSexes(29, 364, 134m, 518m),
            IntervalStratum.YearsBothSexes(1, 9, 142m, 335m),
            IntervalStratum.YearsSex(10, 14, SexAtBirth.Male, 116m, 468m),
            IntervalStratum.YearsSex(10, 14, SexAtBirth.Female, 105m, 420m),
            IntervalStratum.YearsSex(15, 17, SexAtBirth.Male, 82m, 331m),
            IntervalStratum.YearsSex(15, 17, SexAtBirth.Female, 50m, 162m),
            IntervalStratum.AdultSex(SexAtBirth.Male, 40m, 129m),
            IntervalStratum.AdultSex(SexAtBirth.Female, 35m, 104m),
        ]);

        map["731-0"] = new AnalyteIntervalTable("10*9/L",
        [
            IntervalStratum.BothSexes(0, 28, 2.0m, 8.5m),
            IntervalStratum.BothSexes(29, 364, 3.0m, 9.5m),
            IntervalStratum.YearsBothSexes(1, 5, 1.5m, 7.0m),
            IntervalStratum.YearsBothSexes(6, 11, 1.5m, 4.5m),
            IntervalStratum.YearsBothSexes(12, 17, 1.2m, 4.2m),
            IntervalStratum.AdultBothSexes(1.0m, 4.0m),
        ]);

        var creatinine = new AnalyteIntervalTable("umol/L",
        [
            IntervalStratum.BothSexes(0, 28, 27m, 77m),
            IntervalStratum.BothSexes(29, 364, 14m, 34m),
            IntervalStratum.YearsBothSexes(1, 2, 15m, 37m),
            IntervalStratum.YearsBothSexes(3, 5, 21m, 43m),
            IntervalStratum.YearsBothSexes(6, 11, 28m, 57m),
            IntervalStratum.YearsBothSexes(12, 14, 40m, 72m),
            IntervalStratum.YearsSex(15, 17, SexAtBirth.Male, 55m, 96m),
            IntervalStratum.YearsSex(15, 17, SexAtBirth.Female, 43m, 74m),
            IntervalStratum.AdultSex(SexAtBirth.Male, 62m, 106m),
            IntervalStratum.AdultSex(SexAtBirth.Female, 44m, 80m),
        ]);
        map["2160-0"] = creatinine;
        map["38483-4"] = creatinine;

        map["2777-1"] = new AnalyteIntervalTable("mmol/L",
        [
            IntervalStratum.BothSexes(0, 364, 1.45m, 2.60m),
            IntervalStratum.YearsBothSexes(1, 11, 1.20m, 1.85m),
            IntervalStratum.YearsBothSexes(12, 17, 0.95m, 1.75m),
            IntervalStratum.AdultBothSexes(0.81m, 1.45m),
        ]);
    }

    private static void AddHematologyAndElectrolytes(Dictionary<string, AnalyteIntervalTable> map)
    {
        map["718-7"] = new AnalyteIntervalTable("g/L",
        [
            IntervalStratum.BothSexes(0, 28, 135m, 200m),
            IntervalStratum.BothSexes(29, 182, 95m, 135m),
            IntervalStratum.BothSexes(183, 729, 105m, 135m),
            IntervalStratum.YearsBothSexes(2, 5, 110m, 140m),
            IntervalStratum.YearsBothSexes(6, 11, 115m, 155m),
            IntervalStratum.YearsSex(12, 17, SexAtBirth.Male, 130m, 165m),
            IntervalStratum.YearsSex(12, 17, SexAtBirth.Female, 120m, 155m),
            IntervalStratum.AdultSex(SexAtBirth.Male, 135m, 175m),
            IntervalStratum.AdultSex(SexAtBirth.Female, 120m, 160m),
        ]);

        map["6690-2"] = new AnalyteIntervalTable("10*9/L",
        [
            IntervalStratum.BothSexes(0, 28, 9.0m, 30.0m),
            IntervalStratum.BothSexes(29, 364, 6.0m, 17.5m),
            IntervalStratum.YearsBothSexes(1, 5, 5.5m, 15.5m),
            IntervalStratum.YearsBothSexes(6, 11, 4.5m, 13.5m),
            IntervalStratum.YearsBothSexes(12, 17, 4.5m, 11.0m),
            IntervalStratum.AdultBothSexes(4.0m, 11.0m),
        ]);

        map["751-8"] = new AnalyteIntervalTable("10*9/L",
        [
            IntervalStratum.BothSexes(0, 28, 1.5m, 12.0m),
            IntervalStratum.BothSexes(29, 364, 1.0m, 8.5m),
            IntervalStratum.YearsBothSexes(1, 11, 1.5m, 8.0m),
            IntervalStratum.YearsBothSexes(12, 17, 1.8m, 8.0m),
            IntervalStratum.AdultBothSexes(1.8m, 7.7m),
        ]);

        map["777-3"] = new AnalyteIntervalTable("10*9/L", [IntervalStratum.BothSexes(0, int.MaxValue, 150m, 450m)]);
        map["2823-3"] = new AnalyteIntervalTable("mmol/L",
        [
            IntervalStratum.BothSexes(0, 364, 3.6m, 5.8m),
            IntervalStratum.YearsBothSexes(1, 17, 3.4m, 5.1m),
            IntervalStratum.AdultBothSexes(3.5m, 5.1m),
        ]);
        map["2951-2"] = new AnalyteIntervalTable("mmol/L", [IntervalStratum.BothSexes(0, int.MaxValue, 135m, 145m)]);
        map["17861-6"] = new AnalyteIntervalTable("mmol/L",
        [
            IntervalStratum.BothSexes(0, PediatricUpperSentinelDays, 2.20m, 2.70m),
            IntervalStratum.AdultBothSexes(2.15m, 2.55m),
        ]);
    }

    private static void AddHepaticAndRenalAnalytes(Dictionary<string, AnalyteIntervalTable> map)
    {
        map["1742-6"] = new AnalyteIntervalTable("U/L",
        [
            IntervalStratum.BothSexes(0, 364, 5m, 45m),
            IntervalStratum.YearsBothSexes(1, 11, 8m, 30m),
            IntervalStratum.YearsSex(12, 17, SexAtBirth.Male, 8m, 35m),
            IntervalStratum.YearsSex(12, 17, SexAtBirth.Female, 7m, 28m),
            IntervalStratum.AdultSex(SexAtBirth.Male, 7m, 45m),
            IntervalStratum.AdultSex(SexAtBirth.Female, 7m, 35m),
        ]);

        map["1920-8"] = new AnalyteIntervalTable("U/L",
        [
            IntervalStratum.BothSexes(0, 364, 20m, 67m),
            IntervalStratum.YearsBothSexes(1, 11, 15m, 46m),
            IntervalStratum.YearsBothSexes(12, 17, 12m, 38m),
            IntervalStratum.AdultSex(SexAtBirth.Male, 10m, 40m),
            IntervalStratum.AdultSex(SexAtBirth.Female, 9m, 32m),
        ]);

        map["2324-2"] = new AnalyteIntervalTable("U/L",
        [
            IntervalStratum.BothSexes(0, 182, 12m, 132m),
            IntervalStratum.BothSexes(183, PediatricUpperSentinelDays, 5m, 27m),
            IntervalStratum.AdultSex(SexAtBirth.Male, 10m, 60m),
            IntervalStratum.AdultSex(SexAtBirth.Female, 7m, 40m),
        ]);

        map["1975-2"] = new AnalyteIntervalTable("umol/L",
        [
            IntervalStratum.BothSexes(0, 7, 0m, 205m),
            IntervalStratum.BothSexes(8, 28, 0m, 171m),
            IntervalStratum.BothSexes(29, int.MaxValue, 2m, 21m),
        ]);
        map["1971-1"] = new AnalyteIntervalTable("umol/L", [IntervalStratum.BothSexes(29, int.MaxValue, 1m, 16m)]);
        map["3094-0"] = new AnalyteIntervalTable("mmol/L",
        [
            IntervalStratum.BothSexes(0, PediatricUpperSentinelDays, 1.8m, 6.4m),
            IntervalStratum.AdultBothSexes(2.5m, 7.1m),
        ]);
        map["3084-1"] = new AnalyteIntervalTable("umol/L",
        [
            IntervalStratum.YearsBothSexes(0, 11, 120m, 320m),
            IntervalStratum.YearsSex(12, 17, SexAtBirth.Male, 160m, 430m),
            IntervalStratum.YearsSex(12, 17, SexAtBirth.Female, 140m, 360m),
            IntervalStratum.AdultSex(SexAtBirth.Male, 208m, 428m),
            IntervalStratum.AdultSex(SexAtBirth.Female, 155m, 357m),
        ]);
        map["1751-7"] = new AnalyteIntervalTable("g/L",
        [
            IntervalStratum.BothSexes(0, 364, 28m, 46m),
            IntervalStratum.YearsBothSexes(1, 17, 35m, 50m),
            IntervalStratum.AdultBothSexes(35m, 52m),
        ]);
        map["2885-2"] = new AnalyteIntervalTable("g/L",
        [
            IntervalStratum.BothSexes(0, 364, 46m, 74m),
            IntervalStratum.YearsBothSexes(1, 17, 60m, 80m),
            IntervalStratum.AdultBothSexes(64m, 83m),
        ]);
    }

    private static void AddLipidsAndGlycemicAnalytes(Dictionary<string, AnalyteIntervalTable> map)
    {
        var glucose = new AnalyteIntervalTable("mmol/L",
        [
            IntervalStratum.BothSexes(0, 28, 2.6m, 5.5m),
            IntervalStratum.BothSexes(29, int.MaxValue, 3.9m, 5.5m),
        ]);
        map["1558-6"] = glucose;
        map["2345-7"] = glucose;
        map["20436-2"] = glucose;

        var hba1c = new AnalyteIntervalTable("mmol/mol", [IntervalStratum.BothSexes(0, int.MaxValue, 20m, 38m)]);
        map["4548-4"] = hba1c;
        map["59261-8"] = hba1c;

        map["2093-3"] = new AnalyteIntervalTable("mmol/L", [IntervalStratum.BothSexes(0, PediatricUpperSentinelDays, 0m, 4.40m), IntervalStratum.AdultBothSexes(0m, 5.17m)]);
        map["13457-7"] = new AnalyteIntervalTable("mmol/L", [IntervalStratum.BothSexes(0, PediatricUpperSentinelDays, 0m, 2.85m), IntervalStratum.AdultBothSexes(0m, 2.59m)]);
        map["2085-9"] = new AnalyteIntervalTable("mmol/L",
        [
            IntervalStratum.BothSexes(0, PediatricUpperSentinelDays, 1.17m, null),
            IntervalStratum.AdultSex(SexAtBirth.Male, 1.03m, null),
            IntervalStratum.AdultSex(SexAtBirth.Female, 1.29m, null),
        ]);
        map["43396-1"] = new AnalyteIntervalTable("mmol/L", [IntervalStratum.BothSexes(0, PediatricUpperSentinelDays, 0m, 3.10m), IntervalStratum.AdultBothSexes(0m, 3.37m)]);
        map["2571-8"] = new AnalyteIntervalTable("mmol/L",
        [
            IntervalStratum.YearsBothSexes(0, 9, 0m, 0.85m),
            IntervalStratum.YearsBothSexes(10, 17, 0m, 1.02m),
            IntervalStratum.AdultBothSexes(0m, 1.70m),
        ]);
    }

    private static void AddEndocrineAndCardiacAnalytes(Dictionary<string, AnalyteIntervalTable> map)
    {
        map["1989-3"] = new AnalyteIntervalTable("nmol/L", [IntervalStratum.BothSexes(0, int.MaxValue, 75m, 250m)]);
        map["3016-3"] = new AnalyteIntervalTable("mIU/L",
        [
            IntervalStratum.BothSexes(0, 28, 0.70m, 15.20m),
            IntervalStratum.BothSexes(29, 364, 0.70m, 8.35m),
            IntervalStratum.YearsBothSexes(1, 17, 0.60m, 4.84m),
            IntervalStratum.AdultBothSexes(0.40m, 4.50m),
        ]);
        map["2276-4"] = new AnalyteIntervalTable("ug/L",
        [
            IntervalStratum.BothSexes(0, 364, 25m, 300m),
            IntervalStratum.YearsBothSexes(1, 17, 15m, 140m),
            IntervalStratum.AdultSex(SexAtBirth.Male, 30m, 400m),
            IntervalStratum.AdultSex(SexAtBirth.Female, 15m, 150m),
        ]);

        var troponin = new AnalyteIntervalTable("ng/L",
        [
            IntervalStratum.BothSexes(0, PediatricUpperSentinelDays, 0m, 14m),
            IntervalStratum.AdultSex(SexAtBirth.Male, 0m, 20m),
            IntervalStratum.AdultSex(SexAtBirth.Female, 0m, 14m),
        ]);
        map["10839-9"] = troponin;
        map["49563-0"] = troponin;
        map["6598-7"] = troponin;
        map["67151-1"] = troponin;
    }

    private sealed record AnalyteIntervalTable(string CanonicalUnit, IReadOnlyList<IntervalStratum> Strata)
    {
        public IntervalStratum? Match(ExactClinicalAge age, SexAtBirth sex)
        {
            foreach (IntervalStratum stratum in Strata)
            {
                if (stratum.Matches(age, sex))
                {
                    return stratum;
                }
            }

            return null;
        }
    }

    private readonly record struct IntervalStratum(
        int? MinYears,
        int? MaxYears,
        int MinDays,
        int MaxDays,
        SexAtBirth? Sex,
        decimal? Low,
        decimal? High)
    {
        public static IntervalStratum BothSexes(int minDays, int maxDays, decimal? low, decimal? high) =>
            new(null, null, minDays, maxDays, null, low, high);

        public static IntervalStratum YearsBothSexes(int minYears, int maxYears, decimal? low, decimal? high) =>
            new(minYears, maxYears, 0, int.MaxValue, null, low, high);

        public static IntervalStratum YearsSex(int minYears, int maxYears, SexAtBirth sex, decimal? low, decimal? high) =>
            new(minYears, maxYears, 0, int.MaxValue, sex, low, high);

        public static IntervalStratum AdultBothSexes(decimal? low, decimal? high) =>
            new(18, int.MaxValue, 0, int.MaxValue, null, low, high);

        public static IntervalStratum AdultSex(SexAtBirth sex, decimal? low, decimal? high) =>
            new(18, int.MaxValue, 0, int.MaxValue, sex, low, high);

        public bool Matches(ExactClinicalAge age, SexAtBirth sex)
        {
            if (Sex.HasValue && Sex.Value != sex)
            {
                return false;
            }

            if (MinYears.HasValue && MaxYears.HasValue)
            {
                return age.Years >= MinYears.Value && age.Years <= MaxYears.Value;
            }

            if (MaxDays == PediatricUpperSentinelDays && !age.IsPediatric)
            {
                return false;
            }

            return age.TotalDays >= MinDays && age.TotalDays <= MaxDays;
        }
    }
}
