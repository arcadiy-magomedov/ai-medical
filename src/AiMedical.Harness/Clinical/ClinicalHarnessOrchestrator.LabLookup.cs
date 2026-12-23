using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Harness.Localization;

namespace AiMedical.Harness.Clinical;

public sealed partial class ClinicalHarnessOrchestrator
{
    private async Task<(ClinicalTurnResultDto? Reply, ClinicalRedFlagDetectionResult Flags)> TryQuickTurnAsync(
        ClinicalScopedToolContext ctx,
        PatientProfile profile,
        ExactClinicalAge age,
        string message,
        ClinicalRedFlagDetectionResult redFlags,
        CancellationToken ct)
    {
        AnalyteCatalogMatch? analyte = await MatchLabRequestAsync(message, ctx.TargetLocale, ct).ConfigureAwait(false);
        if (analyte is null)
        {
            return (await TryRunDialogueAsync(ctx, profile, age, message, redFlags, ct).ConfigureAwait(false), redFlags);
        }

        // Read active revisions, not the prompt's sample or an older superseded PDF row.
        IReadOnlyList<ActiveSeriesObservationRecord> rows = await ctx.Scope
            .QueryActiveSeriesObservationsAsync([analyte.LoincCode.Value], null, null, 2, ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return (await TryRunDialogueAsync(ctx, profile, age, message, redFlags, ct).ConfigureAwait(false), redFlags);
        }

        ActiveSeriesObservationRecord lab = rows[^1];
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (!IsVerifiedMeasurement(lab, analyte, profile, now) || lab.CanonicalValue is not decimal value)
        {
            return (null, redFlags);
        }

        ctx.Ledger.RecordActiveSeriesObservations([lab]);
        CalculationOutcome<PanicThresholdEvaluation> safety = ClinicalPanicThresholds.Evaluate(
            analyte.LoincCode, value, lab.CanonicalUnitUcum, profile.GetAgeAt(lab.LocalDate), lab.CanonicalRefHigh);
        if (lab.ComputedFlag is "LL" or "HH" || lab.PrintedFlagText.Trim() is "LL" or "HH" || safety.Value?.IsCriticalPanic == true)
        {
            var critical = redFlags with
            {
                HasPanicLabThreshold = true,
                IsEmergencyTriggered = true,
                TriggerCodes = [safety.Value?.PanicCode ?? "RED_FLAG_CRITICAL_PANIC_LAB"],
                TriggeringObservationIds = [lab.ObservationId],
                TriggeringProvenanceIds = safety.Value?.IsCriticalPanic == true ? [safety.CalculationProvenanceId] : [],
            };
            RegisterRedFlagProvenance(critical, ctx.Ledger);
            return (null, critical);
        }

        if (safety.Value is null || !safety.IsSuccess || (rows.Count > 1 && rows[^2].ObservedAtUtc >= lab.ObservedAtUtc)
            || (lab.Comparator is "<" or "<=" && safety.Value.CriticalLowBelow.HasValue)
            || (lab.Comparator is ">" or ">=" && safety.Value.CriticalHighAtOrAbove.HasValue))
        {
            return (null, redFlags);
        }

        return (BuildLabReply(ctx, age, message, redFlags, analyte, lab), redFlags);
    }

    private async Task<AnalyteCatalogMatch?> MatchLabRequestAsync(string message, string locale, CancellationToken ct)
    {
        if (_ontologyCatalog is null || message.Length > 140)
        {
            return null;
        }

        Match request = LatestLabRequestRegex().Match(message.Trim());
        if (!request.Success)
        {
            return null;
        }

        string label = request.Groups["label"].Value.Trim();
        AnalyteCatalogMatch? match = await _ontologyCatalog.LookupAnalyteAsync(label, null, locale, ct).ConfigureAwait(false);
        return match?.MappingStatus == LoincMappingStatus.Canonical && string.Equals(label, match.MatchedSynonym, StringComparison.OrdinalIgnoreCase)
            ? match : null;
    }

