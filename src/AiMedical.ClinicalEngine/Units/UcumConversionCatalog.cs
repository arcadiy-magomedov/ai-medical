using System.Collections.Frozen;

namespace AiMedical.ClinicalEngine.Units;

internal static class UcumConversionCatalog
{
    public const string TietzCitation =
        "Rifai N, Horvath AR, Wittwer CT, eds. Tietz Textbook of Laboratory Medicine, 7th ed. (IUPAC/IFCC Molecular Weight & SI Conversion Factors); AMA Manual of Style, 11th ed.";

    public const string NgspIfccCitation =
        "Hoelzel W, Weykamp C, Jeppsson JO, et al. IFCC reference system for measurement of hemoglobin A1c in human blood and the national standardization schemes (NGSP = 0.09148 * IFCC + 2.152). Clin Chem. 2004;50(1):166-174.";

    public const string CatalyticActivityCitation =
        "IFCC/IUPAC Compendium of Terminology and Nomenclature of Properties in Clinical Laboratory Sciences (1 ukat/L = 60 U/L exact).";

    public static readonly FrozenDictionary<string, AnalyteConversionSpec> SpecsByLoinc = BuildAnalyteSpecs();
    public static readonly FrozenDictionary<string, string> UnitSynonyms = BuildUnitSynonyms();

