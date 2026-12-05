using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Standardization;

namespace AiMedical.ClinicalEngine.Standardization;

/// <summary>
/// Pure 8-stage offline standardization engine ported from <c>mirobody/standardize</c> and <c>mirobody/engine/resolver.py</c> (<c>SPEC-09</c>).
/// Preserves verbatim text, resolves <c>LOINC 2.83</c> and <c>ICPC-3</c> lexically with unit/specimen/timing disambiguation,
/// switches mass/molar sibling codes, unifies <c>series_id</c> via <see cref="MolarMassBridge"/>, and abstains cleanly rather than guessing.
/// </summary>
public sealed partial class StandardizationEngine : IStandardizationEngine
{
    private readonly TerminologyBundle _bundle;

    /// <summary>
    /// Initializes a new instance of the <see cref="StandardizationEngine"/> class.
    /// </summary>
    /// <param name="bundle">Optional terminology bundle (defaults to <see cref="TerminologyBundle.Default"/>).</param>
    public StandardizationEngine(TerminologyBundle? bundle = null)
    {
        _bundle = bundle ?? TerminologyBundle.Default;
    }

    /// <inheritdoc />
    public string BundleVersion => _bundle.BundleVersion;

    /// <inheritdoc />
    public StandardizedReadingResult Standardize(StandardizationDraftInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        string nameKey = NameKeyFolder.StripReportMarks(input.NameText);
        if (string.IsNullOrEmpty(nameKey))
        {
            return BuildQualityRejected(input, nameKey, "quality:empty_name");
        }

        if (input.LocalDate.HasValue && input.ReferenceToday.HasValue && input.LocalDate.Value > input.ReferenceToday.Value.AddDays(1))
        {
            return BuildQualityRejected(input, nameKey, "quality:future_date");
        }

        if (input.Kind is ObservationKind.Symptom or ObservationKind.Condition)
        {
            return StandardizeSymptomOrConditionInternal(input, nameKey, isCondition: input.Kind == ObservationKind.Condition);
        }

        if (input.Kind == ObservationKind.Note)
        {
            return BuildUncodedResult(input, nameKey, ObservationValueKind.Narrative, string.Empty, null, null, string.Empty, CodingOutcome.Refused, "note:uncoded", "Notes are never coded.", "note_passthrough");
        }

        if (input.LocalDate is null)
        {
            return BuildQualityRejected(input, nameKey, "quality:missing_date");
        }

        (ObservationValueKind valKind, string comparator, decimal? numVal, string? decText, string embeddedUnit) = ParseValueAndUnit(input.ValueText, input.UnitText);
        string ucum = MolarMassBridge.NormalizeToUcum(string.IsNullOrWhiteSpace(input.UnitText) ? embeddedUnit : input.UnitText);

        if (valKind == ObservationValueKind.Quantity && numVal is decimal qVal && string.Equals(ucum, "%", StringComparison.Ordinal) && (qVal < 0m || qVal > 100m))
        {
            return BuildQualityRejected(input, nameKey, "quality:percentage_out_of_bounds");
        }

        (decimal? rawRefLow, decimal? rawRefHigh) = ParseReferenceBounds(input.RefRangeText);
        return ResolveAndCodeMeasurement(input, nameKey, valKind, comparator, numVal, decText, ucum, rawRefLow, rawRefHigh);
    }