    private ClinicalTurnResultDto? BuildLabReply(
        ClinicalScopedToolContext ctx, ExactClinicalAge age, string message, ClinicalRedFlagDetectionResult redFlags,
        AnalyteCatalogMatch analyte, ActiveSeriesObservationRecord lab)
    {
        string statement = FormatVerifiedValue(analyte.MatchedSynonym, lab, ctx.TargetLocale);
        var claim = new ClinicalClaimDto(UuidV7.NewUuidV7(_timeProvider.GetUtcNow()), ClinicalAdviceSection.Labs,
            ClinicalClaimKind.PatientObservation, statement, [lab.ObservationId], [], []);
        var advice = new GroundedClinicalAdviceDto(ctx.TargetLocale, false, null, [claim], [],
            SafetyDisclaimers.GetClinicalDisclaimer(ctx.TargetLocale, age.IsPediatric));
        EntailmentVerdictDto verdict = _entailmentGate.EvaluateDeterministic(advice, ctx.Ledger, age, ctx.TargetLocale, redFlags, message);
        if (!verdict.IsApproved)
        {
            RecordClinicalDefects(verdict);
            return null;
        }

        RecordClinicalGateOutcome("lab_lookup", "allow", AiMedicalTelemetry.OutcomeApprovedFirstPass, advice, verdict, []);
        return new ClinicalTurnResultDto(advice, verdict, redFlags, [], false, 0) { Route = ClinicalReplyRoute.LabLookup };
    }

    private static bool IsVerifiedMeasurement(ActiveSeriesObservationRecord lab, AnalyteCatalogMatch analyte, PatientProfile profile, DateTimeOffset now) =>
        lab.PatientId == profile.PatientId && lab.Kind == ObservationKind.Measurement && lab.Modality is "lab_report"
        && lab.CodingOutcome == CodingOutcome.Coded && lab.CodeSystem is "loinc" && string.Equals(lab.CodeValue, analyte.LoincCode.Value, StringComparison.Ordinal)
        && lab.AssertionPolarity is "present" && lab.ValueKind == ObservationValueKind.Quantity && !string.IsNullOrWhiteSpace(lab.CanonicalUnitUcum)
        && lab.LocalDate >= profile.DateOfBirth && lab.ObservedAtUtc <= now && lab.LocalDate <= DateOnly.FromDateTime(now.UtcDateTime);

    private static string FormatVerifiedValue(string label, ActiveSeriesObservationRecord lab, string locale)
    {
        bool usePrinted = lab.NumericValue.HasValue && !string.IsNullOrWhiteSpace(lab.UnitText);
        decimal? value = usePrinted ? lab.NumericValue : lab.CanonicalValue;
        string unit = usePrinted ? lab.UnitText : lab.CanonicalUnitUcum;
        string comparator = lab.Comparator is "=" ? string.Empty : lab.Comparator;
        string formatted = value?.ToString(CultureInfo.GetCultureInfo(locale)) ?? string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"{label}: {comparator}{formatted} {unit} ({lab.LocalDate:yyyy-MM-dd}).");
    }

    [GeneratedRegex(@"^(?:(?:what(?:'s| is| was)|show(?: me)?|tell me|give me)\s+)?(?:my\s+)?(?:last|latest|most recent)\s+(?<label>[\p{L}\d ()-]+?)(?:\s+(?:result|value|level))?[?.!]*$|" +
        @"^(?:(?:какой|каким|какая|какое|покажи)(?: был[ао]?)?(?: у меня| мне)? |jak[áýé] (?:byl[ao]? |je )?|ukaž (?:mi )?)?(?:мой |моя |мое |můj |moje )?(?:последн(?:ий|ее|яя)|poslední|nejnovější)\s+(?<label>[\p{L}\d ()-]+?)[?.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 300)]
    private static partial Regex LatestLabRequestRegex();
}
