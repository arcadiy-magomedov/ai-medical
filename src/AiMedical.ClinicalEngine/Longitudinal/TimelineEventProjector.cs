using System.Globalization;
using System.Text.Json;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Longitudinal;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;

namespace AiMedical.ClinicalEngine.Longitudinal;

/// <summary>
/// Deterministically projects active series observations and medication plans into <see cref="TimelineEventRecord"/>
/// nodes with verified citation handles (<c>SPEC-09</c> Section 6.3 &amp; <c>SPEC-12</c> W2-2).
/// </summary>
public static class TimelineEventProjector
{
    /// <summary>
    /// Builds deterministic clinical timeline events across observations and medication regimens.
    /// </summary>
    /// <param name="observations">Active patient observations.</param>
    /// <param name="medications">Patient medication plans.</param>
    /// <param name="nowUtc">Reference UTC timestamp for UUIDv7 generation.</param>
    /// <param name="bundle">Optional terminology bundle.</param>
    /// <returns>Chronologically ordered <see cref="TimelineEventRecord"/> list.</returns>
    public static IReadOnlyList<TimelineEventRecord> ProjectEvents(
        IReadOnlyList<ActiveSeriesObservationRecord> observations,
        IReadOnlyList<MedicationPlanRecord> medications,
        DateTimeOffset nowUtc,
        TerminologyBundle? bundle = null)
    {
        ArgumentNullException.ThrowIfNull(observations);
        ArgumentNullException.ThrowIfNull(medications);

        List<TimelineEventRecord> events = [];
        ProjectMedicationEvents(medications, nowUtc, events);
        ProjectObservationEvents(observations, nowUtc, bundle, events);

        return events
            .OrderBy(static e => e.EventDate)
            .ThenBy(static e => e.SourceRid, StringComparer.Ordinal)
            .ToList();
    }

    private static void ProjectMedicationEvents(
        IReadOnlyList<MedicationPlanRecord> medications,
        DateTimeOffset nowUtc,
        List<TimelineEventRecord> sink)
    {
        foreach (MedicationPlanRecord plan in medications)
        {
            string medRid = $"med:{plan.PlanId:D}";
            string startPayload = JsonSerializer.Serialize(new { drug = plan.DisplayName, dose = plan.DoseAmountText, unit = plan.DoseUnitUcum });
            sink.Add(new TimelineEventRecord(
                EventId: UuidV7.NewUuidV7(nowUtc),
                PatientId: plan.PatientId,
                EventDate: plan.StartedDate,
                EventKind: "med_started",
                SeriesOrConceptKey: plan.ConceptKey,
                Polarity: "present",
                HeadlineScrubbed: $"Started {plan.DisplayName}",
                StructuredPayloadJson: startPayload,
                SourceRid: medRid,
                CreatedAtUtc: nowUtc));

            if (plan.EndedDate is DateOnly ended)
            {
                string stopPayload = JsonSerializer.Serialize(new { drug = plan.DisplayName, status = plan.LifecycleStatus, reason = plan.StopReason });
                sink.Add(new TimelineEventRecord(
                    EventId: UuidV7.NewUuidV7(nowUtc),
                    PatientId: plan.PatientId,
                    EventDate: ended,
                    EventKind: "med_stopped",
                    SeriesOrConceptKey: plan.ConceptKey,
                    Polarity: "resolved",
                    HeadlineScrubbed: $"Stopped {plan.DisplayName}",
                    StructuredPayloadJson: stopPayload,
                    SourceRid: medRid,
                    CreatedAtUtc: nowUtc));
            }
        }
    }

    private static void ProjectObservationEvents(
        IReadOnlyList<ActiveSeriesObservationRecord> observations,
        DateTimeOffset nowUtc,
        TerminologyBundle? bundle,
        List<TimelineEventRecord> sink)
    {
        foreach (ActiveSeriesObservationRecord obs in observations)
        {
            string obsRid = $"obs:{obs.ObservationId:D}";
            if (obs.Kind is ObservationKind.Condition or ObservationKind.Symptom && string.Equals(obs.AssertionPolarity, "present", StringComparison.Ordinal))
            {
                string evKind = obs.Kind == ObservationKind.Condition ? "condition_asserted" : "symptom_episode";
                string payload = JsonSerializer.Serialize(new { name = obs.NameText, code = obs.CodeValue });
                sink.Add(new TimelineEventRecord(
                    UuidV7.NewUuidV7(nowUtc), obs.PatientId, obs.LocalDate, evKind, obs.SeriesId,
                    "present", obs.NameText, payload, obsRid, nowUtc));
            }
            else if (obs.Kind == ObservationKind.Measurement && obs.ComputedFlag is "LL" or "HH")
            {
                string payload = JsonSerializer.Serialize(new { name = obs.DisplayNameEn, value = obs.CanonicalValue, unit = obs.CanonicalUnitUcum, flag = obs.ComputedFlag });
                sink.Add(new TimelineEventRecord(
                    UuidV7.NewUuidV7(nowUtc), obs.PatientId, obs.LocalDate, "lab_critical_flag", obs.SeriesId,
                    "present", $"Critical flag ({obs.ComputedFlag}) on {obs.DisplayNameEn}", payload, obsRid, nowUtc));
            }
        }

        ProjectSeriesRcvExcursions(observations, nowUtc, bundle, sink);
    }

    private static void ProjectSeriesRcvExcursions(
        IReadOnlyList<ActiveSeriesObservationRecord> observations,
        DateTimeOffset nowUtc,
        TerminologyBundle? bundle,
        List<TimelineEventRecord> sink)
    {
        var numericBySeries = observations
            .Where(static o => o.Kind == ObservationKind.Measurement && o.CanonicalValue.HasValue && string.IsNullOrEmpty(o.Comparator))
            .GroupBy(static o => o.SeriesId, StringComparer.Ordinal);

        foreach (var group in numericBySeries)
        {
            List<ActiveSeriesObservationRecord> orderedObs = [.. group.OrderBy(static o => o.LocalDate)];
            List<SeriesDataPoint> pts = orderedObs
                .Select(static o => new SeriesDataPoint(
                    $"obs:{o.ObservationId:D}", o.LocalDate, o.ObservedAtUtc, o.CanonicalValue!.Value,
                    o.CanonicalUnitUcum, o.Comparator, o.CanonicalRefLow, o.CanonicalRefHigh, o.MethodEquivalenceKey))
                .ToList();

            RcvEvaluationResult rcv = RcvCalculator.EvaluateLatestShift(group.Key, pts, isTargetedSingleMarker: false, bundle);
            if (rcv.Classification == RcvClassification.ExceedsConservativeRcv && rcv.PassesPanelMultiplicityGate)
            {
                ActiveSeriesObservationRecord latestObs = orderedObs[^1];
                SeriesDataPoint latest = pts[^1];
                string payload = JsonSerializer.Serialize(new
                {
                    relativeDelta = rcv.RelativeDeltaFraction?.ToString(CultureInfo.InvariantCulture),
                    value = latest.CanonicalValue,
                    unit = latest.CanonicalUnitUcum,
                });
                sink.Add(new TimelineEventRecord(
                    UuidV7.NewUuidV7(nowUtc),
                    latestObs.PatientId,
                    latest.LocalDate,
                    "lab_rcv_excursion",
                    group.Key,
                    "present",
                    $"Significant RCV shift on {latestObs.DisplayNameEn}",
                    payload,
                    latest.ObservationRid,
                    nowUtc));
            }
        }
    }
}
