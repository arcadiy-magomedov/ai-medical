using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using AiMedical.Domain.Ingestion;
using AiMedical.Storage.Repositories;

namespace AiMedical.Storage.Ingestion;

/// <summary>
/// Deterministic multilingual (<c>EN</c>, <c>RU</c>, <c>CS</c>) table rule extractor ported from
/// <c>mirobody/collect/files/services/table_indicators.py</c> (<c>SPEC-10</c> Section 2).
/// Maps columns strictly by header semantics (never positional guessing), splits dual-column panels and <c>120/80</c> BP pairs,
/// filters admin/footer rows, and frames leftover clinical prose with <c>RemainderNote</c>.
/// </summary>
public static partial class TableRuleExtractor
{
    /// <summary>
    /// Explicit framing header prepended to unparsed clinical prose so downstream extractors do not drop it.
    /// </summary>
    public const string RemainderProseHeader = "[Remaining clinical prose outside structured tables:]";

    private static readonly FrozenSet<string> _nameHeaders = BuildSet(
    [
        "analyte", "test", "tests", "testname", "testitem", "item", "items", "parameter", "name", "indicator", "component", "observation", "metric", "investigation",
        "показатель", "наименование", "исследование", "тест", "название", "параметр", "анализ", "видмисследования", "наименованиеисследования",
        "název", "nazev", "vyšetření", "vysetreni", "parametr", "položka", "polozka", "ukazatel", "stanovení", "stanoveni",
    ]);

    private static readonly FrozenSet<string> _valueHeaders = BuildSet(
    [
        "result", "results", "value", "measured", "measuredvalue", "inrange", "finding",
        "результат", "значение", "результаты", "измерение",
        "výsledek", "vysledek", "hodnota", "naměřeno", "namereno",
    ]);

    private static readonly FrozenSet<string> _outOfRangeHeaders = BuildSet(
        ["outofrange", "вненормы", "mimo", "mimomeze"]);

    private static readonly FrozenSet<string> _unitHeaders = BuildSet(
    [
        "unit", "units", "uom",
        "едизм", "ед", "единицы", "единицаизмерения", "единицыизмерения",
        "jednotka", "jednotky",
    ]);

    private static readonly FrozenSet<string> _refHeaders = BuildSet(
    [
        "reference", "referencerange", "referenceinterval", "range", "ref", "refrange", "normalrange", "limits",
        "референс", "референсныезначения", "норма", "референсныйинтервал", "границынормы",
        "meze", "referenčnímeze", "referencnimeze", "norma", "rozmezí", "rozmezi",
    ]);

    private static readonly FrozenSet<string> _flagHeaders = BuildSet(
    [
        "flag", "flags", "status", "abnormal", "evaluation",
        "флаг", "отметка", "статус", "оценка",
        "hodnocení", "hodnoceni", "příznak", "priznak",
    ]);

    private static readonly FrozenSet<string> _adminRowLabels = BuildSet(
    [
        "patient", "patientname", "sex", "gender", "age", "dob", "dateofbirth", "birthdate", "mrn", "barcode",
        "physician", "doctor", "orderedby", "verifiedby", "approvedby", "reviewedby", "technician", "phone", "address", "page",
        "пациент", "фио", "пол", "возраст", "датарождения", "врач", "проверил", "утвердил", "телефон", "адрес", "страница", "заказ",
        "pacient", "jméno", "jmeno", "pohlaví", "pohlavi", "věk", "vek", "datumnarození", "datumnarozeni", "rodnéčíslo", "rodnecislo", "lékař", "lekar", "schválil", "schvalil", "strana",
    ]);

    private static readonly FrozenSet<string> _proseSectionLabels = BuildSet(
    [
        "conclusion", "impression", "findings", "comment", "remarks", "diagnosis", "recommendation",
        "заключение", "комментарий", "выводы", "диагноз", "рекомендации", "описание",
        "závěr", "zaver", "nález", "nalez", "doporučení", "doporuceni", "komentář", "komentar",
    ]);

