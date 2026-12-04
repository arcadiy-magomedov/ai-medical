using System.Collections.Frozen;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using AiMedical.ClinicalEngine.Standardization;

namespace AiMedical.ClinicalEngine.Terminology;

/// <summary>
/// Immutable, lazily initialized runtime terminology bundle holding verified <c>UCUM 2.2</c>, <c>LOINC 2.83</c>,
/// <c>ICPC-3</c>, molar-mass bridges, dose forms, and open-licensed biological variation tables (<c>SPEC-09</c>).
/// </summary>
public sealed class TerminologyBundle
{
    /// <summary>
    /// Expected SHA-256 hex digest of unmodified Regenstrief <c>ucum-essence.xml</c> v2.2.
    /// </summary>
    public const string ExpectedUcumEssenceSha256 = "dfccea1b5dc284245ebae97edd1dc03c45864da4e87df55bc9851797b4fd0b61";

    private static readonly Lazy<TerminologyBundle> _default = new(LoadEmbeddedBundle, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly BinaryStringTable _aliasTable;
    private readonly int[] _aliasPostingOffsets;
    private readonly int[] _aliasPostingRowIndices;
    private readonly LoincAxisEntry[] _loincRows;

    private TerminologyBundle(
        string bundleVersion,
        LoincAxisEntry[] loincRows,
        FrozenDictionary<string, int> codeToRowIndex,
        FrozenDictionary<string, int[]> componentToRowIndices,
        BinaryStringTable aliasTable,
        int[] aliasPostingOffsets,
        int[] aliasPostingRowIndices,
        FrozenDictionary<string, string> overrides,
        FrozenDictionary<string, string> panelTerms,
        FrozenDictionary<string, MolarAnalyteEntry> molarAnalytes,
        FrozenDictionary<string, string> loincToMolarHead,
        FrozenDictionary<string, Icpc3ConceptEntry> icpc3Concepts,
        FrozenDictionary<string, string> symptomPhrases,
        FrozenDictionary<string, string> conditionPhrases,
        FrozenDictionary<string, string> doseFormAliases,
        FrozenDictionary<string, BiologicalVariationEntry> biologicalVariations)
    {
        BundleVersion = bundleVersion;
        _loincRows = loincRows;
        CodeToRowIndex = codeToRowIndex;
        ComponentToRowIndices = componentToRowIndices;
        _aliasTable = aliasTable;
        _aliasPostingOffsets = aliasPostingOffsets;
        _aliasPostingRowIndices = aliasPostingRowIndices;
        Overrides = overrides;
        PanelTerms = panelTerms;
        MolarAnalytes = molarAnalytes;
        LoincToMolarHead = loincToMolarHead;
        Icpc3Concepts = icpc3Concepts;
        SymptomPhrases = symptomPhrases;
        ConditionPhrases = conditionPhrases;
        DoseFormAliases = doseFormAliases;
        BiologicalVariations = biologicalVariations;
    }

    /// <summary>
    /// Gets the process-wide verified terminology bundle singleton.
    /// </summary>
    public static TerminologyBundle Default => _default.Value;

    /// <summary>
    /// Gets the stamped corpus version string.
    /// </summary>
    public string BundleVersion { get; }

    /// <summary>
    /// Gets the count of LOINC 2.83 codes in the clinical cut.
    /// </summary>
    public int LoincCodeCount => _loincRows.Length;

    /// <summary>
    /// Gets the count of sorted multilingual alias keys in <see cref="BinaryStringTable"/>.
    /// </summary>
    public int AliasKeyCount => _aliasTable.Count;

    /// <summary>
    /// Gets the count of ICPC-3 concepts in the bundle.
    /// </summary>
    public int Icpc3CodeCount => Icpc3Concepts.Count;

    /// <summary>
    /// Gets the count of molar-mass conversion heads in the bundle.
    /// </summary>
    public int MolarAnalyteCount => MolarAnalytes.Count;

    /// <summary>
    /// Gets the count of open biological variation entries in the bundle.
    /// </summary>
    public int BiologicalVariationCount => BiologicalVariations.Count;

    internal FrozenDictionary<string, int> CodeToRowIndex { get; }

    internal FrozenDictionary<string, int[]> ComponentToRowIndices { get; }

    internal FrozenDictionary<string, string> Overrides { get; }

    internal FrozenDictionary<string, string> PanelTerms { get; }

    internal FrozenDictionary<string, MolarAnalyteEntry> MolarAnalytes { get; }

    internal FrozenDictionary<string, string> LoincToMolarHead { get; }

    internal FrozenDictionary<string, Icpc3ConceptEntry> Icpc3Concepts { get; }

    internal FrozenDictionary<string, string> SymptomPhrases { get; }

    internal FrozenDictionary<string, string> ConditionPhrases { get; }

    internal FrozenDictionary<string, string> DoseFormAliases { get; }

    internal FrozenDictionary<string, BiologicalVariationEntry> BiologicalVariations { get; }

    /// <summary>
    /// Looks up a LOINC 2.83 axis entry by exact LOINC code.
    /// </summary>
    /// <param name="loincCode">LOINC code string.</param>
    /// <param name="entry">Resolved <see cref="LoincAxisEntry"/>.</param>
    /// <returns><see langword="true"/> if present in the bundle.</returns>
    public bool TryGetLoincByCode(string loincCode, out LoincAxisEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(loincCode) && CodeToRowIndex.TryGetValue(loincCode.Trim(), out int idx))
        {
            entry = _loincRows[idx];
            return true;
        }

        entry = default;
        return false;
    }