    private StandardizedReadingResult StandardizeSymptomOrConditionInternal(
        StandardizationDraftInput input,
        string nameKey,
        bool isCondition)
    {
        var map = isCondition ? _bundle.ConditionPhrases : _bundle.SymptomPhrases;
        string secondary = NameKeyFolder.FoldSecondaryAsciiCyrillic(nameKey);
        string? target = null;
        if (map.TryGetValue(nameKey, out string? t1))
        {
            target = t1;
        }
        else if (map.TryGetValue(secondary, out string? t2))
        {
            target = t2;
        }

        if (string.IsNullOrEmpty(target))
        {
            return BuildUncodedResult(input, nameKey, ObservationValueKind.Nominal, string.Empty, null, null, string.Empty, CodingOutcome.NeedsInput, "icpc3:no-match", "Phrase not in ICPC-3 surface lexicon.", "icpc3_abstain");
        }

        if (target.StartsWith('!'))
        {
            return BuildUncodedResult(input, nameKey, ObservationValueKind.Nominal, string.Empty, null, null, string.Empty, CodingOutcome.Refused, target[1..], $"Refused sentinel '{target}'.", "icpc3_refused");
        }

        string display = _bundle.Icpc3Concepts.TryGetValue(target, out Icpc3ConceptEntry concept) ? concept.PreferredTermEn : target;
        string seriesId = SeriesKeyBuilder.BuildIcpc3SeriesId(target);
        return new StandardizedReadingResult(
            IsQualityAccepted: true,
            QualityRejectionCode: string.Empty,
            NameText: input.NameText,
            NameKey: nameKey,
            ValueKind: ObservationValueKind.Nominal,
            Comparator: string.Empty,
            NumericValue: null,
            ValueDecimalText: null,
            UnitText: input.UnitText,
            NormalizedUcumUnit: string.Empty,
            Outcome: CodingOutcome.Coded,
            CodeSystem: "icpc3",
            CodeValue: target,
            DisplayNameEn: display,
            SeriesId: seriesId,
            MethodEquivalenceKey: "icpc3",
            CanonicalValue: null,
            CanonicalUnitUcum: string.Empty,
            CanonicalRefLow: null,
            CanonicalRefHigh: null,
            ComputedFlag: string.Empty,
            ReasonKind: string.Empty,
            ReasonDetail: string.Empty,
            DecidedByRule: "icpc3_lexical",
            BundleVersion: _bundle.BundleVersion);
    }

    private StandardizedReadingResult ResolveAndCodeMeasurement(
        StandardizationDraftInput input,
        string nameKey,
        ObservationValueKind valKind,
        string comparator,
        decimal? numVal,
        string? decText,
        string ucum,
        decimal? rawRefLow,
        decimal? rawRefHigh)
    {
        if (TryResolveDirectOrSeamMeasurement(input, nameKey, valKind, comparator, numVal, decText, ucum, rawRefLow, rawRefHigh, out StandardizedReadingResult? early))
        {
            return early!;
        }

        string? explicitSpec = NameKeyFolder.ExtractSpecimenHint(nameKey, input.SpecimenText, out string stemWithoutSpec);
        (LoincAxisEntry? hit, string? sentinel) = LookupLexicalCandidate(nameKey, input.SpecimenText);
        if (sentinel is not null)
        {
            return BuildSentinelRefusal(input, nameKey, valKind, comparator, numVal, decText, ucum, sentinel);
        }

        if (hit is null && NameKeyFolder.TrySplitDrawTiming(stemWithoutSpec, out string timedStem, out string timingQualifier))
        {
            (LoincAxisEntry? baseTimed, _) = LookupLexicalCandidate(timedStem, input.SpecimenText);
            if (baseTimed is { } baseAxis)
            {
                LoincAxisEntry? timedSibling = FindTimedSibling(baseAxis, timingQualifier);
                if (timedSibling is null)
                {
                    return BuildUncodedResult(input, nameKey, valKind, comparator, numVal, decText, ucum, CodingOutcome.NeedsInput, "timing", $"No LOINC sibling for draw timing '{timingQualifier}'.", "timing_abstain");
                }

                hit = timedSibling;
            }
        }

        if (hit is null && !string.Equals(stemWithoutSpec, nameKey, StringComparison.Ordinal))
        {
            (hit, sentinel) = LookupLexicalCandidate(stemWithoutSpec, input.SpecimenText);
            if (sentinel is not null)
            {
                return BuildSentinelRefusal(input, nameKey, valKind, comparator, numVal, decText, ucum, sentinel);
            }
        }

        if (hit is not { } matchedAxis)
        {
            return BuildUncodedResult(input, nameKey, valKind, comparator, numVal, decText, ucum, CodingOutcome.NeedsInput, "engine:no-match", "Term not in offline lexical index.", "lexical_miss");
        }

        return FinalizeWithVariantReconciliation(input, nameKey, valKind, comparator, numVal, decText, ucum, rawRefLow, rawRefHigh, matchedAxis, explicitSpec, "lexical_exact");
    }

