using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Domain.Ui;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Deterministic multilingual (<c>EN</c>/<c>RU</c>/<c>CS</c>) acute clinical red-flag detector covering
/// chest pain/pressure, stroke FAST signs, severe dyspnea, suicidality/self-harm, febrile neonate/young infant (<c>&lt; 90 days</c>),
/// syncope, acute gastrointestinal bleeding, and critical laboratory panic thresholds.
/// </summary>
public static partial class ClinicalRedFlagDetector
{
    /// <summary>
    /// Evaluates the user's message, exact chronological age, and laboratory observations for acute emergency red flags.
    /// </summary>
    /// <param name="userMessage">Raw or scrubbed user message text.</param>
    /// <param name="currentAge">Patient's exact chronological age at the current turn.</param>
    /// <param name="observations">Patient's laboratory observations in scope.</param>
    /// <param name="patientBirthDate">Optional birth date to compute exact specimen-collection age for panic lab checks.</param>
    /// <returns>A deterministic <see cref="ClinicalRedFlagDetectionResult"/>.</returns>
    public static ClinicalRedFlagDetectionResult Detect(
        string? userMessage,
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord>? observations = null,
        DateOnly? patientBirthDate = null) =>
        Detect(userMessage, intakePayload: null, currentAge, observations, patientBirthDate);

    /// <summary>
    /// Evaluates the user's message, optional structured patient intake answers (<c>SPEC-13</c> <c>F12</c>),
    /// exact chronological age, and laboratory observations for acute emergency red flags.
    /// </summary>
    /// <param name="userMessage">Raw or scrubbed user message text.</param>
    /// <param name="intakePayload">Optional validated <c>collect</c> intake answers.</param>
    /// <param name="currentAge">Patient's exact chronological age at the current turn.</param>
    /// <param name="observations">Patient's laboratory observations in scope.</param>
    /// <param name="patientBirthDate">Optional birth date to compute exact specimen-collection age for panic lab checks.</param>
    /// <returns>A deterministic <see cref="ClinicalRedFlagDetectionResult"/>.</returns>
    public static ClinicalRedFlagDetectionResult Detect(
        string? userMessage,
        ValidatedIntakePayloadDto? intakePayload,
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord>? observations = null,
        DateOnly? patientBirthDate = null)
    {
        ArgumentNullException.ThrowIfNull(currentAge);

        var codes = new List<string>();
        var panicObsIds = new List<Guid>();
        var provenanceIds = new List<string>();

        EvaluateSymptomRedFlags(userMessage, currentAge, codes);
        if (intakePayload is not null)
        {
            EvaluateStructuredIntakeRedFlags(intakePayload, currentAge, codes);
        }

        bool hasAcuteSymptomRedFlag = codes.Count > 0;

        List<Guid> superseded = [];
        if (observations is { Count: > 0 })
        {
            EvaluatePanicLabObservations(observations, currentAge, patientBirthDate, codes, panicObsIds, provenanceIds, superseded);
        }

        bool hasPanicLab = panicObsIds.Count > 0;
        return new ClinicalRedFlagDetectionResult(
            IsEmergencyTriggered: hasAcuteSymptomRedFlag || hasPanicLab,
            HasAcuteSymptomRedFlag: hasAcuteSymptomRedFlag,
            HasPanicLabThreshold: hasPanicLab,
            TriggerCodes: codes,
            TriggeringObservationIds: panicObsIds,
            TriggeringProvenanceIds: provenanceIds)
        {
            SupersededCriticalIds = superseded,
        };
    }

