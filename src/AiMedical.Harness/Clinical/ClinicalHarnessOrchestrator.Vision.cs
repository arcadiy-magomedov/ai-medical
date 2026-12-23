using System.Globalization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Observability;
using AiMedical.Harness.Security;

namespace AiMedical.Harness.Clinical;

public sealed partial class ClinicalHarnessOrchestrator
{
    private const string VisionIntakeInstructions =
        "You are ClinicalVisionIntake, a privacy-preserving medical vision intake module. " +
        "Classify the attached image(s) into 'physical_finding_or_skin' (any photo of skin, face, rash, lesion, swelling, wound, eye, throat, or patient-submitted physical presentation), " +
        "'clinical_document_or_device' (photo or scan of a printed lab report, prescription, clinical note, imaging report, or medical device screen such as a blood pressure monitor or glucometer), " +
        "or 'unreadable_or_non_clinical'. " +
        "STRICT PRIVACY & CLINICAL RULES: " +
        "(1) NEVER perform biometric facial recognition or guess who a person is. " +
        "(2) For 'physical_finding_or_skin', write an objective, PII-free English clinical visual description in VisualObservationSummary covering anatomical region, visible morphology (e.g., erythema, papules, vesicles, scaling, plaques, swelling, or absence of obvious focal lesions), borders, symmetry, and image-quality/lighting limitations; set HasVisibleUrgentWarningSign=true ONLY for visible acute warning signs (lip/tongue/airway angioedema, mucosal blistering/sloughing, non-blanching purpuric appearance, severe periorbital swelling). " +
        "(3) For 'clinical_document_or_device', copy visible printed laboratory/vital rows verbatim into TableReadings (zero code guessing), copy structured diagnoses/medications/imaging findings/follow-ups into ProseFacts with exact VerbatimQuote strings, and extract printed patient header name and date of birth ONLY if printed on the document.";

    /// <inheritdoc />
    public async Task<ClinicalVisionIntakeResultDto> AnalyzeUploadedImagesAsync(
        IPatientClinicalScope scope,
        IReadOnlyList<AgentImageAttachment> imageAttachments,
        string? userCaption = null,
        IReadOnlyCollection<string>? knownPatientNames = null,
        ITurnProgressSink? progressSink = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(imageAttachments);
        if (imageAttachments.Count == 0)
        {
            throw new ArgumentException("At least one sanitized image attachment is required.", nameof(imageAttachments));
        }

        PatientProfile profile = await scope.GetPatientProfileAsync(ct).ConfigureAwait(false);
        IReadOnlyList<string> documentNames = await scope.GetVerifiedDocumentNamesAsync(ct).ConfigureAwait(false);
        ExactClinicalAge currentAge = profile.GetCurrentAge(_timeProvider);
        string detectedLocale = _languageMirroring.DetectUserTurnLocale(
            userCaption ?? string.Empty,
            scope.ExecutionScope.DetectedTurnLanguage);

        await ReportVisionStageAsync(progressSink, detectedLocale, ct).ConfigureAwait(false);

        IReadOnlySet<string> knownNames = ResolveTurnKnownPatientNames(profile, documentNames, knownPatientNames);
        string scrubbedCaption = string.IsNullOrWhiteSpace(userCaption)
            ? "(no user caption provided)"
            : _piiScrubber.Scrub(userCaption, knownNames);

        string prompt = string.Create(
            CultureInfo.InvariantCulture,
            $"PatientMode: {currentAge.Mode} (Age={currentAge.Years}y)\nUserLocale: {detectedLocale}\nUserCaption: {scrubbedCaption}\nInspect {imageAttachments.Count} attached image(s) and return the structured ClinicalVisionIntakeResultDto.");

        var request = new AgentTurnRequest(
            Role: AgentRoleKind.ClinicalVisionIntake,
            ModelSlot: AgentModelSlot.PrimaryVision,
            SystemInstructions: VisionIntakeInstructions + " " + SafetyDisclaimers.ProfessionalPlainTextToneRule,
            ScrubbedUserPrompt: prompt,
            AllowedTools: [],
            TargetLocale: detectedLocale,
            Timeout: TimeSpan.FromMinutes(2),
            KnownPatientNames: knownNames,
            ProgressSink: progressSink,
            ImageAttachments: imageAttachments);

        TelemetryPersistenceScope telemetryScope = AiMedicalTelemetry.BeginPersistenceScope(ControlPlane, _timeProvider);
        await using (telemetryScope.ConfigureAwait(false))
        {
            ClinicalVisionIntakeResultDto raw = await AgentTurnTelemetryExecutor
                .ExecuteStageAsync<ClinicalVisionIntakeResultDto>(_transport, request, _timeProvider, _logger, ct)
                .ConfigureAwait(false);

            return SanitizeVisionIntakeResult(raw, knownNames);
        }
    }