    /// <summary>
    /// Extracts structured readings, specimen date, and leftover clinical prose from page text or HTML/Markdown tables.
    /// </summary>
    /// <param name="pageText">Single-page or multi-line document text.</param>
    /// <param name="pageNumber">1-based page number.</param>
    /// <returns>Deterministic <see cref="TableRuleExtractionResult"/>.</returns>
    public static TableRuleExtractionResult ExtractPage(string pageText, int pageNumber = 1)
    {
        ArgumentNullException.ThrowIfNull(pageText);
        DateOnly? specimenDate = TryExtractSpecimenDate(pageText);
        List<string[]> rows = TokenizeLinesAndHtmlTables(pageText, out List<string> nonGridLines);

        List<TableExtractedReadingDraft> readings = [];
        List<string> leftoverProse = [.. nonGridLines];
        ColumnLayout? activeLayout = null;
        string currentPanel = string.Empty;
        int rowIndex = 0;

        foreach (string[] cells in rows)
        {
            ProcessGridRow(cells, pageNumber, ref rowIndex, ref currentPanel, ref activeLayout, readings, leftoverProse);
        }

        string remainder = leftoverProse.Count > 0
            ? $"{RemainderProseHeader}\n{string.Join('\n', leftoverProse)}"
            : string.Empty;

        return new TableRuleExtractionResult(readings, specimenDate, remainder);
    }

    private static void ProcessGridRow(
        string[] cells,
        int pageNumber,
        ref int rowIndex,
        ref string currentPanel,
        ref ColumnLayout? activeLayout,
        List<TableExtractedReadingDraft> readings,
        List<string> leftoverProse)
    {
        if (cells.Length == 0 || cells.All(string.IsNullOrWhiteSpace))
        {
            return;
        }

        if (cells.Length == 1)
        {
            ClassifySingleCellLine(cells[0].Trim(), ref currentPanel, leftoverProse);
            return;
        }

        if (TryMapHeaderLayout(cells, out ColumnLayout mapped))
        {
            activeLayout = mapped;
            return;
        }

        string firstFold = FoldHeaderToken(cells[0]);
        if (_adminRowLabels.Contains(firstFold) || PageFooterRegex().IsMatch(string.Join(' ', cells)))
        {
            return;
        }

        if (_proseSectionLabels.Contains(firstFold))
        {
            leftoverProse.Add(string.Join(": ", cells.Where(static c => !string.IsNullOrWhiteSpace(c))));
            return;
        }

        if (activeLayout is { } layout && TryExtractWithLayout(cells, layout, pageNumber, ref rowIndex, currentPanel, readings))
        {
            return;
        }

        if (TryExtractHeaderlessLabRow(cells, pageNumber, ref rowIndex, currentPanel, readings))
        {
            return;
        }

        leftoverProse.Add(string.Join(' ', cells.Where(static c => !string.IsNullOrWhiteSpace(c))));
    }

    private static void ClassifySingleCellLine(string line, ref string currentPanel, List<string> leftoverProse)
    {
        if (PageFooterRegex().IsMatch(line))
        {
            return;
        }

        if (line.Length <= 48 && !HasDigitRegex().IsMatch(line) && !line.EndsWith('.'))
        {
            currentPanel = line.TrimEnd(':');
            return;
        }

        leftoverProse.Add(line);
    }

