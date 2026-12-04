using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Standardization;
using AiMedical.Domain.Steward;

namespace AiMedical.Harness.Steward;

/// <summary>
/// Tuple-level <c>Steward 2.0</c> integrity verifier (<c>SPEC-11</c> Part A.2 &amp; A.3, <c>H3</c>):
/// validates <c>{SourceRid, Value, Unit, Comparator, EventDate, Status, Polarity}</c> jointly against primary SQLite rows
/// and blocks unverified causal predicates.
/// </summary>
public static partial class StewardIntegrityGate
{
    /// <summary>
    /// Verifies every proposed <see cref="StewardFactTupleDto"/> against primary patient records.
    /// </summary>
    public static StewardIntegrityCheckResult VerifyTuples(
        IReadOnlyList<StewardFactTupleDto> candidates,
        IReadOnlyList<ActiveSeriesObservationRecord> observations,
        IReadOnlyList<MedicationPlanRecord> medications,
        IReadOnlyList<ClinicalDocumentRecord> documents)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(observations);
        ArgumentNullException.ThrowIfNull(medications);
        ArgumentNullException.ThrowIfNull(documents);

        Dictionary<string, ActiveSeriesObservationRecord> obsMap = observations.ToDictionary(
            static o => $"obs:{o.ObservationId:D}", StringComparer.Ordinal);
        Dictionary<string, MedicationPlanRecord> medMap = medications.ToDictionary(
            static m => $"med:{m.PlanId:D}", StringComparer.Ordinal);
        Dictionary<string, ClinicalDocumentRecord> docMap = documents.ToDictionary(
            static d => $"doc:{d.DocumentId:D}", StringComparer.Ordinal);

        List<StewardFactTupleDto> accepted = [];
        List<string> rejected = [];

        foreach (StewardFactTupleDto tuple in candidates)
        {
            if (VerifySingleTuple(tuple, obsMap, medMap, docMap, out string? reason))
            {
                accepted.Add(tuple);
            }
            else
            {
                rejected.Add($"{tuple.SourceRid}: {reason}");
            }
        }

