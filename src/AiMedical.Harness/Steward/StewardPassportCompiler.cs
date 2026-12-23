using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.ClinicalEngine.Longitudinal;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Longitudinal;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Domain.Steward;
using AiMedical.Harness.Security;

namespace AiMedical.Harness.Steward;

/// <summary>
/// Compiles and CAS-publishes the recomputable <c>Steward 2.0</c> clinical passport strictly from primary records
/// (never from prior snapshot prose), enforcing <see cref="StewardIntegrityGate"/> and exact <c>valid_until_utc</c> clock boundaries (<c>SPEC-11</c> Part A, <c>H3</c> &amp; <c>H10</c>).
/// </summary>
public static class StewardPassportCompiler
{
    private static readonly TimeSpan _defaultMaxSnapshotTtl = TimeSpan.FromHours(24);

    internal static async Task<StewardClinicalPassportDto?> ReadCurrentPassportAsync(
        IPatientClinicalScope scope, DateTimeOffset nowUtc, CancellationToken ct)
    {
        (long revision, StewardSnapshotRecord? active) = await scope.GetCurrentStewardStateAsync(nowUtc, ct).ConfigureAwait(false);
        return ReadIfCurrent(active, revision, nowUtc);
    }

    private static StewardClinicalPassportDto? ReadIfCurrent(StewardSnapshotRecord? active, long revision, DateTimeOffset nowUtc) =>
        active is not null && active.SourceRevision == revision && active.ValidUntilUtc > nowUtc
            ? JsonSerializer.Deserialize<StewardClinicalPassportDto>(active.SnapshotJson)
            : null;

    /// <summary>
    /// Ensures a fresh, unexpired <see cref="StewardClinicalPassportDto"/> exists for the current <c>vault_mutation_seq</c>,
    /// recompiling from primary SQLite rows and publishing via CAS when stale or missing.
    /// </summary>
    public static async Task<StewardClinicalPassportDto> GetOrCompileCurrentPassportAsync(
        IPatientClinicalScope scope,
        PatientProfile patient,
        LlmPromptPiiScrubber piiScrubber,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(patient);
        ArgumentNullException.ThrowIfNull(piiScrubber);

        (long mutationSeq, StewardSnapshotRecord? active) = await scope.GetCurrentStewardStateAsync(nowUtc, ct).ConfigureAwait(false);
        if (ReadIfCurrent(active, mutationSeq, nowUtc) is { } cached)
        {
            return cached;
        }

        return await CompileAndPublishFreshAsync(scope, patient, piiScrubber, mutationSeq, active?.VersionNumber ?? 0, nowUtc, ct)
            .ConfigureAwait(false);
    }

    private static async Task<StewardClinicalPassportDto> CompileAndPublishFreshAsync(
        IPatientClinicalScope scope,
        PatientProfile patient,
        LlmPromptPiiScrubber scrubber,
        long mutationSeq,
        int prevVersion,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        IReadOnlyList<ActiveSeriesObservationRecord> observations = await scope.QueryActiveSeriesObservationsAsync(null, null, null, int.MaxValue, ct).ConfigureAwait(false);
        IReadOnlyList<MedicationPlanRecord> medications = await scope.QueryMedicationPlansAsync(null, null, activeInWindowOnly: false, ct).ConfigureAwait(false);
        IReadOnlyList<ClinicalDocumentRecord> documents = await scope.GetClinicalDocumentsAsync(25, ct).ConfigureAwait(false);

        IReadOnlySet<string> knownNames = LlmPromptPiiScrubber.ExtractKnownPatientNames(patient);
        int ageYears = CalculateChronologicalYears(patient.DateOfBirth, DateOnly.FromDateTime(nowUtc.UtcDateTime));

        List<StewardFactTupleDto> rawTuples = BuildDeterministicFactTuples(observations, medications, scrubber, knownNames, ageYears);
        StewardIntegrityCheckResult verified = StewardIntegrityGate.VerifyTuples(rawTuples, observations, medications, documents);

        List<string> washouts = ComputeActiveWashoutAlerts(medications, nowUtc);
        DateTimeOffset validUntil = ComputeEarliestClockBoundary(patient.DateOfBirth, medications, nowUtc);

        StewardClinicalPassportDto passport = new(
            SourceRevision: mutationSeq,
            EngineBundleVersion: TerminologyBundle.Default.BundleVersion,
            ValidUntilUtc: validUntil,
            VerifiedFacts: verified.AcceptedFacts,
            ActiveWashoutAlerts: washouts,
            OpenFollowUpDirectives: []);

        string json = JsonSerializer.Serialize(passport);
        string watermark = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{mutationSeq}|{json}")));
        StewardSnapshotRecord record = new(
            SnapshotId: UuidV7.NewUuidV7(nowUtc),
            PatientId: patient.PatientId,
            VersionNumber: prevVersion + 1,
            SourceRevision: mutationSeq,
            SourceWatermarkSha256: watermark,
            EngineBundleVersion: passport.EngineBundleVersion,
            ValidUntilUtc: validUntil,
            SnapshotJson: json,
            IsCurrent: true,
            CreatedAtUtc: nowUtc);

        _ = await scope.TryPublishStewardSnapshotAsync(record, ct).ConfigureAwait(false);
        return passport;
    }