    private bool TryResolveDirectOrSeamMeasurement(
        StandardizationDraftInput input,
        string nameKey,
        ObservationValueKind valKind,
        string comparator,
        decimal? numVal,
        string? decText,
        string ucum,
        decimal? rawRefLow,
        decimal? rawRefHigh,
        out StandardizedReadingResult? resolved)
    {
        if (input.UserConfirmedAliases is not null
            && (input.UserConfirmedAliases.TryGetValue($"{nameKey}|{ucum}", out string? aliasCode)
                || input.UserConfirmedAliases.TryGetValue($"{nameKey}|", out aliasCode))
            && _bundle.TryGetLoincByCode(aliasCode, out LoincAxisEntry aliasAxis))
        {
            resolved = FinalizeWithVariantReconciliation(input, nameKey, valKind, comparator, numVal, decText, ucum, rawRefLow, rawRefHigh, aliasAxis, explicitSpecimen: null, "user_alias");
            return true;
        }

        string panelFold = NameKeyFolder.FoldKey(input.PanelHeadingText);
        if (panelFold.Length > 0
            && _bundle.PanelTerms.TryGetValue($"{panelFold}|{nameKey}", out string? panelLoinc)
            && _bundle.TryGetLoincByCode(panelLoinc, out LoincAxisEntry panelAxis))
        {
            resolved = FinalizeWithVariantReconciliation(input, nameKey, valKind, comparator, numVal, decText, ucum, rawRefLow, rawRefHigh, panelAxis, explicitSpecimen: null, "panel_term");
            return true;
        }

        if (NameKeyFolder.TrySplitParentheticalSeam(nameKey, out string stemKey, out string innerKey))
        {
            (LoincAxisEntry? stemHit, string? stemSentinel) = LookupLexicalCandidate(stemKey, input.SpecimenText);
            (LoincAxisEntry? innerHit, _) = LookupLexicalCandidate(innerKey, input.SpecimenText);
            if (stemSentinel is not null)
            {
                resolved = BuildSentinelRefusal(input, nameKey, valKind, comparator, numVal, decText, ucum, stemSentinel);
                return true;
            }

            if (stemHit is { } sAxis && innerHit is { } iAxis && !string.Equals(sAxis.AxisAnalyte, iAxis.AxisAnalyte, StringComparison.Ordinal))
            {
                resolved = BuildUncodedResult(input, nameKey, valKind, comparator, numVal, decText, ucum, CodingOutcome.NeedsInput, "name:ambiguous", $"Two distinct analytes in one label: {sAxis.Code} vs {iAxis.Code}.", "seam_conflict");
                return true;
            }

            if (stemHit is { } agreedAxis)
            {
                string? specHint = NameKeyFolder.ExtractSpecimenHint(stemKey, input.SpecimenText, out _);
                resolved = FinalizeWithVariantReconciliation(input, nameKey, valKind, comparator, numVal, decText, ucum, rawRefLow, rawRefHigh, agreedAxis, specHint, "seam_agreed");
                return true;
            }
        }

        resolved = null;
        return false;
    }

    private StandardizedReadingResult FinalizeWithVariantReconciliation(
        StandardizationDraftInput input,
        string nameKey,
        ObservationValueKind valKind,
        string comparator,
        decimal? numVal,
        string? decText,
        string ucum,
        decimal? rawRefLow,
        decimal? rawRefHigh,
        LoincAxisEntry candidate,
        string? explicitSpecimen,
        string rule)
    {
        if (MolarMassBridge.Is24HourExcretionUnit(ucum) && !candidate.System.Contains("Urin", StringComparison.OrdinalIgnoreCase))
        {
            return BuildUncodedResult(input, nameKey, valKind, comparator, numVal, decText, ucum, CodingOutcome.NeedsInput, "axis_conflict", "24h excretion unit conflicts with non-urine specimen axis.", "unit_specimen_guard");
        }

        LoincAxisEntry resolved = candidate;
        if (explicitSpecimen is not null && !MatchesSpecimenFamily(resolved.System, explicitSpecimen))
        {
            LoincAxisEntry? specSibling = FindSpecimenSibling(resolved, explicitSpecimen);
            if (specSibling is null)
            {
                return BuildUncodedResult(input, nameKey, valKind, comparator, numVal, decText, ucum, CodingOutcome.NeedsInput, "axis_conflict", $"No sibling code in specimen '{explicitSpecimen}'.", "specimen_guard");
            }

            resolved = specSibling.Value;
        }

        if (!TryReconcileScaleAndProperty(valKind, ucum, ref resolved, ref rule, out string? failReason, out string? failDetail, out string? failRule))
        {
            return BuildUncodedResult(input, nameKey, valKind, comparator, numVal, decText, ucum, CodingOutcome.NeedsInput, failReason!, failDetail!, failRule!);
        }

        return BuildCodedMeasurementResult(input, nameKey, valKind, comparator, numVal, decText, ucum, rawRefLow, rawRefHigh, resolved, rule);
    }