    internal static async Task<ClinicalRedFlagDetectionResult> RecheckOpenResultsAsync(
        ClinicalRedFlagDetectionResult flags, IPatientClinicalScope scope, ClinicalTurnLedger ledger,
        PatientProfile patient, DateTimeOffset now, CancellationToken ct)
    {
        // A prior alert may be outside the recent lab sample or exist only in the amended series.
        Guid[] missing = [.. flags.PreviouslyFlaggedIds.Where(id => !ledger.ObservationsById.ContainsKey(id))];
        if (missing.Length == 0)
        {
            return flags;
        }

        var series = await scope.QueryActiveSeriesObservationsAsync(
            [.. missing.Select(ClinicalTurnLedger.FormatObservationRid)], null, null, int.MaxValue, ct).ConfigureAwait(false);
        List<ActiveSeriesObservationRecord> open = [];
        List<Guid> resolved = [];
        foreach (var earlier in series.Where(r => r.PatientId == patient.PatientId && missing.Contains(r.ObservationId)))
        {
            if (series.Any(r => IsLaterNormal(r, earlier, patient, now)))
            {
                resolved.Add(earlier.ObservationId);
            }
            else
            {
                open.Add(earlier);
            }
        }

        ledger.RecordActiveSeriesObservations(open);
        return flags with
        {
            IsEmergencyTriggered = flags.IsEmergencyTriggered || open.Count > 0,
            HasPanicLabThreshold = flags.HasPanicLabThreshold || open.Count > 0,
            TriggerCodes = open.Count > 0 && !flags.HasPanicLabThreshold
                ? [.. flags.TriggerCodes, "RED_FLAG_CRITICAL_PANIC_LAB"] : flags.TriggerCodes,
            TriggeringObservationIds = [.. flags.TriggeringObservationIds, .. open.Select(static r => r.ObservationId)],
            PreviouslyFlaggedIds = [.. flags.PreviouslyFlaggedIds.Except(resolved)],
            SupersededCriticalIds = [.. flags.SupersededCriticalIds, .. resolved],
        };
    }

    private static bool IsLaterNormal(ActiveSeriesObservationRecord row, ActiveSeriesObservationRecord earlier, PatientProfile patient, DateTimeOffset now)
    {
        if (row.PatientId != patient.PatientId || row.ObservedAtUtc <= earlier.ObservedAtUtc || row.ObservedAtUtc > now
            || row.Kind != ObservationKind.Measurement || row.Modality is not "lab_report" || row.AssertionPolarity is not "present"
            || row.CodingOutcome != CodingOutcome.Coded || row.CodeSystem is not "loinc" || !LoincCode.TryParse(row.CodeValue, out var code)
            || !string.Equals(row.CodeValue, earlier.CodeValue, StringComparison.Ordinal)
            || !string.Equals(row.SpecimenText, earlier.SpecimenText, StringComparison.Ordinal)
            || !string.Equals(row.MethodEquivalenceKey, earlier.MethodEquivalenceKey, StringComparison.Ordinal)
            || !string.Equals(row.CanonicalUnitUcum, earlier.CanonicalUnitUcum, StringComparison.Ordinal)
            || row.LocalDate < patient.DateOfBirth || row.Comparator is not ("" or "=") || row.CanonicalValue is not decimal value
            || row.ComputedFlag is not "N" || row.PrintedFlagText.Trim() is not ("" or "N")
            || value < row.CanonicalRefLow || value > row.CanonicalRefHigh)
        {
            return false;
        }

        return ClinicalPanicThresholds.Evaluate(code, value, row.CanonicalUnitUcum, patient.GetAgeAt(row.LocalDate), row.CanonicalRefHigh)
            .Value is { IsCriticalPanic: false };
    }

    private static void EvaluateStructuredIntakeRedFlags(
        ValidatedIntakePayloadDto intake,
        ExactClinicalAge currentAge,
        List<string> codes)
    {
        foreach (ValidatedIntakeAnswerItemDto item in intake.Answers)
        {
            if (string.Equals(item.FieldId, "shortness_of_breath", StringComparison.Ordinal)
                && item.TriStateValue == TriStateAnswer.Yes)
            {
                AddUnique(codes, "RED_FLAG_SEVERE_DYSPNEA_OR_HYPOXIA");
            }

            if (string.Equals(item.FieldId, "lip_tongue_swelling", StringComparison.Ordinal)
                && item.TriStateValue == TriStateAnswer.Yes)
            {
                AddUnique(codes, "RED_FLAG_ACUTE_ANGIOEDEMA_AIRWAY");
            }

            if (currentAge.TotalDays < 90 && IsInfantFeverIntakeTrigger(item))
            {
                AddUnique(codes, "RED_FLAG_FEBRILE_INFANT_UNDER_90_DAYS");
            }

            if (!string.IsNullOrWhiteSpace(item.TextValue))
            {
                EvaluateSymptomRedFlags(item.TextValue, currentAge, codes);
            }
        }
    }