    private static bool TryMapHeaderLayout(string[] cells, out ColumnLayout layout)
    {
        List<int> nameCols = [];
        List<int> valCols = [];
        List<int> outCols = [];
        List<int> unitCols = [];
        List<int> refCols = [];
        List<int> flagCols = [];

        for (int i = 0; i < cells.Length; i++)
        {
            string key = FoldHeaderToken(cells[i]);
            if (_nameHeaders.Contains(key))
            {
                nameCols.Add(i);
            }
            else if (_valueHeaders.Contains(key))
            {
                valCols.Add(i);
            }
            else if (_outOfRangeHeaders.Contains(key))
            {
                outCols.Add(i);
            }
            else if (_unitHeaders.Contains(key))
            {
                unitCols.Add(i);
            }
            else if (_refHeaders.Contains(key))
            {
                refCols.Add(i);
            }
            else if (_flagHeaders.Contains(key))
            {
                flagCols.Add(i);
            }
        }

        if (nameCols.Count == 0 || valCols.Count == 0)
        {
            layout = default;
            return false;
        }

        List<PanelSlice> slices = [];
        for (int s = 0; s < nameCols.Count && s < valCols.Count; s++)
        {
            int nextBound = s + 1 < nameCols.Count ? nameCols[s + 1] : cells.Length;
            int nCol = nameCols[s];
            int vCol = valCols[s];
            int? oCol = outCols.FirstOrDefaultInRange(vCol + 1, nextBound);
            int? uCol = unitCols.FirstOrDefaultInRange(nCol + 1, nextBound);
            int? rCol = refCols.FirstOrDefaultInRange(nCol + 1, nextBound);
            int? fCol = flagCols.FirstOrDefaultInRange(nCol + 1, nextBound);
            slices.Add(new PanelSlice(nCol, vCol, oCol, uCol, rCol, fCol));
        }

        layout = new ColumnLayout(slices);
        return true;
    }

    private static bool TryExtractWithLayout(
        string[] cells,
        ColumnLayout layout,
        int pageNumber,
        ref int rowIndex,
        string panel,
        List<TableExtractedReadingDraft> sink)
    {
        bool any = false;
        foreach (PanelSlice slice in layout.Slices)
        {
            string name = GetCell(cells, slice.NameCol);
            string val = GetCell(cells, slice.ValueCol);
            if (string.IsNullOrWhiteSpace(val) && slice.OutCol is int oCol)
            {
                val = GetCell(cells, oCol);
            }

            string unit = slice.UnitCol is int uCol ? GetCell(cells, uCol) : string.Empty;
            string refR = slice.RefCol is int rCol ? GetCell(cells, rCol) : string.Empty;
            string flag = slice.FlagCol is int fCol ? GetCell(cells, fCol) : string.Empty;

            if (TryEmitValidatedReading(name, val, unit, refR, flag, pageNumber, ref rowIndex, panel, sink))
            {
                any = true;
            }
        }

        return any;
    }

    private static bool TryExtractHeaderlessLabRow(
        string[] cells,
        int pageNumber,
        ref int rowIndex,
        string panel,
        List<TableExtractedReadingDraft> sink)
    {
        if (cells.Length < 2 || cells.Length > 6)
        {
            return false;
        }

        string name = cells[0].Trim();
        string val = cells[1].Trim();
        string unit = cells.Length >= 3 ? cells[2].Trim() : string.Empty;
        string refR = cells.Length >= 4 ? cells[3].Trim() : string.Empty;
        string flag = cells.Length >= 5 ? cells[4].Trim() : string.Empty;
        return TryEmitValidatedReading(name, val, unit, refR, flag, pageNumber, ref rowIndex, panel, sink);
    }