        return new StewardIntegrityCheckResult(rejected.Count == 0, accepted, rejected);
    }

    private static bool VerifySingleTuple(
        StewardFactTupleDto tuple,
        Dictionary<string, ActiveSeriesObservationRecord> obsMap,
        Dictionary<string, MedicationPlanRecord> medMap,
        Dictionary<string, ClinicalDocumentRecord> docMap,
        out string? failReason)
    {
        if (string.IsNullOrWhiteSpace(tuple.SourceRid))
        {
            failReason = "missing_source_rid";
            return false;
        }

        if (tuple.SourceRid.StartsWith("obs:", StringComparison.Ordinal))
        {
            return VerifyObservationTuple(tuple, obsMap, out failReason);
        }

        if (tuple.SourceRid.StartsWith("med:", StringComparison.Ordinal))
        {
            return VerifyMedicationTuple(tuple, medMap, out failReason);
        }

        if (tuple.SourceRid.StartsWith("doc:", StringComparison.Ordinal))
        {
            return VerifyDocumentTuple(tuple, docMap, out failReason);
        }

        failReason = "unknown_rid_prefix";
        return false;
    }

    private static bool VerifyObservationTuple(
        StewardFactTupleDto tuple,
        Dictionary<string, ActiveSeriesObservationRecord> obsMap,
        out string? failReason)
    {
        if (!obsMap.TryGetValue(tuple.SourceRid, out ActiveSeriesObservationRecord? obs))
        {
            failReason = "unknown_or_superseded_obs_rid";
            return false;
        }

        if (tuple.EventDateLocal != obs.LocalDate)
        {
            failReason = "date_mismatch";
            return false;
        }

        if (!string.Equals(tuple.Polarity, obs.AssertionPolarity, StringComparison.Ordinal))
        {
            failReason = "polarity_mismatch";
            return false;
        }

        if (!string.Equals(tuple.Comparator ?? string.Empty, obs.Comparator, StringComparison.Ordinal))
        {
            failReason = "comparator_mismatch";
            return false;
        }

        if (obs.Kind == ObservationKind.Measurement && !MatchesObservationValueAndUnit(tuple, obs))
        {
            failReason = "value_or_unit_mismatch";
            return false;
        }

        if (HasUnbackedCausalClaim(tuple.SummaryClause, obs.NameText))
        {
            failReason = "unbacked_causal_claim";
            return false;
        }

        failReason = null;
        return true;
    }

    private static bool MatchesObservationValueAndUnit(StewardFactTupleDto tuple, ActiveSeriesObservationRecord obs)
    {
        if (decimal.TryParse(tuple.AssertedValueText, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal assertedDec))
        {
            bool matchesCanon = obs.CanonicalValue is decimal cv
                && decimal.Abs(assertedDec - cv) <= 0.005m
                && string.Equals(tuple.AssertedUnitUcum, obs.CanonicalUnitUcum, StringComparison.Ordinal);
            bool matchesPrinted = obs.NumericValue is decimal pv
                && decimal.Abs(assertedDec - pv) <= 0.005m
                && (string.Equals(tuple.AssertedUnitUcum, obs.UnitUcum, StringComparison.Ordinal)
                    || string.Equals(tuple.AssertedUnitUcum, obs.UnitText, StringComparison.Ordinal));
            return matchesCanon || matchesPrinted;
        }

        return string.Equals(tuple.AssertedValueText.Trim(), obs.ValueText.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool VerifyMedicationTuple(
        StewardFactTupleDto tuple,
        Dictionary<string, MedicationPlanRecord> medMap,
        out string? failReason)
    {
        if (!medMap.TryGetValue(tuple.SourceRid, out MedicationPlanRecord? med))
        {
            failReason = "unknown_med_rid";
            return false;
        }

        DateOnly expectedDate = string.Equals(med.LifecycleStatus, "stopped", StringComparison.Ordinal) && med.EndedDate is DateOnly ed
            ? ed
            : med.StartedDate;
        if (tuple.EventDateLocal != expectedDate && tuple.EventDateLocal != med.StartedDate)
        {
            failReason = "med_date_mismatch";
            return false;
        }

        if (!string.Equals(tuple.LifecycleStatus, med.LifecycleStatus, StringComparison.Ordinal))
        {
            failReason = "med_lifecycle_status_mismatch";
            return false;
        }

        if (HasUnbackedCausalClaim(tuple.SummaryClause, med.StopReason ?? string.Empty))
        {
            failReason = "unbacked_causal_claim";
            return false;
        }

        failReason = null;
        return true;
    }

    private static bool VerifyDocumentTuple(
        StewardFactTupleDto tuple,
        Dictionary<string, ClinicalDocumentRecord> docMap,
        out string? failReason)
    {
        string baseRid = tuple.SourceRid;
        int hash = baseRid.IndexOf('#', StringComparison.Ordinal);
        if (hash > 0)
        {
            baseRid = baseRid[..hash];
        }

        if (!docMap.TryGetValue(baseRid, out ClinicalDocumentRecord? doc))
        {
            failReason = "unknown_doc_rid";
            return false;
        }

        if (HasUnbackedCausalClaim(tuple.SummaryClause, doc.ExtractedRedactedText ?? string.Empty))
        {
            failReason = "unbacked_causal_claim";
            return false;
        }

        failReason = null;
        return true;
    }

    private static bool HasUnbackedCausalClaim(string summaryClause, string backingText)
    {
        if (string.IsNullOrWhiteSpace(summaryClause) || !CausalPredicateRegex().IsMatch(summaryClause))
        {
            return false;
        }

        return !CausalPredicateRegex().IsMatch(backingText);
    }

    [GeneratedRegex(@"(?:\bcaused\s+by\b|\binduced\s+by\b|\bdrug[-\s]?induced\b|\bsecondary\s+to\b|вызван\p{L}*|индуцирован\p{L}*|лекарственн\p{L}*\s+поражени|zp[uů]soben\p{L}*|pol[eé]kov\p{L}*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CausalPredicateRegex();
}
