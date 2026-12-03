using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;

namespace AiMedical.Storage.Catalog;

/// <summary>
/// Deterministic, zero-network local multilingual (<c>cs</c>/<c>ru</c>/<c>en</c>) ontology catalog mapping
/// clinical laboratory analytes and common medications/supplements to canonical <see cref="LoincCode"/>,
/// <see cref="RxCui"/>, <see cref="UcumUnit"/>, and assay-interference metadata (ADR-004 Layer 1 &amp; ADR-005).
/// </summary>
public sealed class EmbeddedLoincRxNormCatalog : ILoincRxNormCatalog
{
    private sealed record SynonymEntry(string Synonym, string LanguageTag);

    private sealed record AnalyteDefinition(
        LoincCode LoincCode,
        string CanonicalNameEn,
        SpecimenMatrix Matrix,
        UcumUnit CanonicalUnit,
        decimal? MolecularWeightGramsPerMole,
        IReadOnlyList<SynonymEntry> Synonyms);

    private sealed record MedicationDefinition(
        RxCui? RxCui,
        string? UniiOrAtcCode,
        string CanonicalNameEn,
        MedicationItemCategory DefaultCategory,
        decimal DefaultWashoutWindowHours,
        IReadOnlyList<string> LabInterferenceTags,
        IReadOnlyList<SynonymEntry> Synonyms);

    private static readonly IReadOnlyList<AnalyteDefinition> _analyteDefinitions = BuildAnalyteDefinitions();
    private static readonly FrozenDictionary<string, AnalyteDefinition> _analytesByLoinc = BuildAnalytesByLoinc(_analyteDefinitions);
    private static readonly FrozenDictionary<string, List<(AnalyteDefinition Def, SynonymEntry Syn)>> _analyteSynonymIndex = BuildAnalyteIndex(_analyteDefinitions);

    private static readonly IReadOnlyList<MedicationDefinition> _medicationDefinitions = BuildMedicationDefinitions();
    private static readonly FrozenDictionary<string, List<(MedicationDefinition Def, SynonymEntry Syn)>> _medicationSynonymIndex = BuildMedicationIndex(_medicationDefinitions);

    /// <inheritdoc />
    public Task<AnalyteCatalogMatch?> LookupAnalyteAsync(
        string rawAnalyteLabel,
        SpecimenMatrix? specimenMatrixHint,
        string? languageTagHint,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(rawAnalyteLabel))
        {
            return Task.FromResult<AnalyteCatalogMatch?>(null);
        }

        (string strippedLabel, SpecimenMatrix? prefixMatrix) = StripMatrixPrefix(rawAnalyteLabel);
        SpecimenMatrix? effectiveMatrixHint = specimenMatrixHint ?? prefixMatrix;
        string? normalizedLangHint = NormalizeLanguagePrefix(languageTagHint);

        string exactKey = NormalizeKeepAccents(strippedLabel);
        string foldedKey = NormalizeFolded(strippedLabel);

        AnalyteCatalogMatch? match = TryFindBestAnalyteMatch(exactKey, effectiveMatrixHint, normalizedLangHint)
            ?? TryFindBestAnalyteMatch(foldedKey, effectiveMatrixHint, normalizedLangHint);

        if (match is null)
        {
            string withoutParens = StripTrailingParenthetical(strippedLabel);
            if (!string.Equals(withoutParens, strippedLabel, StringComparison.Ordinal))
            {
                match = TryFindBestAnalyteMatch(NormalizeFolded(withoutParens), effectiveMatrixHint, normalizedLangHint);
            }
        }