    private static bool TryEmitValidatedReading(
        string rawName,
        string rawVal,
        string rawUnit,
        string rawRef,
        string rawFlag,
        int pageNumber,
        ref int rowIndex,
        string panel,
        List<TableExtractedReadingDraft> sink)
    {
        string name = rawName.Trim();
        if (name.Length == 0 || _adminRowLabels.Contains(FoldHeaderToken(name)) || _proseSectionLabels.Contains(FoldHeaderToken(name)))
        {
            return false;
        }

        (string cleanVal, string trailingFlag) = StripTrailingFlag(rawVal.Trim());
        string flag = string.IsNullOrWhiteSpace(rawFlag) ? trailingFlag : rawFlag.Trim();

        Match bp = BloodPressureValueRegex().Match(cleanVal);
        if (bp.Success && BloodPressureNameRegex().IsMatch(name))
        {
            string u = string.IsNullOrWhiteSpace(rawUnit) ? "mm[Hg]" : rawUnit.Trim();
            sink.Add(new TableExtractedReadingDraft(pageNumber, rowIndex++, panel, "Systolic blood pressure", bp.Groups["sys"].Value, u, string.Empty, flag, SplitFromBloodPressurePair: true));
            sink.Add(new TableExtractedReadingDraft(pageNumber, rowIndex++, panel, "Diastolic blood pressure", bp.Groups["dia"].Value, u, string.Empty, flag, SplitFromBloodPressurePair: true));
            return true;
        }

        if (!LooksLikeReadingValue(cleanVal))
        {
            return false;
        }

        sink.Add(new TableExtractedReadingDraft(pageNumber, rowIndex++, panel, name, cleanVal, rawUnit.Trim(), rawRef.Trim(), flag));
        return true;
    }

    private static (string CleanVal, string Flag) StripTrailingFlag(string val)
    {
        if (val.EndsWith('↑'))
        {
            return (val.TrimEnd('↑', ' '), "H");
        }

        if (val.EndsWith('↓'))
        {
            return (val.TrimEnd('↓', ' '), "L");
        }

        Match m = SpaceSeparatedFlagSuffixRegex().Match(val);
        if (m.Success)
        {
            return (m.Groups["v"].Value.Trim(), m.Groups["f"].Value.ToUpperInvariant());
        }

        return (val, string.Empty);
    }

    private static bool LooksLikeReadingValue(string v) =>
        v.Length > 0 && (NumericOrBoundValueRegex().IsMatch(v) || QualitativeLabWordRegex().IsMatch(v));

    private static List<string[]> TokenizeLinesAndHtmlTables(string text, out List<string> nonGridLines)
    {
        nonGridLines = [];
        List<string[]> rows = [];

        if (text.Contains("<tr", StringComparison.OrdinalIgnoreCase))
        {
            foreach (Match tr in HtmlRowRegex().Matches(text))
            {
                List<string> cells = [];
                foreach (Match td in HtmlCellRegex().Matches(tr.Groups["body"].Value))
                {
                    string stripped = WebUtility.HtmlDecode(HtmlTagRegex().Replace(td.Groups["cell"].Value, " ")).Trim();
                    cells.Add(stripped);
                }

                if (cells.Count > 0)
                {
                    rows.Add([.. cells]);
                }
            }

            string outsideHtml = HtmlTableBlockRegex().Replace(text, "\n");
            CollectDelimitedOrPlainLines(outsideHtml, rows, nonGridLines);
            return rows;
        }

        CollectDelimitedOrPlainLines(text, rows, nonGridLines);
        return rows;
    }

    private static void CollectDelimitedOrPlainLines(string text, List<string[]> rows, List<string> nonGridLines)
    {
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || MarkdownDividerRegex().IsMatch(line))
            {
                continue;
            }

