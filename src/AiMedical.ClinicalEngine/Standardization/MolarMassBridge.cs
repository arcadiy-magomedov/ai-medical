using System.Collections.Frozen;
using AiMedical.ClinicalEngine.Terminology;

namespace AiMedical.ClinicalEngine.Standardization;

/// <summary>
/// Repairs printed multilingual/OCR laboratory units into canonical <c>UCUM 2.2</c> tokens and performs exact
/// <see cref="decimal"/> dimensional and molar-mass conversions (<c>SPEC-09</c> Steps 3, 6 &amp; 7).
/// </summary>
public static class MolarMassBridge
{
    private enum UnitDimension
    {
        Unknown = 0,
        SubstanceConcentration, // mol/L family -> base mol/L
        MassConcentration,      // g/L family -> base g/L
        NumberConcentration,    // 10*9/L family -> base /L
        CatalyticConcentration, // U/L, ukat/L
        ArbitraryConcentration, // [IU]/L, m[IU]/L -> base [IU]/L
        FractionOrPercent,      // %, 1
        PressureMmHg,           // mm[Hg]
        MassBody,               // kg, g, [lb_av]
        LengthBody,             // cm, m
        TemperatureCelsius,     // Cel
        VolumeCorpuscular,      // fL
        MassCorpuscular,        // pg
        RatePerMin,             // /min
        MassPer24Hours,         // mg/(24.h), g/(24.h)
    }

    private readonly record struct UnitSpec(string CanonicalUcum, UnitDimension Dimension, decimal FactorToBase, string DefaultSiDisplayUcum);

    private static readonly FrozenDictionary<string, string> _unitSpellingRepairs = BuildUnitSpellingRepairs();
    private static readonly FrozenDictionary<string, UnitSpec> _unitSpecs = BuildUnitSpecs();

    /// <summary>
    /// Repairs OCR typos and Russian/Czech/English laboratory unit spellings into canonical UCUM 2.2 strings.
    /// Returns <c>""</c> when the input is blank or unrecognized.
    /// </summary>
    /// <param name="rawUnit">Printed unit string.</param>
    /// <returns>Canonical UCUM unit, or <c>""</c> if unrecognized.</returns>
    public static string NormalizeToUcum(string? rawUnit)
    {
        if (string.IsNullOrWhiteSpace(rawUnit))
        {
            return string.Empty;
        }

        string trimmed = rawUnit.Trim();
        if (_unitSpecs.ContainsKey(trimmed))
        {
            return trimmed;
        }

        string folded = NameKeyFolder.ToLowerInvariantFast(trimmed).Replace(" ", string.Empty, StringComparison.Ordinal);
        if (_unitSpellingRepairs.TryGetValue(folded, out string? repaired))
        {
            return repaired;
        }

        if (TerminologyBundle.Default.DoseFormAliases.TryGetValue(folded, out string? doseForm))
        {
            return doseForm;
        }

        return string.Empty;
    }