    private bool TryReconcileScaleAndProperty(
        ObservationValueKind valKind,
        string ucum,
        ref LoincAxisEntry resolved,
        ref string rule,
        out string? failReason,
        out string? failDetail,
        out string? failRule)
    {
        failReason = null;
        failDetail = null;
        failRule = null;
        string impliedProp = MolarMassBridge.GetImpliedLoincProperty(ucum);
        if (valKind is ObservationValueKind.Nominal or ObservationValueKind.Ordinal && string.Equals(resolved.Scale, "Qn", StringComparison.Ordinal))
        {
            if (FindScaleSibling(resolved, "Ord") is { } ordSibling)
            {
                resolved = ordSibling;
                rule = "variant_switch";
                return true;
            }

            failReason = "scale:nominal-vs-qn";
            failDetail = "Qualitative value against quantitative code.";
            failRule = "scale_guard";
            return false;
        }

        if (impliedProp.Length > 0 && !string.Equals(resolved.Property, impliedProp, StringComparison.Ordinal) && FindPropertySibling(resolved, impliedProp) is { } propSibling)
        {
            resolved = propSibling;
            rule = "variant_switch";
        }

        return true;
    }

    private StandardizedReadingResult BuildCodedMeasurementResult(
        StandardizationDraftInput input,
        string nameKey,
        ObservationValueKind valKind,
        string comparator,
        decimal? numVal,
        string? decText,
        string ucum,
        decimal? rawRefLow,
        decimal? rawRefHigh,
        LoincAxisEntry resolved,
        string rule)
    {
        string seriesId = SeriesKeyBuilder.BuildLoincSeriesId(resolved);
        string methodKey = SeriesKeyBuilder.BuildMethodEquivalenceKey(resolved);
        decimal? canonVal = numVal;
        string canonUnit = ucum.Length > 0 ? ucum : resolved.ExampleUcumUnits;
        decimal? canonLow = rawRefLow;
        decimal? canonHigh = rawRefHigh;

        if (numVal is decimal nv && ucum.Length > 0)
        {
            (decimal cv, string cu, decimal? cl, decimal? ch) = MolarMassBridge.ConvertToCanonicalSeriesUnit(nv, ucum, resolved, rawRefLow, rawRefHigh, _bundle);
            canonVal = cv;
            canonUnit = cu;
            canonLow = cl;
            canonHigh = ch;
        }

        string flag = EvaluateRangeFlag(canonVal, comparator, canonLow, canonHigh);
        return new StandardizedReadingResult(
            IsQualityAccepted: true,
            QualityRejectionCode: string.Empty,
            NameText: input.NameText,
            NameKey: nameKey,
            ValueKind: valKind,
            Comparator: comparator,
            NumericValue: numVal,
            ValueDecimalText: decText,
            UnitText: input.UnitText,
            NormalizedUcumUnit: ucum,
            Outcome: CodingOutcome.Coded,
            CodeSystem: "loinc",
            CodeValue: resolved.Code,
            DisplayNameEn: resolved.LongCommonName,
            SeriesId: seriesId,
            MethodEquivalenceKey: methodKey,
            CanonicalValue: canonVal,
            CanonicalUnitUcum: canonUnit,
            CanonicalRefLow: canonLow,
            CanonicalRefHigh: canonHigh,
            ComputedFlag: flag,
            ReasonKind: string.Empty,
            ReasonDetail: string.Empty,
            DecidedByRule: rule,
            BundleVersion: _bundle.BundleVersion);
    }

    private (LoincAxisEntry? Match, string? Sentinel) LookupLexicalCandidate(string key, string? specimenHint)
    {
        foreach (string candidateKey in EnumerateCandidateKeys(key))
        {
            if (_bundle.Overrides.TryGetValue(candidateKey, out string? ovTarget))
            {
                if (ovTarget.StartsWith('!'))
                {
                    return (null, ovTarget);
                }

                if (_bundle.TryGetLoincByCode(ovTarget, out LoincAxisEntry directCode))
                {
                    return (directCode, null);
                }

                ReadOnlySpan<int> ovPostings = _bundle.FindAliasPostingRows(NameKeyFolder.ToLowerInvariantFast(ovTarget));
                if (ovPostings.Length > 0)
                {
                    return (PickBestPosting(ovPostings, specimenHint), null);
                }
            }

            ReadOnlySpan<int> postings = _bundle.FindAliasPostingRows(candidateKey);
            if (postings.Length > 0)
            {
                return (PickBestPosting(postings, specimenHint), null);
            }
        }

        return (null, null);
    }