    private static FrozenDictionary<string, AnalyteConversionSpec> BuildAnalyteSpecs()
    {
        var specs = new Dictionary<string, AnalyteConversionSpec>(StringComparer.Ordinal);
        AddPrimaryMetabolicAndRenalSpecs(specs);
        AddHepaticProteinAndAdditionalSpecs(specs);
        return specs.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static void AddPrimaryMetabolicAndRenalSpecs(Dictionary<string, AnalyteConversionSpec> specs)
    {
        AddLinearPair(specs, ["2345-7", "1558-6", "20436-2", "2339-0", "41653-7"], "Glucose", "mmol/L", "mg/dL", 18.0182m, TietzCitation);

        var hba1cTransforms = new Dictionary<string, UnitTransform>(StringComparer.Ordinal)
        {
            ["mmol/mol"] = new UnitTransform(SlopeToCanonical: 1m, InterceptToCanonical: 0m),
            ["%"] = new UnitTransform(SlopeToCanonical: 1m / 0.09148m, InterceptToCanonical: -2.152m / 0.09148m),
        };
        var hba1cSpec = new AnalyteConversionSpec("Hemoglobin A1c", "mmol/mol", NgspIfccCitation, hba1cTransforms.ToFrozenDictionary(StringComparer.Ordinal));
        specs["4548-4"] = hba1cSpec;
        specs["59261-8"] = hba1cSpec;
        specs["17856-6"] = hba1cSpec;

        AddLinearPair(specs, ["2160-0", "38483-4"], "Creatinine", "umol/L", "mg/dL", 1m / 88.42m, TietzCitation);
        AddLinearPair(specs, ["1975-2", "1971-1", "1968-7"], "Bilirubin", "umol/L", "mg/dL", 1m / 17.104m, TietzCitation);
        AddLinearPair(specs, ["2093-3", "13457-7", "18262-6", "2089-1", "2085-9", "43396-1"], "Cholesterol", "mmol/L", "mg/dL", 38.67m, TietzCitation);
        AddLinearPair(specs, ["2571-8", "12951-0"], "Triglycerides", "mmol/L", "mg/dL", 88.57m, TietzCitation);
        AddLinearPair(specs, ["3094-0", "22664-7"], "Urea Nitrogen (BUN)", "mmol/L", "mg/dL", 2.80134m, TietzCitation);
        AddLinearPair(specs, ["3091-6"], "Urea", "mmol/L", "mg/dL", 6.0056m, TietzCitation);
        AddLinearPair(specs, ["3084-1"], "Uric Acid", "umol/L", "mg/dL", 1m / 59.48m, TietzCitation);
    }

    private static void AddHepaticProteinAndAdditionalSpecs(Dictionary<string, AnalyteConversionSpec> specs)
    {
        AddLinearPair(specs, ["1742-6", "1743-4", "1920-8", "30239-8", "2324-2", "6768-6", "2157-6"], "Catalytic Enzyme Activity", "U/L", "ukat/L", 1m / 60m, CatalyticActivityCitation);
        AddLinearPair(specs, ["718-7"], "Hemoglobin", "g/L", "g/dL", 0.1m, TietzCitation);
        AddLinearPair(specs, ["1751-7"], "Albumin", "g/L", "g/dL", 0.1m, TietzCitation);
        AddLinearPair(specs, ["2885-2"], "Total Protein", "g/L", "g/dL", 0.1m, TietzCitation);
        AddLinearPair(specs, ["1989-3", "62292-8"], "25-Hydroxyvitamin D", "nmol/L", "ng/mL", 1m / 2.496m, TietzCitation);

        var insulinTransforms = new Dictionary<string, UnitTransform>(StringComparer.Ordinal)
        {
            ["uIU/mL"] = new UnitTransform(1m, 0m),
            ["mIU/L"] = new UnitTransform(1m, 0m),
            ["pmol/L"] = new UnitTransform(1m / 6.00m, 0m),
        };
        specs["20448-7"] = new AnalyteConversionSpec("Insulin", "uIU/mL", TietzCitation, insulinTransforms.ToFrozenDictionary(StringComparer.Ordinal));

        AddLinearPair(specs, ["2777-1"], "Inorganic Phosphate", "mmol/L", "mg/dL", 3.097m, TietzCitation);
        AddLinearPair(specs, ["17861-6"], "Calcium", "mmol/L", "mg/dL", 4.008m, TietzCitation);
        AddLinearPair(specs, ["2498-4"], "Serum Iron", "umol/L", "ug/dL", 5.585m, TietzCitation);
        AddLinearPair(specs, ["1988-5", "30522-7"], "C-Reactive Protein", "mg/L", "mg/dL", 0.1m, TietzCitation);
        AddLinearPair(specs, ["2823-3", "6298-4", "2951-2", "2947-0", "2075-0"], "Monovalent Electrolyte", "mmol/L", "mEq/L", 1m, TietzCitation);
        AddLinearPair(specs, ["6690-2", "777-3", "751-8", "731-0"], "Cellular Blood Count", "10*9/L", "10*3/uL", 1m, TietzCitation);
        AddLinearPair(specs, ["2276-4"], "Ferritin", "ug/L", "ng/mL", 1m, TietzCitation);
        AddLinearPair(specs, ["3016-3"], "Thyrotropin (TSH)", "mIU/L", "uIU/mL", 1m, TietzCitation);

        var troponinTransforms = new Dictionary<string, UnitTransform>(StringComparer.Ordinal)
        {
            ["ng/L"] = new UnitTransform(1m, 0m),
            ["pg/mL"] = new UnitTransform(1m, 0m),
            ["ug/L"] = new UnitTransform(1000m, 0m),
            ["ng/mL"] = new UnitTransform(1000m, 0m),
        };
        var troponinSpec = new AnalyteConversionSpec("Cardiac Troponin", "ng/L", TietzCitation, troponinTransforms.ToFrozenDictionary(StringComparer.Ordinal));
        specs["10839-9"] = troponinSpec;
        specs["49563-0"] = troponinSpec;
        specs["6598-7"] = troponinSpec;
        specs["67151-1"] = troponinSpec;
    }

    private static void AddLinearPair(
        Dictionary<string, AnalyteConversionSpec> target,
        ReadOnlySpan<string> loincCodes,
        string analyteName,
        string canonicalUnit,
        string alternateUnit,
        decimal canonicalToAlternateFactor,
        string citation)
    {
        var transforms = new Dictionary<string, UnitTransform>(StringComparer.Ordinal)
        {
            [canonicalUnit] = new UnitTransform(SlopeToCanonical: 1m, InterceptToCanonical: 0m),
            [alternateUnit] = new UnitTransform(SlopeToCanonical: 1m / canonicalToAlternateFactor, InterceptToCanonical: 0m),
        };

        var spec = new AnalyteConversionSpec(analyteName, canonicalUnit, citation, transforms.ToFrozenDictionary(StringComparer.Ordinal));
        foreach (string code in loincCodes)
        {
            target[code] = spec;
        }
    }

    private static FrozenDictionary<string, string> BuildUnitSynonyms()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        AddMolarAndMassSynonyms(map);
        AddActivityRatioAndCountSynonyms(map);
        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static void AddMolarAndMassSynonyms(Dictionary<string, string> map)
    {
        RegisterAliases(map, "mmol/L", ["mmol/L", "MMOL/L", "mmol/l", "ммоль/л", "ММОЛЬ/Л"]);
        RegisterAliases(map, "umol/L", ["umol/L", "UMOL/L", "umol/l", "мкмоль/л", "МКМОЛЬ/Л"]);
        RegisterAliases(map, "nmol/L", ["nmol/L", "NMOL/L", "nmol/l", "нмоль/л", "НМОЛЬ/Л"]);
        RegisterAliases(map, "pmol/L", ["pmol/L", "PMOL/L", "pmol/l", "пмоль/л", "ПМОЛЬ/Л"]);
        RegisterAliases(map, "mg/dL", ["mg/dL", "MG/DL", "mg/dl", "мг/дл", "МГ/ДЛ"]);
        RegisterAliases(map, "mg/L", ["mg/L", "MG/L", "mg/l", "мг/л", "МГ/Л"]);
        RegisterAliases(map, "g/L", ["g/L", "G/L", "g/l", "г/л", "Г/Л"]);
        RegisterAliases(map, "g/dL", ["g/dL", "G/DL", "g/dl", "г/дл", "Г/ДЛ"]);
        RegisterAliases(map, "ug/L", ["ug/L", "UG/L", "ug/l", "мкг/л", "МКГ/Л"]);
        RegisterAliases(map, "ug/dL", ["ug/dL", "UG/DL", "ug/dl", "мкг/дл", "МКГ/ДЛ"]);
        RegisterAliases(map, "ng/mL", ["ng/mL", "NG/ML", "ng/ml", "нг/мл", "НГ/МЛ"]);
        RegisterAliases(map, "ng/L", ["ng/L", "NG/L", "ng/l", "нг/л", "НГ/Л"]);
        RegisterAliases(map, "pg/mL", ["pg/mL", "PG/ML", "pg/ml", "пг/мл", "ПГ/МЛ"]);
    }

    private static void AddActivityRatioAndCountSynonyms(Dictionary<string, string> map)
    {
        RegisterAliases(map, "ukat/L", ["ukat/L", "UKAT/L", "ukat/l", "мккат/л", "МККАТ/Л"]);
        RegisterAliases(map, "U/L", ["U/L", "u/l", "IU/L", "Ед/л", "ЕД/Л"]);
        RegisterAliases(map, "mmol/mol", ["mmol/mol", "MMOL/MOL", "ммоль/моль", "ММОЛЬ/МОЛЬ"]);
        RegisterAliases(map, "%", ["%"]);
        RegisterAliases(map, "uIU/mL", ["uIU/mL", "UIU/ML", "uU/mL", "UU/ML", "мкМЕ/мл", "МКМЕ/МЛ"]);
        RegisterAliases(map, "mIU/L", ["mIU/L", "MIU/L", "mU/L", "мМЕ/л", "ММЕ/Л"]);
        RegisterAliases(map, "mEq/L", ["mEq/L", "MEQ/L", "meq/l"]);
        RegisterAliases(map, "10*9/L", ["10*9/L", "10^9/L", "10^9/Л", "X10^9/L", "10E9/L"]);
        RegisterAliases(map, "10*3/uL", ["10*3/uL", "10*3/UL", "10^3/UL", "K/UL"]);
    }

    private static void RegisterAliases(Dictionary<string, string> map, string canonical, ReadOnlySpan<string> aliases)
    {
        foreach (string alias in aliases)
        {
            map[alias] = canonical;
        }
    }

    internal sealed record AnalyteConversionSpec(
        string AnalyteName,
        string CanonicalUcumUnit,
        string Citation,
        FrozenDictionary<string, UnitTransform> Transforms)
    {
        public bool TryResolveUnitFactor(string normalizedUnit, out UnitTransform transform) =>
            Transforms.TryGetValue(normalizedUnit, out transform);
    }

    internal readonly record struct UnitTransform(
        decimal SlopeToCanonical,
        decimal InterceptToCanonical)
    {
        public decimal ToCanonical(decimal sourceValue) =>
            (sourceValue * SlopeToCanonical) + InterceptToCanonical;

        public decimal FromCanonical(decimal canonicalValue) =>
            (canonicalValue - InterceptToCanonical) / SlopeToCanonical;
    }
}