    /// <summary>
    /// Looks up open-licensed biological variation metadata for a LOINC code or normalized analyte head.
    /// </summary>
    /// <param name="loincCodeOrAnalyteHead">LOINC code or normalized analyte head.</param>
    /// <param name="variation">Resolved <see cref="BiologicalVariationEntry"/>.</param>
    /// <returns><see langword="true"/> if open-licensed biological variation coefficients exist.</returns>
    public bool TryGetBiologicalVariation(string loincCodeOrAnalyteHead, out BiologicalVariationEntry variation)
    {
        if (!string.IsNullOrWhiteSpace(loincCodeOrAnalyteHead))
        {
            string key = loincCodeOrAnalyteHead.Trim();
            if (TryGetLoincByCode(key, out LoincAxisEntry axis) && BiologicalVariations.TryGetValue(axis.AxisAnalyte, out variation))
            {
                return true;
            }

            if (LoincToMolarHead.TryGetValue(key, out string? molarHead) && BiologicalVariations.TryGetValue(molarHead, out variation))
            {
                return true;
            }

            if (BiologicalVariations.TryGetValue(NameKeyFolder.ToLowerInvariantFast(key), out variation))
            {
                return true;
            }
        }

        variation = default;
        return false;
    }

    internal LoincAxisEntry GetLoincRow(int index) => _loincRows[index];

    internal ReadOnlySpan<int> FindAliasPostingRows(string foldedKey)
    {
        int keyIdx = _aliasTable.FindExact(foldedKey);
        if (keyIdx < 0)
        {
            return [];
        }

        int start = _aliasPostingOffsets[keyIdx];
        int end = _aliasPostingOffsets[keyIdx + 1];
        return _aliasPostingRowIndices.AsSpan(start, end - start);
    }