    private static IEnumerable<string> EnumerateCandidateKeys(string key)
    {
        yield return key;
        string secondary = NameKeyFolder.FoldSecondaryAsciiCyrillic(key);
        if (!string.Equals(secondary, key, StringComparison.Ordinal))
        {
            yield return secondary;
        }

        if (key.Contains('-', StringComparison.Ordinal))
        {
            string dehyphenated = NameKeyFolder.FoldKey(key.Replace('-', ' '));
            if (dehyphenated.Length > 0 && !string.Equals(dehyphenated, key, StringComparison.Ordinal))
            {
                yield return dehyphenated;
                string dehypSec = NameKeyFolder.FoldSecondaryAsciiCyrillic(dehyphenated);
                if (!string.Equals(dehypSec, dehyphenated, StringComparison.Ordinal))
                {
                    yield return dehypSec;
                }
            }
        }
    }

    private LoincAxisEntry PickBestPosting(ReadOnlySpan<int> rowIndices, string? specimenHint)
    {
        string? specFam = NameKeyFolder.ExtractSpecimenHint(string.Empty, specimenHint, out _);
        LoincAxisEntry best = _bundle.GetLoincRow(rowIndices[0]);
        int bestScore = ScorePosting(best, specFam);

        for (int i = 1; i < rowIndices.Length; i++)
        {
            LoincAxisEntry curr = _bundle.GetLoincRow(rowIndices[i]);
            int score = ScorePosting(curr, specFam);
            if (score > bestScore)
            {
                best = curr;
                bestScore = score;
            }
        }

        return best;
    }

    private static int ScorePosting(LoincAxisEntry row, string? specFam)
    {
        int score = 30000 - Math.Min(25000, row.CommonTestRank);
        if (row.System is "Ser/Plas" or "Bld")
        {
            score += 400;
        }

        if (string.IsNullOrEmpty(row.Method))
        {
            score += 200;
        }

        if (specFam is not null && MatchesSpecimenFamily(row.System, specFam))
        {
            score += 2000;
        }

        return score;
    }

    private LoincAxisEntry? FindPropertySibling(LoincAxisEntry current, string targetProperty)
    {
        if (!_bundle.ComponentToRowIndices.TryGetValue(current.Component, out int[]? siblings))
        {
            return null;
        }

        LoincAxisEntry? best = null;
        foreach (int idx in siblings)
        {
            LoincAxisEntry s = _bundle.GetLoincRow(idx);
            if (string.Equals(s.Property, targetProperty, StringComparison.Ordinal)
                && string.Equals(s.Scale, current.Scale, StringComparison.Ordinal)
                && string.Equals(s.TimeAspect, current.TimeAspect, StringComparison.Ordinal)
                && MatchesSpecimenFamily(s.System, current.System)
                && (best is null || (string.IsNullOrEmpty(s.Method) && !string.IsNullOrEmpty(best.Value.Method)) || s.CommonTestRank < best.Value.CommonTestRank))
            {
                best = s;
            }
        }

        return best;
    }

    private LoincAxisEntry? FindScaleSibling(LoincAxisEntry current, string targetScale)
    {
        if (!_bundle.ComponentToRowIndices.TryGetValue(current.Component, out int[]? siblings))
        {
            return null;
        }

        foreach (int idx in siblings)
        {
            LoincAxisEntry s = _bundle.GetLoincRow(idx);
            if (string.Equals(s.Scale, targetScale, StringComparison.Ordinal) && MatchesSpecimenFamily(s.System, current.System))
            {
                return s;
            }
        }

        return null;
    }

    private LoincAxisEntry? FindSpecimenSibling(LoincAxisEntry current, string targetSpecimen)
    {
        if (!_bundle.ComponentToRowIndices.TryGetValue(current.Component, out int[]? siblings))
        {
            return null;
        }

        foreach (int idx in siblings)
        {
            LoincAxisEntry s = _bundle.GetLoincRow(idx);
            if (MatchesSpecimenFamily(s.System, targetSpecimen) && string.Equals(s.Scale, current.Scale, StringComparison.Ordinal))
            {
                return s;
            }
        }

        return null;
    }