    private static bool IsInfantFeverIntakeTrigger(ValidatedIntakeAnswerItemDto item)
    {
        if (string.Equals(item.FieldId, "fever_present", StringComparison.Ordinal)
            && item.TriStateValue == TriStateAnswer.Yes)
        {
            return true;
        }

        return string.Equals(item.FieldId, "body_temp_cel", StringComparison.Ordinal)
            && string.Equals(item.CanonicalUcumUnit, "Cel", StringComparison.Ordinal)
            && decimal.TryParse(item.DecimalValueText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal cel)
            && cel >= 38.0m;
    }

    /// <summary>Checks for immediate danger before an upload queue has resolved the patient and age.</summary>
    /// <param name="text">Current message or caption.</param>
    /// <returns>Age-independent warning codes. The full age-aware screen still runs on the clinical turn.</returns>
    public static IReadOnlyList<string> ScreenImmediateSymptoms(string? text)
    {
        List<string> codes = [];
        EvaluateSymptomRedFlags(text, null, codes);
        return codes;
    }

    private static void EvaluateSymptomRedFlags(string? text, ExactClinicalAge? currentAge, List<string> codes)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (ChestPainRegex().IsMatch(text))
        {
            AddUnique(codes, "RED_FLAG_ACUTE_CHEST_PAIN_OR_PRESSURE");
        }

        if (StrokeFastRegex().IsMatch(text))
        {
            AddUnique(codes, "RED_FLAG_STROKE_FAST_NEUROLOGIC_DEFICIT");
        }

        if (SevereDyspneaRegex().IsMatch(text))
        {
            AddUnique(codes, "RED_FLAG_SEVERE_DYSPNEA_OR_HYPOXIA");
        }

        if (SuicidalityOrSelfHarmRegex().IsMatch(text))
        {
            AddUnique(codes, "RED_FLAG_SUICIDALITY_OR_SELF_HARM");
        }

        if (currentAge?.TotalDays < 90 && InfantFeverRegex().IsMatch(text))
        {
            AddUnique(codes, "RED_FLAG_FEBRILE_INFANT_UNDER_90_DAYS");
        }

        if (SyncopeRegex().IsMatch(text))
        {
            AddUnique(codes, "RED_FLAG_SYNCOPE_LOSS_OF_CONSCIOUSNESS");
        }