    private static TerminologyBundle LoadEmbeddedBundle()
    {
        Assembly asm = typeof(TerminologyBundle).Assembly;
        string ucumSha = VerifyUcumEssenceDigest(asm);

        LoincAxisEntry[] loincRows = LoadLoincClinicalCut(asm, out FrozenDictionary<string, int> codeMap, out FrozenDictionary<string, int[]> compMap);
        (BinaryStringTable aliasTable, int[] postOffsets, int[] postRows) = LoadAliasPostings(asm, codeMap);
        FrozenDictionary<string, string> overrides = LoadTwoColumnMap(asm, "loinc.resolver_overrides.tsv");
        FrozenDictionary<string, string> panelTerms = LoadPanelTerms(asm);
        FrozenDictionary<string, MolarAnalyteEntry> molarAnalytes = LoadMolarAnalytes(asm);
        FrozenDictionary<string, string> loincMolar = LoadTwoColumnMap(asm, "molar.codes.tsv");
        FrozenDictionary<string, Icpc3ConceptEntry> icpc3 = LoadIcpc3Concepts(asm);
        FrozenDictionary<string, string> symptoms = LoadMergedPhraseMaps(asm, ["icpc3.symptoms_en.tsv", "icpc3.symptoms_ru.tsv", "icpc3.symptoms_cs.tsv"]);
        FrozenDictionary<string, string> conditions = LoadMergedPhraseMaps(asm, ["icpc3.conditions_en.tsv", "icpc3.conditions_ru.tsv", "icpc3.conditions_cs.tsv"]);
        FrozenDictionary<string, string> doseForms = LoadDoseForms(asm);
        FrozenDictionary<string, BiologicalVariationEntry> bioVar = LoadBiologicalVariations(asm);

        string version = $"loinc-2.83+ucum-2.2+{ucumSha[..12]}";
        return new TerminologyBundle(
            version, loincRows, codeMap, compMap, aliasTable, postOffsets, postRows,
            overrides, panelTerms, molarAnalytes, loincMolar, icpc3, symptoms, conditions, doseForms, bioVar);
    }

    private static string VerifyUcumEssenceDigest(Assembly asm)
    {
        using Stream stream = OpenResource(asm, "ucum.ucum-essence.xml");
        byte[] hash = SHA256.HashData(stream);
        string hex = Convert.ToHexStringLower(hash);
        if (!string.Equals(hex, ExpectedUcumEssenceSha256, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"UCUM 2.2 integrity check failed: expected {ExpectedUcumEssenceSha256}, got {hex}.");
        }

        return hex;
    }

