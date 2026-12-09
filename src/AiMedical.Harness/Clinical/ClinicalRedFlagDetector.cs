using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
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

        if (observations is { Count: > 0 })
        {
            EvaluatePanicLabObservations(observations, currentAge, patientBirthDate, codes, panicObsIds, provenanceIds);
        }

        bool hasPanicLab = panicObsIds.Count > 0;
        return new ClinicalRedFlagDetectionResult(
            IsEmergencyTriggered: hasAcuteSymptomRedFlag || hasPanicLab,
            HasAcuteSymptomRedFlag: hasAcuteSymptomRedFlag,
            HasPanicLabThreshold: hasPanicLab,
            TriggerCodes: codes,
            TriggeringObservationIds: panicObsIds,
            TriggeringProvenanceIds: provenanceIds);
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

    private static void EvaluateSymptomRedFlags(string? text, ExactClinicalAge currentAge, List<string> codes)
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

        if (currentAge.TotalDays < 90 && InfantFeverRegex().IsMatch(text))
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
        List<string> provenanceIds)
    {
        foreach (LabObservationRecord obs in observations)
        {
            CheckSingleObservationForPanic(obs, currentAge, patientBirthDate, codes, panicObsIds, provenanceIds);
        }
    }

    private static void CheckSingleObservationForPanic(
        LabObservationRecord obs,
        ExactClinicalAge currentAge,
        DateOnly? birthDate,
        List<string> codes,
        List<Guid> panicObsIds,
        List<string> provenanceIds)
    {
        bool flaggedOnRecord = obs.EvaluatedAbnormalFlag is LabAbnormalityClassification.CriticalPanicLow or LabAbnormalityClassification.CriticalPanicHigh;
        decimal? val = obs.NumericValueCanonical ?? obs.NumericValueRaw;
        string? unit = obs.CanonicalUcumUnit?.Value ?? obs.RawUnit;

        if (obs.LoincCode is not null && val.HasValue && !string.IsNullOrWhiteSpace(unit))
        {
            DateOnly obsDate = DateOnly.FromDateTime(obs.SpecimenCollectedAtUtc.UtcDateTime);
            ExactClinicalAge obsAge = birthDate.HasValue && obsDate >= birthDate.Value
                ? ExactClinicalAge.FromBirthDate(birthDate.Value, obsDate)
                : currentAge;

            CalculationOutcome<PanicThresholdEvaluation> outcome = ClinicalPanicThresholds.Evaluate(
                obs.LoincCode,
                val.Value,
                unit,
                obsAge,
                obs.EffectiveReferenceRangeHigh ?? obs.LabReferenceRangeHigh);

            if (outcome.IsSuccess && outcome.Value is { IsCriticalPanic: true } panic)
            {
                AddUnique(codes, panic.PanicCode ?? "RED_FLAG_CRITICAL_PANIC_LAB");
                AddUniqueGuid(panicObsIds, obs.ObservationId);
                AddUnique(provenanceIds, outcome.CalculationProvenanceId);
                return;
            }
        }

        if (flaggedOnRecord)
        {
            AddUnique(codes, "RED_FLAG_CRITICAL_PANIC_LAB");
            AddUniqueGuid(panicObsIds, obs.ObservationId);
        }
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