    private static List<StewardFactTupleDto> BuildDeterministicFactTuples(
        IReadOnlyList<ActiveSeriesObservationRecord> observations,
        IReadOnlyList<MedicationPlanRecord> medications,
        LlmPromptPiiScrubber scrubber,
        IReadOnlySet<string> knownNames,
        int ageYears)
    {
        List<StewardFactTupleDto> tuples = [];
        AppendMedicationTuples(medications, scrubber, knownNames, tuples);
        AppendLatestSeriesTuples(observations, medications, scrubber, knownNames, ageYears, tuples);
        return tuples;
    }

    private static void AppendMedicationTuples(
        IReadOnlyList<MedicationPlanRecord> medications,
        LlmPromptPiiScrubber scrubber,
        IReadOnlySet<string> knownNames,
        List<StewardFactTupleDto> sink)
    {
        foreach (MedicationPlanRecord m in medications.Take(20))
        {
            string drug = scrubber.Scrub(m.DisplayName, knownNames);
            DateOnly eventDate = m.LifecycleStatus is "stopped" or "washout" && m.EndedDate is DateOnly ed ? ed : m.StartedDate;
            string polarity = m.LifecycleStatus switch { "active" => "present", "scheduled" => "scheduled", _ => "resolved" };
            string dose = string.IsNullOrEmpty(m.DoseAmountText) ? string.Empty : $" {m.DoseAmountText} {m.DoseUnitUcum}".TrimEnd();
            sink.Add(new StewardFactTupleDto(
                SourceRid: $"med:{m.PlanId:D}",
                ConceptOrSeriesId: m.ConceptKey,
                OrganSystemOrCategory: "medications",
                AssertedValueText: m.DoseAmountText ?? string.Empty,
                AssertedUnitUcum: m.DoseUnitUcum ?? string.Empty,
                Comparator: string.Empty,
                EventDateLocal: eventDate,
                LifecycleStatus: m.LifecycleStatus,
                Polarity: polarity,
                SummaryClause: $"{drug}{dose} ({m.LifecycleStatus}, {eventDate:yyyy-MM-dd})"));
        }
    }

    private static void AppendLatestSeriesTuples(
        IReadOnlyList<ActiveSeriesObservationRecord> observations,
        IReadOnlyList<MedicationPlanRecord> medications,
        LlmPromptPiiScrubber scrubber,
        IReadOnlySet<string> knownNames,
        int ageYears,
        List<StewardFactTupleDto> sink)
    {
        var grouped = observations
            .GroupBy(static o => o.SeriesId, StringComparer.Ordinal)
            .OrderByDescending(static g => g.Max(static x => x.LocalDate))
            .Take(30);

        foreach (var group in grouped)
        {
            List<ActiveSeriesObservationRecord> ordered = [.. group.OrderBy(static o => o.LocalDate)];
            ActiveSeriesObservationRecord latest = ordered[^1];
            string label = !string.IsNullOrEmpty(latest.DisplayNameEn) ? latest.DisplayNameEn : scrubber.Scrub(latest.NameText, knownNames);
            string valStr = latest.CanonicalValue?.ToString(CultureInfo.InvariantCulture) ?? scrubber.Scrub(latest.ValueText, knownNames);
            string unitStr = latest.CanonicalValue.HasValue ? latest.CanonicalUnitUcum : latest.UnitText;
            string longitudinalNote = BuildLongitudinalNote(group.Key, ordered, medications, ageYears);

            sink.Add(new StewardFactTupleDto(
                SourceRid: $"obs:{latest.ObservationId:D}",
                ConceptOrSeriesId: latest.SeriesId,
                OrganSystemOrCategory: latest.Kind == ObservationKind.Measurement ? "biomarkers" : "conditions_and_symptoms",
                AssertedValueText: valStr,
                AssertedUnitUcum: unitStr,
                Comparator: latest.Comparator,
                EventDateLocal: latest.LocalDate,
                LifecycleStatus: "final",
                Polarity: latest.AssertionPolarity,
                SummaryClause: $"{label}: {latest.Comparator}{valStr} {unitStr} on {latest.LocalDate:yyyy-MM-dd}{longitudinalNote}".Trim()));
        }
    }