    /// <summary>
    /// Returns the LOINC PROPERTY family (<c>"SCnc"</c>, <c>"MCnc"</c>, <c>"NCnc"</c>, <c>"CCnc"</c>, <c>"ACnc"</c>, <c>"NFr"</c>, <c>"MRat"</c>)
    /// implied by a normalized UCUM unit, or <c>""</c>.
    /// </summary>
    /// <param name="ucumUnit">Normalized UCUM unit.</param>
    /// <returns>Corresponding LOINC PROPERTY family token.</returns>
    public static string GetImpliedLoincProperty(string ucumUnit)
    {
        if (!_unitSpecs.TryGetValue(ucumUnit, out UnitSpec spec))
        {
            return string.Empty;
        }

        return spec.Dimension switch
        {
            UnitDimension.SubstanceConcentration => "SCnc",
            UnitDimension.MassConcentration => "MCnc",
            UnitDimension.NumberConcentration => "NCnc",
            UnitDimension.CatalyticConcentration => "CCnc",
            UnitDimension.ArbitraryConcentration => "ACnc",
            UnitDimension.FractionOrPercent => "NFr",
            UnitDimension.MassPer24Hours => "MRat",
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="ucumUnit"/> is a 24-hour urine rate unit (which conflicts with serum/blood codes; <c>SPEC-09</c>).
    /// </summary>
    /// <param name="ucumUnit">Normalized UCUM unit.</param>
    /// <returns><see langword="true"/> for 24-hour mass excretion units.</returns>
    public static bool Is24HourExcretionUnit(string ucumUnit) =>
        _unitSpecs.TryGetValue(ucumUnit, out UnitSpec spec) && spec.Dimension == UnitDimension.MassPer24Hours;

    /// <summary>
    /// Converts a numeric reading (and optional reference bounds) into the canonical SI unit of its series,
    /// bridging mass and molar concentration via <see cref="TerminologyBundle"/> when supported (<c>SPEC-09</c> Step 7).
    /// </summary>
    /// <param name="value">Numeric reading value.</param>
    /// <param name="fromUcum">Normalized source UCUM unit.</param>
    /// <param name="loincAxis">Optional resolved LOINC axis entry.</param>
    /// <param name="refLow">Optional printed lower reference bound.</param>
    /// <param name="refHigh">Optional printed upper reference bound.</param>
    /// <param name="bundle">Terminology bundle.</param>
    /// <returns>Converted canonical value, target UCUM unit, and converted reference bounds.</returns>
    public static (decimal CanonicalValue, string CanonicalUcum, decimal? CanonicalRefLow, decimal? CanonicalRefHigh) ConvertToCanonicalSeriesUnit(
        decimal value,
        string fromUcum,
        LoincAxisEntry? loincAxis,
        decimal? refLow,
        decimal? refHigh,
        TerminologyBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (!_unitSpecs.TryGetValue(fromUcum, out UnitSpec srcSpec))
        {
            return (value, fromUcum, refLow, refHigh);
        }

        string targetUcum = DetermineCanonicalSeriesUnit(fromUcum, srcSpec, loincAxis, bundle);
        if (string.Equals(fromUcum, targetUcum, StringComparison.Ordinal) || !_unitSpecs.TryGetValue(targetUcum, out UnitSpec dstSpec))
        {
            return (value, fromUcum, refLow, refHigh);
        }

        if (srcSpec.Dimension == dstSpec.Dimension)
        {
            // Keep enzyme U/L vs ukat/L separate unless exact 1 U = 16.6667 nkat catalytic factor applies
            decimal ratio = srcSpec.FactorToBase / dstSpec.FactorToBase;
            return ApplyLinearFactor(value, refLow, refHigh, ratio, targetUcum);
        }

        if (loincAxis is { } axis && TryResolveMolarMass(axis, bundle, out decimal gPerMol) && gPerMol > 0m)
        {
            if (srcSpec.Dimension == UnitDimension.MassConcentration && dstSpec.Dimension == UnitDimension.SubstanceConcentration)
            {
                // value * srcFactor (g/L) / gPerMol (g/mol) = mol/L -> / dstFactor
                decimal factor = (srcSpec.FactorToBase / gPerMol) / dstSpec.FactorToBase;
                return ApplyLinearFactor(value, refLow, refHigh, factor, targetUcum);
            }

            if (srcSpec.Dimension == UnitDimension.SubstanceConcentration && dstSpec.Dimension == UnitDimension.MassConcentration)
            {
                decimal factor = (srcSpec.FactorToBase * gPerMol) / dstSpec.FactorToBase;
                return ApplyLinearFactor(value, refLow, refHigh, factor, targetUcum);
            }
        }

        return (value, fromUcum, refLow, refHigh);
    }

    private static string DetermineCanonicalSeriesUnit(
        string fromUcum,
        UnitSpec srcSpec,
        LoincAxisEntry? loincAxis,
        TerminologyBundle bundle)
    {
        if (loincAxis is { } axis)
        {
            if (bundle.TryGetBiologicalVariation(axis.AxisAnalyte, out BiologicalVariationEntry bio)
                && _unitSpecs.ContainsKey(bio.PopulationUnitUcum))
            {
                return bio.PopulationUnitUcum;
            }

            if (TryResolveMolarEntry(axis, bundle, out MolarAnalyteEntry molar)
                && molar.CanConvert
                && molar.GramsPerMole is > 0m
                && molar.SiPrefersSubstance
                && srcSpec.Dimension == UnitDimension.MassConcentration)
            {
                return ChooseSubstanceTargetForMass(fromUcum, molar.GramsPerMole.Value);
            }
        }

        return srcSpec.DefaultSiDisplayUcum;
    }

    private static string ChooseSubstanceTargetForMass(string massUcum, decimal gPerMol)
    {
        if (massUcum is "ug/dL" or "ug/L" || gPerMol > 500m)
        {
            return "umol/L";
        }

        return "mmol/L";
    }

    private static bool TryResolveMolarMass(LoincAxisEntry axis, TerminologyBundle bundle, out decimal gPerMol)
    {
        if (TryResolveMolarEntry(axis, bundle, out MolarAnalyteEntry entry) && entry.CanConvert && entry.GramsPerMole is decimal m)
        {
            gPerMol = m;
            return true;
        }

        gPerMol = 0m;
        return false;
    }

    private static bool TryResolveMolarEntry(LoincAxisEntry axis, TerminologyBundle bundle, out MolarAnalyteEntry entry)
    {
        if (bundle.LoincToMolarHead.TryGetValue(axis.Code, out string? head) && bundle.MolarAnalytes.TryGetValue(head, out entry))
        {
            return true;
        }

        return bundle.MolarAnalytes.TryGetValue(axis.AxisAnalyte, out entry);
    }

    private static (decimal Value, string Unit, decimal? Low, decimal? High) ApplyLinearFactor(
        decimal value,
        decimal? low,
        decimal? high,
        decimal factor,
        string targetUcum) =>
        (
            Math.Round(value * factor, 4, MidpointRounding.AwayFromZero),
            targetUcum,
            low.HasValue ? Math.Round(low.Value * factor, 4, MidpointRounding.AwayFromZero) : null,
            high.HasValue ? Math.Round(high.Value * factor, 4, MidpointRounding.AwayFromZero) : null);

    private static FrozenDictionary<string, UnitSpec> BuildUnitSpecs() =>
        new Dictionary<string, UnitSpec>(StringComparer.Ordinal)
        {
            ["mol/L"] = new("mol/L", UnitDimension.SubstanceConcentration, 1m, "mol/L"),
            ["mmol/L"] = new("mmol/L", UnitDimension.SubstanceConcentration, 0.001m, "mmol/L"),
            ["umol/L"] = new("umol/L", UnitDimension.SubstanceConcentration, 0.000001m, "umol/L"),
            ["nmol/L"] = new("nmol/L", UnitDimension.SubstanceConcentration, 0.000000001m, "nmol/L"),
            ["pmol/L"] = new("pmol/L", UnitDimension.SubstanceConcentration, 0.000000000001m, "pmol/L"),
            ["g/L"] = new("g/L", UnitDimension.MassConcentration, 1m, "g/L"),
            ["g/dL"] = new("g/dL", UnitDimension.MassConcentration, 10m, "g/L"),
            ["mg/L"] = new("mg/L", UnitDimension.MassConcentration, 0.001m, "mg/L"),
            ["mg/dL"] = new("mg/dL", UnitDimension.MassConcentration, 0.01m, "mg/dL"),
            ["ug/dL"] = new("ug/dL", UnitDimension.MassConcentration, 0.00001m, "ug/L"),
            ["ug/L"] = new("ug/L", UnitDimension.MassConcentration, 0.000001m, "ug/L"),
            ["ng/mL"] = new("ng/mL", UnitDimension.MassConcentration, 0.000001m, "ug/L"),
            ["ng/L"] = new("ng/L", UnitDimension.MassConcentration, 0.000000001m, "ng/L"),
            ["pg/mL"] = new("pg/mL", UnitDimension.MassConcentration, 0.000000001m, "ng/L"),
            ["10*9/L"] = new("10*9/L", UnitDimension.NumberConcentration, 1_000_000_000m, "10*9/L"),
            ["10*12/L"] = new("10*12/L", UnitDimension.NumberConcentration, 1_000_000_000_000m, "10*12/L"),
            ["10*3/uL"] = new("10*3/uL", UnitDimension.NumberConcentration, 1_000_000_000m, "10*9/L"),
            ["10*6/uL"] = new("10*6/uL", UnitDimension.NumberConcentration, 1_000_000_000_000m, "10*12/L"),
            ["U/L"] = new("U/L", UnitDimension.CatalyticConcentration, 1m, "U/L"),
            ["ukat/L"] = new("ukat/L", UnitDimension.CatalyticConcentration, 60m, "U/L"),
            ["[IU]/L"] = new("[IU]/L", UnitDimension.ArbitraryConcentration, 1m, "[IU]/L"),
            ["m[IU]/L"] = new("m[IU]/L", UnitDimension.ArbitraryConcentration, 0.001m, "m[IU]/L"),
            ["u[IU]/mL"] = new("u[IU]/mL", UnitDimension.ArbitraryConcentration, 0.001m, "m[IU]/L"),
            ["%"] = new("%", UnitDimension.FractionOrPercent, 0.01m, "%"),
            ["1"] = new("1", UnitDimension.FractionOrPercent, 1m, "1"),
            ["mm[Hg]"] = new("mm[Hg]", UnitDimension.PressureMmHg, 1m, "mm[Hg]"),
            ["kg"] = new("kg", UnitDimension.MassBody, 1m, "kg"),
            ["g"] = new("g", UnitDimension.MassBody, 0.001m, "kg"),
            ["[lb_av]"] = new("[lb_av]", UnitDimension.MassBody, 0.45359237m, "kg"),
            ["cm"] = new("cm", UnitDimension.LengthBody, 0.01m, "cm"),
            ["m"] = new("m", UnitDimension.LengthBody, 1m, "cm"),
            ["Cel"] = new("Cel", UnitDimension.TemperatureCelsius, 1m, "Cel"),
            ["fL"] = new("fL", UnitDimension.VolumeCorpuscular, 1m, "fL"),
            ["pg"] = new("pg", UnitDimension.MassCorpuscular, 1m, "pg"),
            ["/min"] = new("/min", UnitDimension.RatePerMin, 1m, "/min"),
            ["mg/(24.h)"] = new("mg/(24.h)", UnitDimension.MassPer24Hours, 0.001m, "mg/(24.h)"),
            ["g/(24.h)"] = new("g/(24.h)", UnitDimension.MassPer24Hours, 1m, "g/(24.h)"),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static FrozenDictionary<string, string> BuildUnitSpellingRepairs()
    {
        Dictionary<string, string> map = new(96, StringComparer.Ordinal);
        AddConcentrationSpellingRepairs(map);
        AddCountAndEnzymeSpellingRepairs(map);
        AddClinicalVitalSpellingRepairs(map);
        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static void AddConcentrationSpellingRepairs(Dictionary<string, string> map)
    {
        map["mmol/l"] = "mmol/L";
        map["mmol/1"] = "mmol/L";
        map["ммоль/л"] = "mmol/L";
        map["umol/l"] = "umol/L";
        map["μmol/l"] = "umol/L";
        map["µmol/l"] = "umol/L";
        map["мкмоль/л"] = "umol/L";
        map["nmol/l"] = "nmol/L";
        map["нмоль/л"] = "nmol/L";
        map["pmol/l"] = "pmol/L";
        map["пмоль/л"] = "pmol/L";
        map["g/l"] = "g/L";
        map["г/л"] = "g/L";
        map["g/dl"] = "g/dL";
        map["г/дл"] = "g/dL";
        map["mg/l"] = "mg/L";
        map["мг/л"] = "mg/L";
        map["mg/dl"] = "mg/dL";
        map["мг/дл"] = "mg/dL";
        map["мг%"] = "mg/dL";
        map["ug/dl"] = "ug/dL";
        map["μg/dl"] = "ug/dL";
        map["µg/dl"] = "ug/dL";
        map["мкг/дл"] = "ug/dL";
        map["ug/l"] = "ug/L";
        map["μg/l"] = "ug/L";
        map["µg/l"] = "ug/L";
        map["мкг/л"] = "ug/L";
        map["ng/ml"] = "ng/mL";
        map["нг/мл"] = "ng/mL";
        map["ng/l"] = "ng/L";
        map["нг/л"] = "ng/L";
        map["pg/ml"] = "pg/mL";
        map["пг/мл"] = "pg/mL";
    }

    private static void AddCountAndEnzymeSpellingRepairs(Dictionary<string, string> map)
    {
        map["10^9/l"] = "10*9/L";
        map["x10^9/l"] = "10*9/L";
        map["10*9/l"] = "10*9/L";
        map["10^9/л"] = "10*9/L";
        map["тыс/мкл"] = "10*3/uL";
        map["thousand/ul"] = "10*3/uL";
        map["k/ul"] = "10*3/uL";
        map["10^12/l"] = "10*12/L";
        map["x10^12/l"] = "10*12/L";
        map["10*12/l"] = "10*12/L";
        map["10^12/л"] = "10*12/L";
        map["млн/мкл"] = "10*6/uL";
        map["u/l"] = "U/L";
        map["ед/л"] = "U/L";
        map["ukat/l"] = "ukat/L";
        map["μkat/l"] = "ukat/L";
        map["µkat/l"] = "ukat/L";
        map["мккат/л"] = "ukat/L";
        map["miu/l"] = "m[IU]/L";
        map["mlu/l"] = "m[IU]/L";
        map["mlu/ml"] = "u[IU]/mL";
        map["uiu/ml"] = "u[IU]/mL";
        map["μiu/ml"] = "u[IU]/mL";
        map["µiu/ml"] = "u[IU]/mL";
        map["мме/л"] = "m[IU]/L";
        map["мкме/мл"] = "u[IU]/mL";
        map["iu/l"] = "[IU]/L";
        map["ме/л"] = "[IU]/L";
    }

    private static void AddClinicalVitalSpellingRepairs(Dictionary<string, string> map)
    {
        map["%"] = "%";
        map["mmhg"] = "mm[Hg]";
        map["ммрт.ст."] = "mm[Hg]";
        map["ммртст"] = "mm[Hg]";
        map["kg"] = "kg";
        map["кг"] = "kg";
        map["lb"] = "[lb_av]";
        map["lbs"] = "[lb_av]";
        map["cm"] = "cm";
        map["см"] = "cm";
        map["°c"] = "Cel";
        map["c"] = "Cel";
        map["fl"] = "fL";
        map["фл"] = "fL";
        map["pg"] = "pg";
        map["пг"] = "pg";
        map["bpm"] = "/min";
        map["уд/мин"] = "/min";
        map["/min"] = "/min";
        map["mg/24h"] = "mg/(24.h)";
        map["мг/сут"] = "mg/(24.h)";
        map["g/24h"] = "g/(24.h)";
        map["г/сут"] = "g/(24.h)";
    }
}