    private LoincAxisEntry? FindTimedSibling(LoincAxisEntry baseAxis, string timingQualifier)
    {
        string needle = string.Equals(timingQualifier, "fasting", StringComparison.Ordinal) ? "^post cfst" : "^2h post";
        foreach ((string comp, int[] rows) in _bundle.ComponentToRowIndices)
        {
            if (comp.StartsWith(baseAxis.AxisAnalyte, StringComparison.Ordinal) && comp.Contains(needle, StringComparison.Ordinal))
            {
                return _bundle.GetLoincRow(rows[0]);
            }
        }

        return null;
    }

    private static bool MatchesSpecimenFamily(string loincSystem, string targetFamily) =>
        targetFamily switch
        {
            "Ser/Plas" => loincSystem is "Ser/Plas" or "Ser" or "Plas" or "Bld",
            "Urine" => loincSystem.StartsWith("Urin", StringComparison.OrdinalIgnoreCase),
            "CSF" => loincSystem.Equals("CSF", StringComparison.OrdinalIgnoreCase),
            "Bld" => loincSystem is "Bld" or "Ser/Plas",
            _ => string.Equals(loincSystem, targetFamily, StringComparison.OrdinalIgnoreCase),
        };

    private static (ObservationValueKind Kind, string Comparator, decimal? Num, string? DecText, string EmbeddedUnit) ParseValueAndUnit(string rawVal, string rawUnit)
    {
        string s = (rawVal ?? string.Empty).Trim();
        if (s.Length == 0)
        {
            return (ObservationValueKind.Absent, string.Empty, null, null, string.Empty);
        }

        if (BpPairRegex().IsMatch(s))
        {
            return (ObservationValueKind.Narrative, string.Empty, null, null, string.Empty);
        }

        Match m = QuantityRegex().Match(s);
        if (m.Success)
        {
            string cmp = NormalizeComparator(m.Groups["cmp"].Value);
            string numToken = m.Groups["num"].Value.Replace(',', '.');
            string trailing = m.Groups["tail"].Value.Trim().TrimEnd('↑', '↓', '*');
            if (decimal.TryParse(numToken, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsed))
            {
                string inv = parsed.ToString(CultureInfo.InvariantCulture);
                string embUnit = string.IsNullOrWhiteSpace(rawUnit) ? trailing : string.Empty;
                return (ObservationValueKind.Quantity, cmp, parsed, inv, embUnit);
            }
        }

        if (OrdinalRegex().IsMatch(s))
        {
            return (ObservationValueKind.Ordinal, string.Empty, null, null, string.Empty);
        }

        return (ObservationValueKind.Nominal, string.Empty, null, null, string.Empty);
    }

    private static string NormalizeComparator(string raw) =>
        raw.Trim() switch
        {
            "≤" or "<=" => "<=",
            "≥" or ">=" => ">=",
            "<" => "<",
            ">" => ">",
            _ => string.Empty,
        };