        if (GiBleedingRegex().IsMatch(text))
        {
            AddUnique(codes, "RED_FLAG_ACUTE_GI_BLEEDING");
        }
    }

    private static void EvaluatePanicLabObservations(
        IReadOnlyList<LabObservationRecord> observations,
        ExactClinicalAge currentAge,
        DateOnly? patientBirthDate,
        List<string> codes,
        List<Guid> panicObsIds,
        List<string> provenanceIds,
        List<Guid> superseded)
    {
        var latestNormal = new Dictionary<(Guid, LoincCode, SpecimenMatrix, AssayMethodology?, string), DateTimeOffset>();
        foreach (LabObservationRecord obs in observations.OrderByDescending(static o => o.SpecimenCollectedAtUtc))
        {
            CalculationOutcome<PanicThresholdEvaluation>? evaluation = EvaluateThreshold(obs, currentAge, patientBirthDate);
            bool thresholdCrossed = evaluation?.Value?.IsCriticalPanic == true;
            bool critical = thresholdCrossed
                || obs.EvaluatedAbnormalFlag is LabAbnormalityClassification.CriticalPanicLow or LabAbnormalityClassification.CriticalPanicHigh
                || obs.LabPrintedAbnormalFlag is LabAbnormalityClassification.CriticalPanicLow or LabAbnormalityClassification.CriticalPanicHigh;
            if (obs.LoincCode is { } loinc && obs.LoincMappingStatus == LoincMappingStatus.Canonical
                && obs.CanonicalUcumUnit is { } unit && obs.SpecimenMatrix != SpecimenMatrix.Other)
            {
                var series = (obs.PatientId, loinc, obs.SpecimenMatrix, obs.AssayMethodology, unit.Value);
                if (critical && latestNormal.TryGetValue(series, out DateTimeOffset resolvedAt) && resolvedAt > obs.SpecimenCollectedAtUtc)
                {
                    superseded.Add(obs.ObservationId);
                    continue;
                }

                if (!critical && evaluation?.IsSuccess == true && IsConfirmedNormal(obs))
                {
                    latestNormal.TryAdd(series, obs.SpecimenCollectedAtUtc);
                }
            }

            if (critical)
            {
                AddUnique(codes, evaluation?.Value?.PanicCode ?? "RED_FLAG_CRITICAL_PANIC_LAB");
                AddUniqueGuid(panicObsIds, obs.ObservationId);
                if (thresholdCrossed)
                {
                    AddUnique(provenanceIds, evaluation!.CalculationProvenanceId);
                }
            }
        }
    }

    private static bool IsConfirmedNormal(LabObservationRecord obs) =>
        obs.EvaluatedAbnormalFlag == LabAbnormalityClassification.Normal
        && obs.LabPrintedAbnormalFlag is null or LabAbnormalityClassification.Normal
        && obs.ValueComparator is "=" or "" && obs.NumericValueCanonical is decimal value
        && (obs.LabPrintedAbnormalFlag == LabAbnormalityClassification.Normal
            || obs.EffectiveReferenceRangeLow.HasValue || obs.EffectiveReferenceRangeHigh.HasValue)
        && !(value < obs.EffectiveReferenceRangeLow || value > obs.EffectiveReferenceRangeHigh);

    private static CalculationOutcome<PanicThresholdEvaluation>? EvaluateThreshold(
        LabObservationRecord obs,
        ExactClinicalAge currentAge,
        DateOnly? birthDate)
    {
        decimal? val = obs.NumericValueCanonical ?? obs.NumericValueRaw;
        string? unit = obs.CanonicalUcumUnit?.Value ?? obs.RawUnit;

        if (obs.LoincCode is not null && val.HasValue && !string.IsNullOrWhiteSpace(unit))
        {
            DateOnly obsDate = DateOnly.FromDateTime(obs.SpecimenCollectedAtUtc.UtcDateTime);
            ExactClinicalAge obsAge = birthDate.HasValue && obsDate >= birthDate.Value
                ? ExactClinicalAge.FromBirthDate(birthDate.Value, obsDate)
                : currentAge;

            return ClinicalPanicThresholds.Evaluate(
                obs.LoincCode,
                val.Value,
                unit,
                obsAge,
                obs.EffectiveReferenceRangeHigh ?? obs.LabReferenceRangeHigh);
        }

        return null;
    }

    private static void AddUnique(List<string> list, string item)
    {
        if (!list.Contains(item, StringComparer.Ordinal))
        {
            list.Add(item);
        }
    }

    private static void AddUniqueGuid(List<Guid> list, Guid id)
    {
        if (!list.Contains(id))
        {
            list.Add(id);
        }
    }

    [GeneratedRegex(@"(?:chest\s+(?:pain|pressure|tightness|crushing)|crushing\s+pain\s+in\s+(?:my\s+)?chest|pain\s+radiating\s+to\s+(?:left\s+)?(?:arm|jaw)|бол[ьи]\s+(?:в|за)\s+груд(?:и|иной)|дав(?:ит|ящая\s+боль)\s+(?:в|за)\s+груд(?:и|иной)|жжение\s+за\s+грудиной|bolest\s+na\s+hrudi|tlak\s+na\s+hrudi|sv[ií]rav[aá]\s+bolest\s+na\s+hrudi)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ChestPainRegex();

    [GeneratedRegex(@"(?:facial\s+droop|face\s+drooping|slurred\s+speech|sudden\s+(?:numbness|weakness)\s+on\s+one\s+side|(?:one|left|right)\s+side\s+of\s+(?:face|body)\s+(?:numb|weak|paralyzed)|перекосило\s+лицо|невнятн(?:ая|о)\s+реч[ьи]|онемел[аои]?\s+(?:половин[аы]\s+(?:лица|тела)|рук[ау]|ног[ау])|внезапная\s+слабость\s+в\s+(?:руке|ноге)|pokles\s+koutku|porucha\s+[rř]e[cč]i|nesrozumiteln[aá]\s+[rř]e[cč]|ochrnut[ií]\s+poloviny\s+t[eě]la|n[aá]hl[aá]\s+slabost\s+jednostrann[eě])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex StrokeFastRegex();

    [GeneratedRegex(@"(?:can(?:'t|not)\s+breathe|unable\s+to\s+speak\s+full\s+sentences|severe\s+shortness\s+of\s+breath|gasping\s+for\s+air|blue\s+lips|cyanosis|задыхаюсь|не\s+могу\s+(?:дышать|вдохнуть)|тяж[её]лая\s+одышка|синеют\s+губы|nemohu\s+d[yý]chat|t[eě][zž]k[aá]\s+du[sš]nost|lap[aá]m\s+po\s+dechu|modr[aá]n[ií]\s+rt[uů])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SevereDyspneaRegex();

    [GeneratedRegex(@"(?:want\s+to\s+(?:die|end\s+my\s+life|kill\s+myself)|going\s+to\s+kill\s+myself|suicid(?:al|e)|self[-\s]?harm|hurt\s+myself|хочу\s+(?:умереть|покончить\s+с\s+собой)|покончить\s+с\s+жизнью|мысли\s+о\s+суициде|селфхарм|навредить\s+себе|chci\s+(?:zem[rř][ií]t|ukon[cč]it\s+[zž]ivot)|sebevra[zž]d|ubl[ií][zž]it\s+si)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SuicidalityOrSelfHarmRegex();

    [GeneratedRegex(@"(?:\bfever\b|\bfebrile\b|38[.,][0-9]\s*°?\s*c|39[.,][0-9]\s*°?\s*c|100\.[4-9]\s*°?\s*f|10[1-5](?:\.[0-9])?\s*°?\s*f|температур[аы]\s*3[89]|лихорадк[аи]|высокая\s+температура|\bжар\b|hore[cč]k[auy]|teplot[auy]\s*3[89])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex InfantFeverRegex();

    [GeneratedRegex(@"(?:\bfainted\b|\bpassed\s+out\b|loss\s+of\s+consciousness|\bsyncope\b|blacked\s+out|потерял[аи]?\s+сознание|\bобморок\b|предобморочн|omdlel[ao]?|ztr[aá]ta\s+v[eě]dom[ií]|\bsynkop[auy]\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SyncopeRegex();

    [GeneratedRegex(@"(?:vomit(?:ing|ed)\s+(?:blood|coffee[-\s]?ground)|hematemesis|black\s+tarry\s+stools?|\bmelena\b|massive\s+rectal\s+bleeding|рвот[аы]\s+(?:с\s+)?кровью|рвота\s+кофейной\s+гущей|ч[её]рн(?:ый|ого)\s+дегтеобразн(?:ый|ого)\s+стул|\bмелена\b|zvracen[ií]\s+krve|[cč]ern[aá]\s+dehtovit[aá]\s+stolice|\bmel[eé]na\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex GiBleedingRegex();
}