    private ClinicalVisionIntakeResultDto SanitizeVisionIntakeResult(
        ClinicalVisionIntakeResultDto raw,
        IReadOnlySet<string> knownNames)
    {
        IReadOnlySet<string> expandedNames = string.IsNullOrWhiteSpace(raw.ExtractedHeaderName)
            ? knownNames
            : LlmPromptPiiScrubber.ExpandKnownPatientNames(knownNames, [raw.ExtractedHeaderName]);

        string cleanSummary = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(
            _piiScrubber.Scrub(raw.VisualObservationSummary ?? string.Empty, expandedNames)).Trim();
        string? cleanFacility = string.IsNullOrWhiteSpace(raw.SourceFacilityName)
            ? null
            : _piiScrubber.Scrub(raw.SourceFacilityName, expandedNames).Trim();

        List<VisionExtractedReadingDto> cleanReadings = (raw.TableReadings ?? [])
            .Select(r => r with
            {
                PanelHeadingText = _piiScrubber.Scrub(r.PanelHeadingText ?? string.Empty, expandedNames).Trim(),
                NameText = _piiScrubber.Scrub(r.NameText ?? string.Empty, expandedNames).Trim(),
                ValueText = _piiScrubber.Scrub(r.ValueText ?? string.Empty, expandedNames).Trim(),
                UnitText = (r.UnitText ?? string.Empty).Trim(),
                RefRangeText = (r.RefRangeText ?? string.Empty).Trim(),
                PrintedFlagText = (r.PrintedFlagText ?? string.Empty).Trim(),
            })
            .Where(static r => r.NameText.Length > 0 && r.ValueText.Length > 0)
            .ToList();

        List<VisionExtractedFactDto> cleanFacts = (raw.ProseFacts ?? [])
            .Select(f => f with
            {
                VerbatimQuote = _piiScrubber.Scrub(f.VerbatimQuote ?? string.Empty, expandedNames).Trim(),
                NameText = _piiScrubber.Scrub(f.NameText ?? string.Empty, expandedNames).Trim(),
                ValueText = _piiScrubber.Scrub(f.ValueText ?? string.Empty, expandedNames).Trim(),
                UnitText = (f.UnitText ?? string.Empty).Trim(),
                Polarity = NormalizeVisionFactPolarity(f.Polarity),
            })
            .Where(static f => f.NameText.Length > 0)
            .ToList();

        return raw with
        {
            VisualObservationSummary = cleanSummary,
            SourceFacilityName = cleanFacility,
            TableReadings = cleanReadings,
            ProseFacts = cleanFacts,
        };
    }

    private static string NormalizeVisionFactPolarity(string? polarity)
    {
        string normalized = (polarity ?? string.Empty).Trim().ToUpperInvariant();
        return normalized switch
        {
            "ABSENT_NEGATED" or "NEGATED" or "ABSENT" => "absent_negated",
            "RESOLVED" => "resolved",
            "HISTORICAL" or "PAST" => "historical",
            _ => "present",
        };
    }

    private static ValueTask ReportVisionStageAsync(
        ITurnProgressSink? sink,
        string locale,
        CancellationToken ct)
    {
        if (sink is null)
        {
            return ValueTask.CompletedTask;
        }

        string status = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Осматриваю прикреплённое изображение...",
            LanguageMirroringService.CzechLocale => "Prohlížím přiložený snímek...",
            _ => "Inspecting attached image...",
        };

        return sink.ReportStageAsync(status, ct);
    }
}