    private static (decimal? Low, decimal? High) ParseReferenceBounds(string? refText)
    {
        if (string.IsNullOrWhiteSpace(refText))
        {
            return (null, null);
        }

        string s = refText.Trim().Replace(',', '.');
        Match rangeMatch = RangePairRegex().Match(s);
        if (rangeMatch.Success
            && decimal.TryParse(rangeMatch.Groups["lo"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal lo)
            && decimal.TryParse(rangeMatch.Groups["hi"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal hi)
            && lo <= hi)
        {
            return (lo, hi);
        }

        Match upperOnly = UpperBoundRegex().Match(s);
        if (upperOnly.Success && decimal.TryParse(upperOnly.Groups["bound"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal maxHi))
        {
            return (null, maxHi);
        }

        Match lowerOnly = LowerBoundRegex().Match(s);
        if (lowerOnly.Success && decimal.TryParse(lowerOnly.Groups["bound"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal minLo))
        {
            return (minLo, null);
        }

        return (null, null);
    }

    private static string EvaluateRangeFlag(decimal? val, string comparator, decimal? low, decimal? high)
    {
        if (val is not decimal v || !string.IsNullOrEmpty(comparator) || (low is null && high is null))
        {
            return string.Empty;
        }

        if (low is decimal l && v < l)
        {
            return "L";
        }

        if (high is decimal h && v > h)
        {
            return "H";
        }

        return "N";
    }

    private StandardizedReadingResult BuildSentinelRefusal(
        StandardizationDraftInput input,
        string nameKey,
        ObservationValueKind valKind,
        string comparator,
        decimal? numVal,
        string? decText,
        string ucum,
        string sentinel)
    {
        string reasonKind = sentinel.TrimStart('!');
        return BuildUncodedResult(input, nameKey, valKind, comparator, numVal, decText, ucum, CodingOutcome.Refused, reasonKind, $"Deliberate refusal sentinel '{sentinel}'.", "override_refusal");
    }

    private StandardizedReadingResult BuildUncodedResult(
        StandardizationDraftInput input,
        string nameKey,
        ObservationValueKind valKind,
        string comparator,
        decimal? numVal,
        string? decText,
        string ucum,
        CodingOutcome outcome,
        string reasonKind,
        string reasonDetail,
        string rule)
    {
        string unitForKey = ucum.Length > 0 ? ucum : input.UnitText.Trim();
        string localSeries = SeriesKeyBuilder.BuildLocalSeriesId(nameKey, unitForKey);
        return new StandardizedReadingResult(
            IsQualityAccepted: true,
            QualityRejectionCode: string.Empty,
            NameText: input.NameText,
            NameKey: nameKey,
            ValueKind: valKind,
            Comparator: comparator,
            NumericValue: numVal,
            ValueDecimalText: decText,
            UnitText: input.UnitText,
            NormalizedUcumUnit: ucum,
            Outcome: outcome,
            CodeSystem: "local",
            CodeValue: string.Empty,
            DisplayNameEn: string.Empty,
            SeriesId: localSeries,
            MethodEquivalenceKey: "local",
            CanonicalValue: numVal,
            CanonicalUnitUcum: unitForKey,
            CanonicalRefLow: null,
            CanonicalRefHigh: null,
            ComputedFlag: string.Empty,
            ReasonKind: reasonKind,
            ReasonDetail: reasonDetail,
            DecidedByRule: rule,
            BundleVersion: _bundle.BundleVersion);
    }

    private StandardizedReadingResult BuildQualityRejected(StandardizationDraftInput input, string nameKey, string code) =>
        new(
            IsQualityAccepted: false,
            QualityRejectionCode: code,
            NameText: input.NameText,
            NameKey: nameKey,
            ValueKind: ObservationValueKind.Absent,
            Comparator: string.Empty,
            NumericValue: null,
            ValueDecimalText: null,
            UnitText: input.UnitText,
            NormalizedUcumUnit: string.Empty,
            Outcome: CodingOutcome.Refused,
            CodeSystem: string.Empty,
            CodeValue: string.Empty,
            DisplayNameEn: string.Empty,
            SeriesId: string.Empty,
            MethodEquivalenceKey: string.Empty,
            CanonicalValue: null,
            CanonicalUnitUcum: string.Empty,
            CanonicalRefLow: null,
            CanonicalRefHigh: null,
            ComputedFlag: string.Empty,
            ReasonKind: code,
            ReasonDetail: $"Rejected by quality gate ({code}).",
            DecidedByRule: "quality_gate",
            BundleVersion: _bundle.BundleVersion);

    [GeneratedRegex(@"^\s*\d{2,3}(?:[\.,]\d+)?\s*/\s*\d{2,3}(?:[\.,]\d+)?\s*$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BpPairRegex();

    [GeneratedRegex(@"^\s*(?<cmp>[<>≤≥]=?)?\s*(?<num>[-+]?\d+(?:[\.,]\d+)?)\s*(?<tail>.*)$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex QuantityRegex();

    [GeneratedRegex(@"^\s*(?:[1-4]\+|\+{1,4}|-\s*|\+/-\s*)$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OrdinalRegex();

    [GeneratedRegex(@"^\s*(?<lo>[-+]?\d+(?:\.\d+)?)\s*(?:-|–|—|~|\.\.)\s*(?<hi>[-+]?\d+(?:\.\d+)?)\s*$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex RangePairRegex();

    [GeneratedRegex(@"^\s*(?:<|<=|≤|до)\s*(?<bound>[-+]?\d+(?:\.\d+)?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UpperBoundRegex();

    [GeneratedRegex(@"^\s*(?:>|>=|≥|от)\s*(?<bound>[-+]?\d+(?:\.\d+)?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LowerBoundRegex();
}