        return Task.FromResult(match);
    }

    /// <inheritdoc />
    public Task<AnalyteCatalogMatch?> GetAnalyteByLoincAsync(
        LoincCode loincCode,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(loincCode);
        ct.ThrowIfCancellationRequested();

        if (!_analytesByLoinc.TryGetValue(loincCode.Value, out AnalyteDefinition? def))
        {
            return Task.FromResult<AnalyteCatalogMatch?>(null);
        }

        SynonymEntry primaryEn = def.Synonyms.FirstOrDefault(static s => string.Equals(s.LanguageTag, "en", StringComparison.Ordinal))
            ?? def.Synonyms[0];

        return Task.FromResult<AnalyteCatalogMatch?>(new AnalyteCatalogMatch(
            LoincCode: def.LoincCode,
            CanonicalNameEn: def.CanonicalNameEn,
            SpecimenMatrix: def.Matrix,
            CanonicalUcumUnit: def.CanonicalUnit,
            MolecularWeightGramsPerMole: def.MolecularWeightGramsPerMole,
            MatchedSynonym: primaryEn.Synonym,
            MatchedLanguageTag: primaryEn.LanguageTag,
            MappingStatus: LoincMappingStatus.Canonical));
    }

    /// <inheritdoc />
    public Task<MedicationCatalogMatch?> LookupMedicationAsync(
        string rawMedicationOrSupplementName,
        string? languageTagHint,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(rawMedicationOrSupplementName))
        {
            return Task.FromResult<MedicationCatalogMatch?>(null);
        }

        string? normalizedLangHint = NormalizeLanguagePrefix(languageTagHint);
        string cleaned = StripDosageSuffix(rawMedicationOrSupplementName);

        MedicationCatalogMatch? match = TryFindMedicationMatch(NormalizeKeepAccents(rawMedicationOrSupplementName), normalizedLangHint)
            ?? TryFindMedicationMatch(NormalizeFolded(rawMedicationOrSupplementName), normalizedLangHint)
            ?? TryFindMedicationMatch(NormalizeFolded(cleaned), normalizedLangHint);

        return Task.FromResult(match);
    }

    private static AnalyteCatalogMatch? TryFindBestAnalyteMatch(
        string normalizedKey,
        SpecimenMatrix? matrixHint,
        string? langHint)
    {
        if (string.IsNullOrWhiteSpace(normalizedKey)
            || !_analyteSynonymIndex.TryGetValue(normalizedKey, out List<(AnalyteDefinition Def, SynonymEntry Syn)>? candidates)
            || candidates.Count == 0)
        {
            return null;
        }

        (AnalyteDefinition bestDef, SynonymEntry bestSyn) = candidates
            .OrderByDescending(c => matrixHint.HasValue && c.Def.Matrix == matrixHint.Value ? 2 : 0)
            .ThenByDescending(c => langHint is not null && string.Equals(c.Syn.LanguageTag, langHint, StringComparison.Ordinal) ? 1 : 0)
            .First();

        return new AnalyteCatalogMatch(
            LoincCode: bestDef.LoincCode,
            CanonicalNameEn: bestDef.CanonicalNameEn,
            SpecimenMatrix: bestDef.Matrix,
            CanonicalUcumUnit: bestDef.CanonicalUnit,
            MolecularWeightGramsPerMole: bestDef.MolecularWeightGramsPerMole,
            MatchedSynonym: bestSyn.Synonym,
            MatchedLanguageTag: bestSyn.LanguageTag,
            MappingStatus: LoincMappingStatus.Canonical);
    }

    private static MedicationCatalogMatch? TryFindMedicationMatch(string normalizedKey, string? langHint)
    {
        if (string.IsNullOrWhiteSpace(normalizedKey)
            || !_medicationSynonymIndex.TryGetValue(normalizedKey, out List<(MedicationDefinition Def, SynonymEntry Syn)>? candidates)
            || candidates.Count == 0)
        {
            return null;
        }

        (MedicationDefinition bestDef, SynonymEntry bestSyn) = candidates
            .OrderByDescending(c => langHint is not null && string.Equals(c.Syn.LanguageTag, langHint, StringComparison.Ordinal) ? 1 : 0)
            .First();

        return new MedicationCatalogMatch(
            RxCui: bestDef.RxCui,
            UniiOrAtcCode: bestDef.UniiOrAtcCode,
            CanonicalNameEn: bestDef.CanonicalNameEn,
            DefaultCategory: bestDef.DefaultCategory,
            DefaultWashoutWindowHours: bestDef.DefaultWashoutWindowHours,
            LabInterferenceTags: bestDef.LabInterferenceTags,
            MatchedSynonym: bestSyn.Synonym,
            MatchedLanguageTag: bestSyn.LanguageTag);
    }

    private static (string StrippedLabel, SpecimenMatrix? MatrixHint) StripMatrixPrefix(string raw)
    {
        string current = raw.Trim();
        SpecimenMatrix? detectedMatrix = null;

        ReadOnlySpan<(string Prefix, SpecimenMatrix Matrix)> prefixes =
        [
            ("P-P-", SpecimenMatrix.SerumOrPlasma),
            ("P_P_", SpecimenMatrix.SerumOrPlasma),
            ("fS-", SpecimenMatrix.SerumOrPlasma),
            ("fS_", SpecimenMatrix.SerumOrPlasma),
            ("fP-", SpecimenMatrix.SerumOrPlasma),
            ("fP_", SpecimenMatrix.SerumOrPlasma),
            ("dU-", SpecimenMatrix.Urine24Hour),
            ("dU_", SpecimenMatrix.Urine24Hour),
            ("vB-", SpecimenMatrix.VenousBlood),
            ("kB-", SpecimenMatrix.CapillaryBlood),
            ("S_", SpecimenMatrix.SerumOrPlasma),
            ("P_", SpecimenMatrix.SerumOrPlasma),
            ("B_", SpecimenMatrix.WholeBlood),
            ("U_", SpecimenMatrix.UrineSpot),
            ("F_", SpecimenMatrix.Stool),
            ("S-", SpecimenMatrix.SerumOrPlasma),
            ("P-", SpecimenMatrix.SerumOrPlasma),
            ("B-", SpecimenMatrix.WholeBlood),
            ("U-", SpecimenMatrix.UrineSpot),
            ("F-", SpecimenMatrix.Stool),
            ("Sérum - ", SpecimenMatrix.SerumOrPlasma),
            ("Serum - ", SpecimenMatrix.SerumOrPlasma),
            ("Plazma - ", SpecimenMatrix.SerumOrPlasma),
            ("Krev - ", SpecimenMatrix.WholeBlood),
            ("Moč - ", SpecimenMatrix.UrineSpot),
            ("Stolice - ", SpecimenMatrix.Stool),
        ];

        for (int pass = 0; pass < 2; pass++)
        {
            bool matchedPass = false;
            foreach ((string prefix, SpecimenMatrix matrix) in prefixes)
            {
                if (current.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && current.Length > prefix.Length)
                {
                    current = current[prefix.Length..].Trim();
                    detectedMatrix ??= matrix;
                    matchedPass = true;
                    break;
                }
            }

            if (!matchedPass)
            {
                break;
            }
        }

        return (current, detectedMatrix);
    }

    private static string StripTrailingParenthetical(string text)
    {
        int openIdx = text.LastIndexOf('(');
        if (openIdx > 2 && text.EndsWith(')'))
        {
            string inner = text[(openIdx + 1)..^1];
            if (!string.Equals(inner, "a", StringComparison.OrdinalIgnoreCase))
            {
                return text[..openIdx].Trim();
            }
        }

        return text;
    }

    private static string StripDosageSuffix(string text)
    {
        string[] tokens = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<string> kept = [];
        foreach (string token in tokens)
        {
            if (token.Any(char.IsAsciiDigit))
            {
                break;
            }

            kept.Add(token);
        }

        return kept.Count > 0 ? string.Join(' ', kept) : text.Trim();
    }

    private static string? NormalizeLanguagePrefix(string? languageTagHint)
    {
        if (string.IsNullOrWhiteSpace(languageTagHint))
        {
            return null;
        }

        string trimmed = languageTagHint.Trim();
        if (trimmed.StartsWith("cs", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("cz", StringComparison.OrdinalIgnoreCase))
        {
            return "cs";
        }

        if (trimmed.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
        {
            return "ru";
        }

        if (trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase))
        {
            return "en";
        }

        return trimmed.ToUpperInvariant();
    }

    private static string NormalizeKeepAccents(string input)
    {
        StringBuilder sb = new(input.Length);
        bool previousSpace = true;
        foreach (char ch in input.Normalize(NormalizationForm.FormC))
        {
            char lower = char.ToLowerInvariant(ch);
            if (lower == 'ё')
            {
                lower = 'е';
            }

            if (char.IsLetterOrDigit(lower) || lower is '(' or ')' or '-' or '/')
            {
                sb.Append(lower);
                previousSpace = false;
            }
            else if (!previousSpace)
            {
                sb.Append(' ');
                previousSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    private static string NormalizeFolded(string input)
    {
        string decomposed = input.Normalize(NormalizationForm.FormD);
        StringBuilder sb = new(decomposed.Length);
        bool previousSpace = true;
        foreach (char ch in decomposed)
        {
            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            char lower = char.ToLowerInvariant(ch);
            if (lower == 'ё')
            {
                lower = 'е';
            }

            if (char.IsLetterOrDigit(lower) || lower is '(' or ')' or '-' or '/')
            {
                sb.Append(lower);
                previousSpace = false;
            }
            else if (!previousSpace)
            {
                sb.Append(' ');
                previousSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    private static FrozenDictionary<string, AnalyteDefinition> BuildAnalytesByLoinc(IReadOnlyList<AnalyteDefinition> defs)
    {
        Dictionary<string, AnalyteDefinition> map = new(StringComparer.Ordinal);
        foreach (AnalyteDefinition def in defs)
        {
            map[def.LoincCode.Value] = def;
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, List<(AnalyteDefinition Def, SynonymEntry Syn)>> BuildAnalyteIndex(
        IReadOnlyList<AnalyteDefinition> defs)
    {
        Dictionary<string, List<(AnalyteDefinition Def, SynonymEntry Syn)>> index = new(StringComparer.Ordinal);
        foreach (AnalyteDefinition def in defs)
        {
            foreach (SynonymEntry syn in def.Synonyms)
            {
                AddIndexKey(index, NormalizeKeepAccents(syn.Synonym), (def, syn));
                AddIndexKey(index, NormalizeFolded(syn.Synonym), (def, syn));
            }
        }

        return index.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, List<(MedicationDefinition Def, SynonymEntry Syn)>> BuildMedicationIndex(
        IReadOnlyList<MedicationDefinition> defs)
    {
        Dictionary<string, List<(MedicationDefinition Def, SynonymEntry Syn)>> index = new(StringComparer.Ordinal);
        foreach (MedicationDefinition def in defs)
        {
            foreach (SynonymEntry syn in def.Synonyms)
            {
                AddIndexKey(index, NormalizeKeepAccents(syn.Synonym), (def, syn));
                AddIndexKey(index, NormalizeFolded(syn.Synonym), (def, syn));
            }
        }

        return index.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static void AddIndexKey<TItem>(
        Dictionary<string, List<TItem>> index,
        string key,
        TItem value)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        if (!index.TryGetValue(key, out List<TItem>? list))
        {
            list = [];
            index[key] = list;
        }

        if (!list.Contains(value))
        {
            list.Add(value);
        }
    }

    private static SynonymEntry En(string s) => new(s, "en");

    private static SynonymEntry Cs(string s) => new(s, "cs");

    private static SynonymEntry Ru(string s) => new(s, "ru");

    private static IReadOnlyList<AnalyteDefinition> BuildAnalyteDefinitions() =>
        [.. BuildMetabolicAndRenalAnalytes(), .. BuildHepaticLipidEndocrineAnalytes(), .. BuildHematologyUrineStoolAnalytes()];

    private static AnalyteDefinition[] BuildMetabolicAndRenalAnalytes() =>
    [
        new(new LoincCode("2345-7"), "Glucose", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 180.16m,
            [En("Glucose"), En("GLU"), En("Serum glucose"), En("Blood glucose"), Cs("Glukóza"), Cs("Glukoza"), Cs("GLU"), Cs("P-GLU"), Cs("P-P-GLU"), Cs("Glykémie"), Ru("Глюкоза"), Ru("Глюкоза крови")]),
        new(new LoincCode("1558-6"), "Fasting Glucose", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 180.16m,
            [En("Fasting glucose"), En("Glucose fasting"), Cs("Glukóza nalačno"), Cs("Glykémie nalačno"), Ru("Глюкоза натощак")]),
        new(new LoincCode("4548-4"), "Hemoglobin A1c", SpecimenMatrix.WholeBlood, new UcumUnit("mmol/mol"), null,
            [En("HbA1c"), En("HBA1C"), En("Hemoglobin A1c"), En("Glycated hemoglobin"), Cs("Glykovaný hemoglobin"), Cs("HbA1c"), Cs("B-HbA1c"), Cs("HbA1c IFCC"), Ru("Гликированный гемоглобин"), Ru("HbA1c")]),
        new(new LoincCode("1986-9"), "C-Peptide", SpecimenMatrix.SerumOrPlasma, new UcumUnit("pmol/L"), 3020.29m,
            [En("C-peptide"), En("C peptide"), Cs("C-peptid"), Ru("С-пептид"), Ru("C-пептид")]),
        new(new LoincCode("20448-7"), "Fasting Insulin", SpecimenMatrix.SerumOrPlasma, new UcumUnit("uIU/mL"), null,
            [En("Fasting insulin"), En("Insulin"), Cs("Inzulín"), Cs("Inzulin nalačno"), Ru("Инсулин"), Ru("Инсулин натощак")]),
        new(new LoincCode("2160-0"), "Creatinine", SpecimenMatrix.SerumOrPlasma, new UcumUnit("umol/L"), 113.12m,
            [En("Creatinine"), En("CREA"), En("Serum creatinine"), Cs("Kreatinin"), Cs("CREA"), Cs("KREA"), Cs("Kreat"), Ru("Креатинин")]),
        new(new LoincCode("62238-1"), "Estimated GFR (CKD-EPI)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mL/min/{1.73_m2}"), null,
            [En("eGFR"), En("CKDEPI"), En("CKD-EPI"), En("Estimated GFR"), En("GFR CKD-EPI"), Cs("eGFR"), Cs("CKDEPI"), Cs("CKD-EPI"), Cs("KSE"), Cs("GF-KSE"), Cs("eGFR-KSE"), Cs("Odhad GF"), Cs("GF dle CKD-EPI"), Ru("СКФ"), Ru("Расчетная СКФ"), Ru("СКФ CKD-EPI")]),
        new(new LoincCode("22664-7"), "Urea", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 60.06m,
            [En("Urea"), En("UREA"), En("Blood urea"), En("BUN"), Cs("Urea"), Cs("UREA"), Cs("Močovina"), Ru("Мочевина")]),
        new(new LoincCode("14933-6"), "Uric Acid", SpecimenMatrix.SerumOrPlasma, new UcumUnit("umol/L"), 168.11m,
            [En("Uric acid"), En("Urate"), Cs("Kyselina močová"), Cs("KM"), Ru("Мочевая кислота")]),
        new(new LoincCode("2951-2"), "Sodium", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 22.99m,
            [En("Sodium"), En("Na"), En("Na+"), Cs("Sodík"), Cs("Na"), Ru("Натрий"), Ru("Na")]),
        new(new LoincCode("2823-3"), "Potassium", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 39.10m,
            [En("Potassium"), En("K"), En("K+"), Cs("Draslík"), Cs("K"), Ru("Калий"), Ru("K")]),
        new(new LoincCode("2075-0"), "Chloride", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 35.45m,
            [En("Chloride"), En("Cl"), En("Cl-"), Cs("Chloridy"), Cs("Cl"), Ru("Хлориды"), Ru("Хлор")]),
    ];

    private static AnalyteDefinition[] BuildHepaticLipidEndocrineAnalytes() =>
    [
        new(new LoincCode("1975-2"), "Total Bilirubin", SpecimenMatrix.SerumOrPlasma, new UcumUnit("umol/L"), 584.66m,
            [En("Total bilirubin"), En("Bilirubin total"), En("Bilirubin"), En("BIL"), En("TBIL"), Cs("Bilirubin celkový"), Cs("Bilirubin"), Cs("BIL"), Cs("BILI"), Ru("Билирубин общий"), Ru("Общий билирубин")]),
        new(new LoincCode("1742-6"), "Alanine Aminotransferase (ALT)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("U/L"), null,
            [En("ALT"), En("Alanine aminotransferase"), En("SGPT"), Cs("ALT"), Cs("Alaninaminotransferáza"), Ru("АЛТ"), Ru("Аланинаминотрансфераза")]),
        new(new LoincCode("1920-8"), "Aspartate Aminotransferase (AST)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("U/L"), null,
            [En("AST"), En("Aspartate aminotransferase"), En("SGOT"), Cs("AST"), Cs("Aspartátaminotransferáza"), Ru("АСТ"), Ru("Аспартатаминотрансфераза")]),
        new(new LoincCode("2324-2"), "Gamma-Glutamyl Transferase (GGT)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("U/L"), null,
            [En("GGT"), En("Gamma-glutamyl transferase"), En("Gamma GT"), Cs("GGT"), Cs("GMT"), Cs("Gamaglutamyltransferáza"), Ru("ГГТ"), Ru("Гамма-ГТ"), Ru("Гамма-глутамилтрансфераза")]),
        new(new LoincCode("6768-6"), "Alkaline Phosphatase (ALP)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("U/L"), null,
            [En("ALP"), En("Alkaline phosphatase"), Cs("ALP"), Cs("Alkalická fosfatáza"), Ru("Щелочная фосфатаза"), Ru("ЩФ")]),
        new(new LoincCode("2093-3"), "Total Cholesterol", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 386.65m,
            [En("Total cholesterol"), En("Cholesterol"), En("CHOL"), Cs("Cholesterol celkový"), Cs("Cholesterol"), Cs("CHOL"), Cs("TCHOL"), Ru("Холестерин общий"), Ru("Общий холестерин"), Ru("Холестерин")]),
        new(new LoincCode("13457-7"), "LDL Cholesterol", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 386.65m,
            [En("LDL cholesterol"), En("LDL-C"), En("LDL"), Cs("LDL cholesterol"), Cs("LDL-cholesterol"), Cs("LDL"), Ru("Холестерин ЛПНП"), Ru("ЛПНП")]),
        new(new LoincCode("2085-9"), "HDL Cholesterol", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 386.65m,
            [En("HDL cholesterol"), En("HDL-C"), En("HDL"), Cs("HDL cholesterol"), Cs("HDL-cholesterol"), Cs("HDL"), Ru("Холестерин ЛПВП"), Ru("ЛПВП")]),
        new(new LoincCode("43396-1"), "Non-HDL Cholesterol", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 386.65m,
            [En("Non-HDL cholesterol"), En("Non-HDL-C"), En("Non-HDL"), Cs("Non-HDL cholesterol"), Cs("non-HDL"), Ru("Не-ЛПВП холестерин"), Ru("Холестерин не-ЛПВП")]),
        new(new LoincCode("2571-8"), "Triglycerides", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 885.70m,
            [En("Triglycerides"), En("TG"), En("TAG"), En("TRIG"), Cs("Triacylglyceroly"), Cs("Triglyceridy"), Cs("TAG"), Cs("TG"), Ru("Триглицериды")]),
        new(new LoincCode("10835-7"), "Lipoprotein(a)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("nmol/L"), null,
            [En("Lipoprotein(a)"), En("Lp(a)"), En("LPA"), En("Lipoprotein (a)"), Cs("Lipoprotein (a)"), Cs("Lp(a)"), Cs("LPA"), Ru("Липопротеин (а)"), Ru("Липопротеин (a)"), Ru("Лп(а)")]),
        new(new LoincCode("1989-3"), "25-Hydroxyvitamin D", SpecimenMatrix.SerumOrPlasma, new UcumUnit("nmol/L"), 400.64m,
            [En("Vitamin D"), En("VITD"), En("VIT D"), En("VIT-D"), En("25-OH Vitamin D"), En("25-hydroxyvitamin D"), En("25(OH)D"), Cs("Vitamin D"), Cs("VITD"), Cs("VIT D"), Cs("25-OH vitamin D"), Cs("25-OH-D"), Cs("D25"), Cs("Kalcidiol"), Ru("Витамин D"), Ru("25-ОН витамин D"), Ru("25(OH)D")]),
        new(new LoincCode("1988-5"), "C-Reactive Protein (CRP)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mg/L"), null,
            [En("CRP"), En("C-reactive protein"), Cs("CRP"), Cs("C-reaktivní protein"), Ru("СРБ"), Ru("С-реактивный белок")]),
        new(new LoincCode("3016-3"), "Thyroid Stimulating Hormone (TSH)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mIU/L"), null,
            [En("TSH"), En("Thyroid stimulating hormone"), En("Thyrotropin"), Cs("TSH"), Cs("Thyrotropin"), Ru("ТТГ"), Ru("Тиреотропный гормон")]),
        new(new LoincCode("3024-7"), "Free Thyroxine (fT4)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("pmol/L"), 776.87m,
            [En("Free T4"), En("fT4"), Cs("Volný T4"), Cs("fT4"), Ru("Свободный Т4"), Ru("СТ4")]),
        new(new LoincCode("3051-0"), "Free Triiodothyronine (fT3)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("pmol/L"), 650.97m,
            [En("Free T3"), En("fT3"), Cs("Volný T3"), Cs("fT3"), Ru("Свободный Т3"), Ru("СТ3")]),
        new(new LoincCode("2276-4"), "Ferritin", SpecimenMatrix.SerumOrPlasma, new UcumUnit("ug/L"), null,
            [En("Ferritin"), Cs("Ferritin"), Cs("Feritin"), Ru("Ферритин")]),
    ];

    private static AnalyteDefinition[] BuildHematologyUrineStoolAnalytes() =>
    [
        new(new LoincCode("6690-2"), "Leukocytes (WBC)", SpecimenMatrix.WholeBlood, new UcumUnit("10*9/L"), null,
            [En("WBC"), En("White blood cells"), En("Leukocytes"), Cs("Leukocyty"), Cs("WBC"), Cs("LEU"), Ru("Лейкоциты")]),
        new(new LoincCode("789-8"), "Erythrocytes (RBC)", SpecimenMatrix.WholeBlood, new UcumUnit("10*12/L"), null,
            [En("RBC"), En("Red blood cells"), En("Erythrocytes"), Cs("Erytrocyty"), Cs("RBC"), Cs("ERY"), Ru("Эритроциты")]),
        new(new LoincCode("718-7"), "Hemoglobin", SpecimenMatrix.WholeBlood, new UcumUnit("g/L"), null,
            [En("Hemoglobin"), En("HGB"), En("Hb"), Cs("Hemoglobin"), Cs("HGB"), Cs("HB"), Cs("Hb"), Ru("Гемоглобин")]),
        new(new LoincCode("4544-3"), "Hematocrit", SpecimenMatrix.WholeBlood, new UcumUnit("%"), null,
            [En("Hematocrit"), En("HCT"), Cs("Hematokrit"), Cs("HCT"), Ru("Гематокрит")]),
        new(new LoincCode("787-2"), "Mean Corpuscular Volume (MCV)", SpecimenMatrix.WholeBlood, new UcumUnit("fL"), null,
            [En("MCV"), En("Mean corpuscular volume"), Cs("MCV"), Cs("Střední objem erytrocytu"), Ru("Средний объем эритроцита"), Ru("MCV")]),
        new(new LoincCode("777-3"), "Platelets", SpecimenMatrix.WholeBlood, new UcumUnit("10*9/L"), null,
            [En("Platelets"), En("PLT"), En("Thrombocytes"), Cs("Trombocyty"), Cs("PLT"), Cs("TRO"), Cs("TROMB"), Ru("Тромбоциты")]),
        new(new LoincCode("751-8"), "Neutrophils Absolute", SpecimenMatrix.WholeBlood, new UcumUnit("10*9/L"), null,
            [En("Neutrophils"), En("Absolute neutrophil count"), En("ANC"), Cs("Neutrofily"), Cs("Neutrofily abs"), Ru("Нейтрофилы"), Ru("Абсолютные нейтрофилы")]),
        new(new LoincCode("731-0"), "Lymphocytes Absolute", SpecimenMatrix.WholeBlood, new UcumUnit("10*9/L"), null,
            [En("Lymphocytes"), En("Absolute lymphocyte count"), Cs("Lymfocyty"), Cs("Lymfocyty abs"), Ru("Лимфоциты")]),
        new(new LoincCode("14959-1"), "Urine Albumin-to-Creatinine Ratio (ACR)", SpecimenMatrix.UrineSpot, new UcumUnit("mg/mmol"), null,
            [En("Urine ACR"), En("Albumin/creatinine ratio"), En("ACR"), En("UACR"), En("U-ACR"), Cs("ACR"), Cs("U-ACR"), Cs("Poměr albumin/kreatinin v moči"), Cs("Albumin/kreatinin v moči"), Ru("Альбумин-креатининовое соотношение"), Ru("АКС мочи")]),
        new(new LoincCode("31017-7"), "Tissue Transglutaminase IgA (anti-tTG IgA)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("U/mL"), null,
            [En("anti-tTG IgA"), En("Tissue transglutaminase IgA"), En("tTG-IgA"), Cs("anti-tTG IgA"), Cs("a-tTG IgA"), Cs("Protilátky proti tkáňové transglutamináze IgA"), Ru("Антитела к тканевой трансглутаминазе IgA"), Ru("анти-tTG IgA")]),
        new(new LoincCode("38445-3"), "Fecal Calprotectin", SpecimenMatrix.Stool, new UcumUnit("ug/g"), null,
            [En("Fecal calprotectin"), En("Calprotectin"), Cs("Kalprotektin ve stolici"), Cs("Kalprotektin"), Ru("Фекальный кальпротектин"), Ru("Кальпротектин в кале"), Ru("Кальпротектин")]),
        new(new LoincCode("25907-7"), "Fecal Pancreatic Elastase-1", SpecimenMatrix.Stool, new UcumUnit("ug/g"), null,
            [En("Fecal elastase"), En("Pancreatic elastase"), En("Fecal elastase-1"), Cs("Pankreatická elastáza ve stolici"), Cs("Elastáza ve stolici"), Cs("Elastáza 1"), Ru("Панкреатическая эластаза"), Ru("Фекальная эластаза"), Ru("Эластаза кала")]),
        new(new LoincCode("2777-1"), "Inorganic Phosphate", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 94.97m,
            [En("Phosphate"), En("Phosphorus"), Cs("Fosfor"), Cs("Fosfáty"), Ru("Фосфор"), Ru("Фосфаты")]),
        new(new LoincCode("17861-6"), "Total Calcium", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 40.08m,
            [En("Calcium"), Cs("Vápník"), Cs("Ca"), Ru("Кальций")]),
        new(new LoincCode("19123-9"), "Magnesium", SpecimenMatrix.SerumOrPlasma, new UcumUnit("mmol/L"), 24.31m,
            [En("Magnesium"), Cs("Hořčík"), Cs("Mg"), Ru("Магний")]),
        new(new LoincCode("2157-6"), "Creatine Kinase (CK)", SpecimenMatrix.SerumOrPlasma, new UcumUnit("U/L"), null,
            [En("Creatine kinase"), En("CK"), En("CPK"), Cs("Kreatinkináza"), Cs("CK"), Ru("Креатинкиназа"), Ru("КФК")]),
        new(new LoincCode("10839-9"), "Cardiac Troponin I", SpecimenMatrix.SerumOrPlasma, new UcumUnit("ng/L"), null,
            [En("Troponin I"), En("hs-Troponin I"), Cs("Troponin I"), Ru("Тропонин I")]),
    ];

    private static IReadOnlyList<MedicationDefinition> BuildMedicationDefinitions() =>
    [
        new(new RxCui("1514"), "6SO6U10H04", "Biotin", MedicationItemCategory.Supplement, 72m,
            ["biotin_immunoassay"],
            [En("Biotin"), En("Vitamin B7"), En("Vitamin H"), Cs("Biotin"), Cs("Vitamín B7"), Ru("Биотин"), Ru("Витамин B7")]),
        new(new RxCui("41493"), "M01AC06", "Meloxicam", MedicationItemCategory.PrescriptionMedication, 100m,
            ["nsaid_nociceptive_masking", "nsaid_renal_gfr_reduction", "nsaid_gi_mucosal_injury"],
            [En("Meloxicam"), En("Mobic"), Cs("Meloxikam"), Cs("Movalis"), Cs("Recoxa"), Ru("Мелоксикам"), Ru("Мовалис")]),
        new(new RxCui("5640"), "M01AE01", "Ibuprofen", MedicationItemCategory.OtcMedication, 24m,
            ["nsaid_nociceptive_masking", "nsaid_renal_gfr_reduction", "nsaid_gi_mucosal_injury"],
            [En("Ibuprofen"), En("Advil"), En("Nurofen"), Cs("Ibuprofen"), Cs("Ibalgin"), Cs("Brufen"), Ru("Ибупрофен"), Ru("Нурофен")]),
        new(new RxCui("7258"), "M01AE02", "Naproxen", MedicationItemCategory.OtcMedication, 72m,
            ["nsaid_nociceptive_masking", "nsaid_renal_gfr_reduction"],
            [En("Naproxen"), Cs("Naproxen"), Cs("Nalgesin"), Ru("Напроксен"), Ru("Налгезин")]),
        new(new RxCui("3355"), "M01AB05", "Diclofenac", MedicationItemCategory.PrescriptionMedication, 24m,
            ["nsaid_nociceptive_masking", "nsaid_hepatotoxicity_transaminases"],
            [En("Diclofenac"), En("Voltaren"), Cs("Diklofenak"), Cs("Voltaren"), Ru("Диклофенак"), Ru("Вольтарен")]),
        new(new RxCui("10689"), "0I8Y3P32UF", "Berberine", MedicationItemCategory.Supplement, 48m,
            ["berberine_cyp2d6_cyp3a4_inhibition", "glycemic_lowering_agent", "gi_motility_alteration"],
            [En("Berberine"), En("Berberine HCl"), Cs("Berberin"), Cs("Berberin HCl"), Ru("Берберин")]),
        new(new RxCui("6922"), "D11AX01", "Minoxidil", MedicationItemCategory.OtcMedication, 96m,
            ["minoxidil_reflex_tachycardia_hypotension"],
            [En("Minoxidil"), En("Rogaine"), En("Regaine"), Cs("Minoxidil"), Cs("Minorga"), Cs("Belohair"), Ru("Миноксидил"), Ru("Регейн")]),
        new(new RxCui("18602"), "D10AX03", "Azelaic Acid", MedicationItemCategory.OtcMedication, 24m,
            ["topical_keratolytic_minimal_systemic"],
            [En("Azelaic acid"), En("Skinoren"), En("Finacea"), Cs("Kyselina azelaová"), Cs("Skinoren"), Ru("Азелаиновая кислота"), Ru("Скинорен"), Ru("Азелик")]),
        new(new RxCui("8928"), "A06AC01", "Psyllium", MedicationItemCategory.Supplement, 24m,
            ["oral_drug_absorption_delay_2h_spacing"],
            [En("Psyllium"), En("Psyllium husk"), En("Ispaghula"), Cs("Psyllium"), Cs("Jitrocel indický"), Ru("Псиллиум"), Ru("Шелуха подорожника")]),
        new(new RxCui("29046"), "MU72812GK0", "Creatine Monohydrate", MedicationItemCategory.Supplement, 168m,
            ["creatine_serum_creatinine"],
            [En("Creatine"), En("Creatine monohydrate"), Cs("Kreatin"), Cs("Kreatin monohydrát"), Ru("Креатин"), Ru("Креатин моногидрат")]),
        new(new RxCui("10582"), "H03AA01", "Levothyroxine", MedicationItemCategory.PrescriptionMedication, 168m,
            ["thyroid_hormone_replacement_timing"],
            [En("Levothyroxine"), En("Euthyrox"), En("Synthroid"), Cs("Levothyroxin"), Cs("Euthyrox"), Cs("Letrox"), Ru("Левотироксин"), Ru("Эутирокс"), Ru("L-тироксин")]),
        new(new RxCui("6809"), "A10BA02", "Metformin", MedicationItemCategory.PrescriptionMedication, 48m,
            ["metformin_b12_depletion", "glycemic_lowering_agent"],
            [En("Metformin"), En("Glucophage"), Cs("Metformin"), Cs("Siofor"), Cs("Stadamet"), Ru("Метформин"), Ru("Глюкофаж"), Ru("Сиофор")]),
        new(new RxCui("161"), "N02BE01", "Acetaminophen", MedicationItemCategory.OtcMedication, 24m,
            ["hepatotoxicity_high_dose_transaminases"],
            [En("Acetaminophen"), En("Paracetamol"), En("Tylenol"), Cs("Paracetamol"), Cs("Paralen"), Ru("Парацетамол"), Ru("Панадол")]),
        new(new RxCui("2418"), "A11CC05", "Cholecalciferol", MedicationItemCategory.Supplement, 336m,
            [],
            [En("Cholecalciferol"), En("Vitamin D3"), Cs("Cholekalciferol"), Cs("Vigantol"), Cs("Vitamín D3"), Ru("Колекальциферол"), Ru("Витамин D3"), Ru("Аквадетрим")]),
        new(new RxCui("83367"), "C10AA05", "Atorvastatin", MedicationItemCategory.PrescriptionMedication, 72m,
            ["statin_ck_transaminase_elevation"],
            [En("Atorvastatin"), En("Lipitor"), Cs("Atorvastatin"), Cs("Tulip"), Cs("Sortis"), Ru("Аторвастатин"), Ru("Липримар")]),
        new(new RxCui("301542"), "C10AA07", "Rosuvastatin", MedicationItemCategory.PrescriptionMedication, 96m,
            ["statin_ck_transaminase_elevation"],
            [En("Rosuvastatin"), En("Crestor"), Cs("Rosuvastatin"), Cs("Rosucard"), Ru("Розувастатин"), Ru("Крестор")]),
        new(new RxCui("6918"), "C07AB02", "Metoprolol", MedicationItemCategory.PrescriptionMedication, 36m,
            ["beta_blocker_blunted_hr"],
            [En("Metoprolol"), Cs("Metoprolol"), Cs("Betaloc"), Ru("Метопролол"), Ru("Беталок")]),
        new(new RxCui("274783"), "A10AE04", "Insulin Glargine", MedicationItemCategory.PrescriptionMedication, 36m,
            ["insulin_hypoglycemia_risk"],
            [En("Insulin glargine"), En("Lantus"), En("Toujeo"), Cs("Inzulin glargin"), Cs("Lantus"), Ru("Инсулин гларгин"), Ru("Лантус")]),
        new(new RxCui("2551"), "J01MA02", "Ciprofloxacin", MedicationItemCategory.PrescriptionMedication, 72m,
            ["fluoroquinolone_tendon_rupture_risk"],
            [En("Ciprofloxacin"), Cs("Ciprofloxacin"), Cs("Ciplox"), Ru("Ципрофлоксацин"), Ru("Ципролет")]),
    ];
}