            if (line.Contains('|', StringComparison.Ordinal))
            {
                string trimmedPipe = line.Trim('|');
                rows.Add([.. trimmedPipe.Split('|').Select(static s => s.Trim())]);
            }
            else if (line.Contains('\t', StringComparison.Ordinal))
            {
                rows.Add([.. line.Split('\t').Select(static s => s.Trim())]);
            }
            else if (MultiSpaceColumnSplitRegex().IsMatch(line))
            {
                rows.Add([.. MultiSpaceColumnSplitRegex().Split(line).Select(static s => s.Trim())]);
            }
            else
            {
                nonGridLines.Add(line);
            }
        }
    }

    private static DateOnly? TryExtractSpecimenDate(string text)
    {
        foreach (Match m in LabelledSpecimenDateRegex().Matches(text))
        {
            int idx = m.Index;
            string prefix = idx > 0 ? text[Math.Max(0, idx - 28)..idx] : string.Empty;
            if (BirthLabelPrefixRegex().IsMatch(prefix))
            {
                continue;
            }

            if (TryParseDateGroup(m.Groups["d"].Value, out DateOnly parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static bool TryParseDateGroup(string raw, out DateOnly date)
    {
        string norm = raw.Replace(" ", string.Empty, StringComparison.Ordinal);
        string[] formats = ["yyyy-MM-dd", "dd.MM.yyyy", "d.M.yyyy", "yyyy/MM/dd"];
        return DateOnly.TryParseExact(norm, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static string FoldHeaderToken(string raw)
    {
        StringBuilder sb = new(raw.Length);
        foreach (char ch in raw.Where(char.IsLetterOrDigit))
        {
            sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }

    private static FrozenSet<string> BuildSet(string[] items) =>
        items.Select(SqliteMedicalVaultRepository.ToLowerKey).ToFrozenSet(StringComparer.Ordinal);

    private static string GetCell(string[] cells, int idx) =>
        idx >= 0 && idx < cells.Length ? cells[idx].Trim() : string.Empty;

    private static int? FirstOrDefaultInRange(this List<int> indices, int minInclusive, int maxExclusive)
    {
        int idx = indices.FindIndex(ix => ix >= minInclusive && ix < maxExclusive);
        return idx >= 0 ? indices[idx] : null;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PanelSlice(int NameCol, int ValueCol, int? OutCol, int? UnitCol, int? RefCol, int? FlagCol);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ColumnLayout(List<PanelSlice> Slices);

    [GeneratedRegex(@"\b(?:page|страница|strana)\s+\d+\s*(?:of|из|z|/)\s*\d+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PageFooterRegex();

    [GeneratedRegex(@"\d", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HasDigitRegex();

    [GeneratedRegex(@"^(?<sys>\d{2,3})\s*/\s*(?<dia>\d{2,3})$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BloodPressureValueRegex();

    [GeneratedRegex(@"(?:blood\s*pressure|\bbp\b|артериальное\s*давление|\bад\b|давление|krevn[ií]\s*tlak|\btlak\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BloodPressureNameRegex();

    [GeneratedRegex(@"^(?<v>.+?)\s+(?<f>HH|LL|H|L)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SpaceSeparatedFlagSuffixRegex();

    [GeneratedRegex(@"^(?:[<>≤≥]=?)?\s*[-+]?\d+(?:[\.,]\d+)?$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NumericOrBoundValueRegex();

    [GeneratedRegex(@"^(?:negative|positive|reactive|non[-\s]?reactive|detected|not\s+detected|trace|[1-4]\+|\+{1,4}|отрицательн\p{L}*|положительн\p{L}*|не\s+обнаружен\p{L}*|обнаружен\p{L}*|negativn[ií]|pozitivn[ií])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex QualitativeLabWordRegex();

    [GeneratedRegex(@"<tr\b[^>]*>(?<body>.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlRowRegex();

    [GeneratedRegex(@"<t[dh]\b[^>]*>(?<cell>.*?)</t[dh]>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlCellRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"<table\b[^>]*>.*?</table>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlTableBlockRegex();

    [GeneratedRegex(@"^[\|\s:\-]{3,}$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MarkdownDividerRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MultiSpaceColumnSplitRegex();

    [GeneratedRegex(@"(?:collected|collection\s*date|specimen\s*date|report\s*date|дата\s*(?:взятия|сбора|исследования)|odb[eě]r|datum\s*odb[eě]ru)\s*[:=]?\s*(?<d>\d{4}-\d{2}-\d{2}|\d{1,2}\.\s*\d{1,2}\.\s*\d{4}|\d{4}/\d{2}/\d{2})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LabelledSpecimenDateRegex();

    [GeneratedRegex(@"(?:birth|dob|born|рождения|narozen)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BirthLabelPrefixRegex();
}