    private static string BuildLongitudinalNote(
        string seriesId,
        List<ActiveSeriesObservationRecord> ordered,
        IReadOnlyList<MedicationPlanRecord> medications,
        int ageYears)
    {
        List<SeriesDataPoint> pts = ordered
            .Where(static o => o.CanonicalValue.HasValue)
            .Select(static o => new SeriesDataPoint(
                $"obs:{o.ObservationId:D}", o.LocalDate, o.ObservedAtUtc, o.CanonicalValue!.Value,
                o.CanonicalUnitUcum, o.Comparator, o.CanonicalRefLow, o.CanonicalRefHigh, o.MethodEquivalenceKey))
            .ToList();

        if (pts.Count < 2)
        {
            return string.Empty;
        }

        SetpointEvaluationResult sp = SetpointCalculator.Evaluate(seriesId, pts, ageYears, medications);
        RcvEvaluationResult rcv = RcvCalculator.EvaluateLatestShift(seriesId, pts, isTargetedSingleMarker: false);
        StringBuilder sb = new();
        if (sp.PosteriorSetpoint is decimal mn && sp.PrRiLow95 is decimal lo && sp.PrRiHigh95 is decimal hi)
        {
            sb.Append(CultureInfo.InvariantCulture, $" [setpoint={mn}, prRI={lo}..{hi}]");
        }

        if (rcv.Classification == RcvClassification.ExceedsConservativeRcv && rcv.PassesPanelMultiplicityGate)
        {
            sb.Append(CultureInfo.InvariantCulture, $" [RCV_SHIFT={rcv.RelativeDeltaFraction:P1}]");
        }

        return sb.ToString();
    }

    private static List<string> ComputeActiveWashoutAlerts(IReadOnlyList<MedicationPlanRecord> medications, DateTimeOffset nowUtc)
    {
        List<string> alerts = [];
        DateOnly today = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        foreach (MedicationPlanRecord m in medications)
        {
            if (m.WashoutWindowHours <= 0m || m.LabInterferenceTags.Count == 0)
            {
                continue;
            }

            if (string.Equals(m.LifecycleStatus, "active", StringComparison.Ordinal))
            {
                alerts.Add($"{m.DisplayName}: active assay interference ({string.Join(',', m.LabInterferenceTags)})");
            }
            else if (m.Period is { WashoutUntilUtc: { } clearAtUtc })
            {
                if (m.LifecycleStatus is "washout")
                {
                    alerts.Add($"{m.DisplayName}: post-stop washout until {clearAtUtc:yyyy-MM-dd HH:mm}Z");
                }
            }
            else if (m.EndedDate is DateOnly ended)
            {
                DateTimeOffset endUtc = new(ended.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
                DateTimeOffset clearAt = endUtc.AddHours((double)m.WashoutWindowHours);
                if (nowUtc < clearAt && ended <= today)
                {
                    alerts.Add($"{m.DisplayName}: post-stop washout until {clearAt:yyyy-MM-dd HH:mm}Z");
                }
            }
        }

        return alerts;
    }

    internal static DateTimeOffset ComputeEarliestClockBoundary(
        DateOnly dateOfBirth,
        IReadOnlyList<MedicationPlanRecord> medications,
        DateTimeOffset nowUtc)
    {
        DateTimeOffset earliest = nowUtc.Add(_defaultMaxSnapshotTtl);

        foreach (MedicationPlanRecord m in medications)
        {
            if (m.Period is { } period)
            {
                if (period.At(nowUtc).NextChangeUtc is { } change && change < earliest)
                {
                    earliest = change;
                }
            }
            else if (m.EndedDate is DateOnly ended && m.WashoutWindowHours > 0m)
            {
                DateTimeOffset washoutEnd = new DateTimeOffset(ended.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero)
                    .AddHours((double)m.WashoutWindowHours);
                if (washoutEnd > nowUtc && washoutEnd < earliest)
                {
                    earliest = washoutEnd;
                }
            }
        }

        DateOnly adultBirthday = dateOfBirth.AddYears(18);
        DateTimeOffset adultTransitionUtc = new(adultBirthday.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        if (adultTransitionUtc > nowUtc && adultTransitionUtc < earliest)
        {
            earliest = adultTransitionUtc;
        }

        return earliest;
    }

    private static int CalculateChronologicalYears(DateOnly dob, DateOnly today)
    {
        int years = today.Year - dob.Year;
        if (today < dob.AddYears(years))
        {
            years--;
        }

        return Math.Max(0, years);
    }
}