    private static LoincAxisEntry[] LoadLoincClinicalCut(
        Assembly asm,
        out FrozenDictionary<string, int> codeToRow,
        out FrozenDictionary<string, int[]> componentToRows)
    {
        List<LoincAxisEntry> list = new(9000);
        Dictionary<string, int> byCode = new(9000, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<int>> byComp = new(4096, StringComparer.Ordinal);

        foreach (string line in ReadGzipLines(asm, "loinc.loinc_clinical_cut.tsv.gz").Skip(1))
        {
            string[] p = line.Split('\t');
            if (p.Length < 12)
            {
                continue;
            }

            int rank = int.TryParse(p[10], NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ? r : 20000;
            int idx = list.Count;
            var entry = new LoincAxisEntry(p[0], p[1], p[2], p[3], p[4], p[5], p[6], p[7], p[8], p[9], rank, p[11]);
            list.Add(entry);
            byCode[entry.Code] = idx;

            if (!byComp.TryGetValue(entry.Component, out List<int>? siblings))
            {
                siblings = [];
                byComp[entry.Component] = siblings;
            }

            siblings.Add(idx);
        }

        codeToRow = byCode.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        componentToRows = byComp.ToFrozenDictionary(static kv => kv.Key, static kv => kv.Value.ToArray(), StringComparer.Ordinal);
        return list.ToArray();
    }

    private static (BinaryStringTable Table, int[] Offsets, int[] Rows) LoadAliasPostings(
        Assembly asm,
        FrozenDictionary<string, int> codeMap)
    {
        List<string> rawKeys = new(145000);
        List<int[]> rawPostings = new(145000);

        foreach (string line in ReadGzipLines(asm, "loinc.loinc_aliases_multilingual.tsv.gz").Skip(1))
        {
            int tab = line.IndexOf('\t', StringComparison.Ordinal);
            if (tab <= 0)
            {
                continue;
            }

            string key = line[..tab];
            string[] codes = line[(tab + 1)..].Split(',');
            List<int> mapped = new(codes.Length);
            foreach (string c in codes)
            {
                if (codeMap.TryGetValue(c, out int rowIdx))
                {
                    mapped.Add(rowIdx);
                }
            }

            if (mapped.Count > 0)
            {
                rawKeys.Add(key);
                rawPostings.Add(mapped.ToArray());
            }
        }

        (BinaryStringTable table, int[] order) = BinaryStringTable.BuildSorted(rawKeys);
        int[] offsets = new int[order.Length + 1];
        int totalPostings = rawPostings.Sum(static arr => arr.Length);
        int[] flatRows = new int[totalPostings];
        int cursor = 0;

        for (int i = 0; i < order.Length; i++)
        {
            offsets[i] = cursor;
            int[] rows = rawPostings[order[i]];
            rows.CopyTo(flatRows.AsSpan(cursor));
            cursor += rows.Length;
        }

        offsets[order.Length] = cursor;
        return (table, offsets, flatRows);
    }

    private static FrozenDictionary<string, string> LoadTwoColumnMap(Assembly asm, string suffix)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (string line in ReadPlainLines(asm, suffix))
        {
            if (string.IsNullOrWhiteSpace(line) || line[0] == '#')
            {
                continue;
            }

            string[] p = line.Split('\t');
            if (p.Length >= 2 && !string.Equals(p[0], "term", StringComparison.OrdinalIgnoreCase) && !string.Equals(p[0], "code", StringComparison.OrdinalIgnoreCase))
            {
                map[NameKeyFolder.ToLowerInvariantFast(p[0].Trim())] = p[1].Trim();
            }
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, string> LoadPanelTerms(Assembly asm)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (string line in ReadPlainLines(asm, "loinc.panel_terms.tsv"))
        {
            if (string.IsNullOrWhiteSpace(line) || line[0] == '#')
            {
                continue;
            }

            string[] p = line.Split('\t');
            if (p.Length >= 3 && !string.Equals(p[0], "panel", StringComparison.OrdinalIgnoreCase))
            {
                map[$"{NameKeyFolder.ToLowerInvariantFast(p[0].Trim())}|{NameKeyFolder.ToLowerInvariantFast(p[1].Trim())}"] = p[2].Trim();
            }
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, MolarAnalyteEntry> LoadMolarAnalytes(Assembly asm)
    {
        Dictionary<string, (string Status, string Mass, string Si, string Note)> raw = new(StringComparer.Ordinal);
        foreach (string line in ReadPlainLines(asm, "molar.analytes.tsv"))
        {
            if (string.IsNullOrWhiteSpace(line) || line[0] == '#' || line.StartsWith("head\t", StringComparison.Ordinal))
            {
                continue;
            }

            string[] p = line.Split('\t');
            if (p.Length >= 5)
            {
                raw[p[0].Trim()] = (p[1].Trim(), p[2].Trim(), p[4].Trim(), p.Length > 5 ? p[5].Trim() : string.Empty);
            }
        }

        Dictionary<string, MolarAnalyteEntry> resolved = new(raw.Count, StringComparer.Ordinal);
        foreach ((string head, var item) in raw)
        {
            var target = item;
            if (target.Status.StartsWith('=') && raw.TryGetValue(target.Status[1..], out var parent))
            {
                target = parent;
            }

            bool canConvert = target.Status is "convert" or "convention"
                && decimal.TryParse(target.Mass, NumberStyles.Number, CultureInfo.InvariantCulture, out _);
            decimal? gPerMol = canConvert && decimal.TryParse(target.Mass, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal m) ? m : null;
            bool siSub = !string.Equals(target.Si, "mass", StringComparison.OrdinalIgnoreCase);
            resolved[head] = new MolarAnalyteEntry(head, canConvert, gPerMol, siSub, item.Note);
        }

        return resolved.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, Icpc3ConceptEntry> LoadIcpc3Concepts(Assembly asm)
    {
        Dictionary<string, Icpc3ConceptEntry> map = new(1300, StringComparer.OrdinalIgnoreCase);
        foreach (string line in ReadPlainLines(asm, "icpc3.icpc3.tsv"))
        {
            if (string.IsNullOrWhiteSpace(line) || line[0] == '#' || line.StartsWith("component\t", StringComparison.OrdinalIgnoreCase) || line.StartsWith("code\t", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] p = line.Split('\t');
            if (p.Length >= 5)
            {
                string code = p[2].Trim();
                bool isCond = string.Equals(p[0].Trim(), "D", StringComparison.OrdinalIgnoreCase);
                map[code] = new Icpc3ConceptEntry(code, p[4].Trim(), isCond);
            }
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, string> LoadMergedPhraseMaps(Assembly asm, IEnumerable<string> suffixes)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (string suffix in suffixes)
        {
            foreach (string line in ReadPlainLines(asm, suffix))
            {
                if (string.IsNullOrWhiteSpace(line) || line[0] == '#' || line.StartsWith("surface\t", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string[] p = line.Split('\t');
                if (p.Length >= 2)
                {
                    map[NameKeyFolder.ToLowerInvariantFast(p[0].Trim())] = p[1].Trim();
                }
            }
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, string> LoadDoseForms(Assembly asm)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (string line in ReadPlainLines(asm, "dose_forms.tsv"))
        {
            if (string.IsNullOrWhiteSpace(line) || line[0] == '#' || line.StartsWith("ucum\t", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] p = line.Split('\t');
            if (p.Length >= 2)
            {
                string ucum = p[0].Trim();
                map[NameKeyFolder.ToLowerInvariantFast(ucum)] = ucum;
                foreach (string alias in p[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    map[NameKeyFolder.ToLowerInvariantFast(alias)] = ucum;
                }
            }
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, BiologicalVariationEntry> LoadBiologicalVariations(Assembly asm)
    {
        Dictionary<string, BiologicalVariationEntry> map = new(StringComparer.Ordinal);
        foreach (string line in ReadPlainLines(asm, "variation.open_biological_variation.tsv"))
        {
            if (string.IsNullOrWhiteSpace(line) || line[0] == '#' || line.StartsWith("axis_analyte\t", StringComparison.Ordinal))
            {
                continue;
            }

            string[] p = line.Split('\t');
            if (p.Length < 12)
            {
                continue;
            }

            map[p[0].Trim()] = new BiologicalVariationEntry(
                AxisAnalyte: p[0].Trim(),
                CvIPercent: decimal.Parse(p[1], CultureInfo.InvariantCulture),
                CvGPercent: decimal.Parse(p[2], CultureInfo.InvariantCulture),
                CvAMinPercent: decimal.Parse(p[3], CultureInfo.InvariantCulture),
                CvAMaxPercent: decimal.Parse(p[4], CultureInfo.InvariantCulture),
                IsLogNormal: string.Equals(p[5].Trim(), "lognormal", StringComparison.OrdinalIgnoreCase),
                HomeostaticEligible: string.Equals(p[6].Trim(), "true", StringComparison.OrdinalIgnoreCase),
                StabilizationDays: int.Parse(p[7], CultureInfo.InvariantCulture),
                PopulationCenterSi: decimal.Parse(p[8], CultureInfo.InvariantCulture),
                PopulationUnitUcum: p[9].Trim(),
                SourceDoi: p[10].Trim(),
                License: p[11].Trim());
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static Stream OpenResource(Assembly asm, string suffix)
    {
        string? match = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        return match is not null
            ? asm.GetManifestResourceStream(match) ?? throw new InvalidOperationException($"Missing stream for resource '{match}'.")
            : throw new InvalidOperationException($"Embedded terminology resource ending with '{suffix}' was not found.");
    }

    private static IEnumerable<string> ReadPlainLines(Assembly asm, string suffix)
    {
        using Stream stream = OpenResource(asm, suffix);
        using StreamReader reader = new(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    private static IEnumerable<string> ReadGzipLines(Assembly asm, string suffix)
    {
        using Stream raw = OpenResource(asm, suffix);
        using GZipStream gz = new(raw, CompressionMode.Decompress);
        using StreamReader reader = new(gz, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }
}
