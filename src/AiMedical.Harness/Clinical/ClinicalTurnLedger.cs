using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.ClinicalEngine.Calculators;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Domain.Steward;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Security;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Thread-safe per-turn provenance and record ledger tracking every <see cref="LabObservationRecord"/>,
/// verified <see cref="ClinicalDocumentRecord"/>, deterministic <c>AiMedical.ClinicalEngine</c> calculation provenance ID,
/// <see cref="EvidenceChunk"/>, regimen, anthropometric measurement, and interference alert retrieved during a clinical turn.
/// </summary>
public sealed class ClinicalTurnLedger
{
    /// <summary>
    /// Maximum scrubbed character length emitted per clinical document excerpt in prompt context.
    /// </summary>
    public const int MaxDocumentExcerptChars = 4000;

    private readonly Lock _profileLock = new();
    private readonly ConcurrentDictionary<Guid, LabObservationRecord> _observations = new();
    private readonly ConcurrentDictionary<Guid, ActiveSeriesObservationRecord> _activeSeriesObservations = new();
    private readonly ConcurrentDictionary<Guid, ClinicalDocumentRecord> _documents = new();
    private readonly ConcurrentDictionary<string, string> _calculations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, EvidenceChunk> _evidenceChunks = new();
    private readonly ConcurrentDictionary<Guid, MedicationRegimenRecord> _medications = new();
    private readonly ConcurrentDictionary<Guid, MedicationPlanRecord> _medicationPlans = new();
    private readonly ConcurrentDictionary<Guid, AnthropometricEntry> _anthropometrics = new();
    private readonly ConcurrentDictionary<Guid, SymptomEpisodeRecord> _symptoms = new();
    private readonly ConcurrentDictionary<Guid, PatientIntakeSubmissionRecord> _intakeSubmissions = new();
    private readonly ConcurrentBag<LabInterferenceAlert> _interferenceAlerts = [];
    private readonly ConcurrentBag<PanicThresholdEvaluation> _panicEvaluations = [];
    private readonly ConcurrentQueue<SpecialistReferralDto> _referrals = new();
    private PatientProfile? _latestPatientProfile;
    private StewardClinicalPassportDto? _stewardPassport;
    private string? _specialtyDossierSummary;
    private string? _activeCopilotSessionId;

    internal ClinicalDialogueContext? Dialogue { get; set; }

    internal IReadOnlyList<Guid> FocusDocumentIds { get; init; } = [];

    /// <summary>
    /// Gets the active purpose-isolated <c>CopilotSessionId</c> bound for this turn, if recorded (<c>SPEC-14</c>).
    /// </summary>
    public string? ActiveCopilotSessionId
    {
        get
        {
            lock (_profileLock)
            {
                return _activeCopilotSessionId;
            }
        }
    }

    /// <summary>
    /// Gets the deterministic specialty-curated clinical dossier hydrated for the active specialist persona (<c>SPEC-14</c>).
    /// </summary>
    public string? SpecialtyDossierSummary
    {
        get
        {
            lock (_profileLock)
            {
                return _specialtyDossierSummary;
            }
        }
    }

    /// <summary>
    /// Gets structured <see cref="SpecialistReferralDto"/> items emitted via <c>refer_to_specialist</c> during the turn (<c>SPEC-14</c>).
    /// </summary>
    public IReadOnlyList<SpecialistReferralDto> RecordedReferrals => _referrals.ToArray();

    /// <summary>
    /// Records the active purpose-isolated <c>CopilotSessionId</c> bound for this turn.
    /// </summary>
    /// <param name="copilotSessionId">Active purpose-isolated session identifier.</param>
    public void RecordActiveCopilotSessionId(string copilotSessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(copilotSessionId);
        lock (_profileLock)
        {
            _activeCopilotSessionId = copilotSessionId;
        }
    }

    /// <summary>
    /// Records the specialty-curated clinical dossier text for the active persona.
    /// </summary>
    /// <param name="dossier">PII-scrubbed specialty dossier summary.</param>
    public void RecordSpecialtyDossier(string dossier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dossier);
        lock (_profileLock)
        {
            _specialtyDossierSummary = dossier;
        }
    }

    /// <summary>
    /// Records a structured <see cref="SpecialistReferralDto"/> emitted during a General Physician turn.
    /// </summary>
    /// <param name="referral">Structured referral payload.</param>
    public void RecordReferral(SpecialistReferralDto referral)
    {
        ArgumentNullException.ThrowIfNull(referral);
        _referrals.Enqueue(referral);
    }

    /// <summary>
    /// Gets the verified <c>Steward 2.0</c> clinical passport hydrated for the turn, if any.
    /// </summary>
    public StewardClinicalPassportDto? StewardPassport
    {
        get
        {
            lock (_profileLock)
            {
                return _stewardPassport;
            }
        }
    }

    /// <summary>
    /// Records the verified <c>Steward 2.0</c> clinical passport for the turn.
    /// </summary>
    /// <param name="passport">Verified passport projection.</param>
    public void RecordStewardPassport(StewardClinicalPassportDto passport)
    {
        ArgumentNullException.ThrowIfNull(passport);
        lock (_profileLock)
        {
            _stewardPassport = passport;
        }
    }

    /// <summary>
    /// Gets the latest in-turn <see cref="PatientProfile"/> snapshot (including conversational demographic updates), if recorded.
    /// </summary>
    public PatientProfile? LatestPatientProfile
    {
        get
        {
            lock (_profileLock)
            {
                return _latestPatientProfile;
            }
        }
    }

    /// <summary>
    /// Gets all laboratory observations loaded during the turn keyed by <see cref="LabObservationRecord.ObservationId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, LabObservationRecord> ObservationsById => _observations;

    /// <summary>
    /// Gets all active Schema v3 series observations loaded during the turn keyed by <see cref="ActiveSeriesObservationRecord.ObservationId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, ActiveSeriesObservationRecord> ActiveSeriesObservationsById => _activeSeriesObservations;

    /// <summary>
    /// Gets all verified clinical documents loaded during the turn keyed by <see cref="ClinicalDocumentRecord.DocumentId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, ClinicalDocumentRecord> DocumentsById => _documents;

    /// <summary>
    /// Gets all deterministic <c>AiMedical.ClinicalEngine</c> calculation provenance IDs computed during the turn mapped to their summary description.
    /// </summary>
    public IReadOnlyDictionary<string, string> CalculationsByProvenanceId => _calculations;

    /// <summary>
    /// Gets all <see cref="EvidenceChunk"/> records retrieved during the turn keyed by <see cref="EvidenceChunk.ChunkId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, EvidenceChunk> EvidenceChunksById => _evidenceChunks;

    /// <summary>
    /// Gets all medication and supplement regimens loaded during the turn keyed by <see cref="MedicationRegimenRecord.RegimenId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, MedicationRegimenRecord> MedicationsById => _medications;

    /// <summary>
    /// Gets all Schema v3 medication plans loaded during the turn keyed by <see cref="MedicationPlanRecord.PlanId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, MedicationPlanRecord> MedicationPlansById => _medicationPlans;

    /// <summary>
    /// Gets all anthropometric measurements loaded during the turn keyed by <see cref="AnthropometricEntry.MeasurementId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, AnthropometricEntry> AnthropometricsById => _anthropometrics;

    /// <summary>
    /// Gets all symptom episodes loaded during the turn keyed by <see cref="SymptomEpisodeRecord.EpisodeId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, SymptomEpisodeRecord> SymptomsById => _symptoms;

    /// <summary>
    /// Gets all patient-reported intake submissions registered during the turn keyed by <see cref="PatientIntakeSubmissionRecord.SubmissionId"/> (<c>SPEC-13</c> <c>F7</c>).
    /// </summary>
    public IReadOnlyDictionary<Guid, PatientIntakeSubmissionRecord> IntakeSubmissionsById => _intakeSubmissions;

    /// <summary>
    /// Gets all pre-analytical medication/supplement assay interference alerts detected during the turn.
    /// </summary>
    public IReadOnlyCollection<LabInterferenceAlert> InterferenceAlerts => _interferenceAlerts;

    /// <summary>
    /// Gets all critical panic threshold evaluations triggered during the turn.
    /// </summary>
    public IReadOnlyCollection<PanicThresholdEvaluation> PanicEvaluations => _panicEvaluations;

    /// <summary>
    /// Formats the deterministic provenance identifier for a verified <see cref="ClinicalDocumentRecord"/> (<c>doc-&lt;uuid&gt;</c>).
    /// </summary>
    /// <param name="documentId">Document UUIDv7 identifier.</param>
    /// <returns>The canonical <c>doc-&lt;uuid&gt;</c> provenance string.</returns>
    public static string FormatDocumentProvenanceId(Guid documentId) =>
        $"doc-{UuidV7.FormatCanonical(documentId)}";

    /// <summary>
    /// Formats the Schema v3 citation RID for an <see cref="ActiveSeriesObservationRecord"/> (<c>obs:&lt;uuid&gt;</c>).
    /// </summary>
    /// <param name="observationId">Observation UUIDv7 identifier.</param>
    /// <returns>The canonical <c>obs:&lt;uuid&gt;</c> RID string.</returns>
    public static string FormatObservationRid(Guid observationId) =>
        $"obs:{UuidV7.FormatCanonical(observationId)}";

    /// <summary>
    /// Formats the Schema v3 citation RID for a <see cref="ClinicalDocumentRecord"/> (<c>doc:&lt;uuid&gt;</c>).
    /// </summary>
    /// <param name="documentId">Document UUIDv7 identifier.</param>
    /// <returns>The canonical <c>doc:&lt;uuid&gt;</c> RID string.</returns>
    public static string FormatDocumentRid(Guid documentId) =>
        $"doc:{UuidV7.FormatCanonical(documentId)}";

    /// <summary>
    /// Scrubs and caps a clinical document's <see cref="ClinicalDocumentRecord.ExtractedRedactedText"/> for safe prompt inclusion.
    /// </summary>
    /// <param name="extractedRedactedText">Stored extracted text (may be <see langword="null"/>).</param>
    /// <param name="piiScrubber">Pre-inference PII scrubber.</param>
    /// <param name="knownPatientNames">Optional patient display/legal names and aliases to scrub.</param>
    /// <param name="maxChars">Maximum character length before truncation.</param>
    /// <param name="extractedHeaderDob">Optional extracted header birth date to scrub if present verbatim in the document text.</param>
    /// <returns>A PII-scrubbed, length-bounded excerpt string.</returns>
    public static string FormatScrubbedDocumentExcerpt(
        string? extractedRedactedText,
        LlmPromptPiiScrubber piiScrubber,
        IEnumerable<string>? knownPatientNames,
        int maxChars = MaxDocumentExcerptChars,
        DateOnly? extractedHeaderDob = null)
    {
        ArgumentNullException.ThrowIfNull(piiScrubber);
        if (string.IsNullOrWhiteSpace(extractedRedactedText))
        {
            return string.Empty;
        }

        string scrubbed = piiScrubber.Scrub(extractedRedactedText, knownPatientNames);
        if (extractedHeaderDob is DateOnly dob)
        {
            scrubbed = ScrubKnownBirthDateTokens(scrubbed, dob);
        }

        scrubbed = scrubbed.Trim();
        int boundedLimit = Math.Max(128, maxChars);
        if (scrubbed.Length <= boundedLimit)
        {
            return scrubbed;
        }

        return string.Concat(scrubbed.AsSpan(0, boundedLimit), "...[truncated]");
    }

    private static string ScrubKnownBirthDateTokens(string text, DateOnly dob)
    {
        string[] representations =
        [
            dob.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            dob.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            dob.ToString("d.M.yyyy", CultureInfo.InvariantCulture),
            dob.ToString("dd.M.yyyy", CultureInfo.InvariantCulture),
            dob.ToString("d.MM.yyyy", CultureInfo.InvariantCulture),
            dob.ToString("d. M. yyyy", CultureInfo.InvariantCulture),
            dob.ToString("dd. MM. yyyy", CultureInfo.InvariantCulture),
            dob.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
            dob.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        ];

        string working = text;
        foreach (string token in representations.Distinct(StringComparer.Ordinal))
        {
            string pattern = $@"(?<!\d){Regex.Escape(token)}(?!\d)";
            working = Regex.Replace(working, pattern, LlmPromptPiiScrubber.RedactedDobToken, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
        }

        return working;
    }

    /// <summary>
    /// Records the latest <see cref="PatientProfile"/> snapshot observed or updated during the turn.
    /// </summary>
    /// <param name="profile">Bound patient profile.</param>
    public void RecordPatientProfile(PatientProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        lock (_profileLock)
        {
            _latestPatientProfile = profile;
        }
    }

    /// <summary>
    /// Registers verified <see cref="ClinicalDocumentRecord"/> entries and their deterministic <c>doc-&lt;uuid&gt;</c> provenance IDs in the turn ledger.
    /// </summary>
    /// <param name="documents">Clinical document records retrieved for the pinned patient.</param>
    public void RecordDocuments(IEnumerable<ClinicalDocumentRecord> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        foreach (ClinicalDocumentRecord doc in documents)
        {
            if (doc.VerificationState != DocumentVerificationState.Verified)
            {
                continue;
            }

            _documents[doc.DocumentId] = doc;
            DateTimeOffset effectiveDate = doc.SpecimenOrExamAtUtc ?? doc.ReportedAtUtc ?? doc.IngestedAtUtc;
            RecordCalculation(
                FormatDocumentProvenanceId(doc.DocumentId),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"VerifiedClinicalDocument({doc.DocumentKind}, {doc.LanguageTag}, {effectiveDate:yyyy-MM-dd})"));
        }
    }

    /// <summary>
    /// Registers one or more <see cref="LabObservationRecord"/> entries in the turn ledger.
    /// </summary>
    /// <param name="records">Laboratory observations retrieved for the pinned patient.</param>
    public void RecordObservations(IEnumerable<LabObservationRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        foreach (LabObservationRecord record in records)
        {
            _observations[record.ObservationId] = record;
        }
    }

    /// <summary>
    /// Registers one or more Schema v3 <see cref="ActiveSeriesObservationRecord"/> entries in the turn ledger.
    /// </summary>
    /// <param name="records">Active series observations retrieved from <c>v_active_observations</c> for the pinned patient.</param>
    public void RecordActiveSeriesObservations(IEnumerable<ActiveSeriesObservationRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        foreach (ActiveSeriesObservationRecord record in records)
        {
            _activeSeriesObservations[record.ObservationId] = record;
        }
    }

    /// <summary>
    /// Registers Schema v3 <see cref="MedicationPlanRecord"/> entries in the turn ledger.
    /// </summary>
    /// <param name="plans">Medication plans retrieved for the pinned patient.</param>
    public void RecordMedicationPlans(IEnumerable<MedicationPlanRecord> plans)
    {
        ArgumentNullException.ThrowIfNull(plans);
        foreach (MedicationPlanRecord plan in plans)
        {
            _medicationPlans[plan.PlanId] = plan;
        }
    }

    /// <summary>
    /// Registers a deterministic <c>AiMedical.ClinicalEngine</c> calculation provenance identifier and summary.
    /// </summary>
    /// <param name="provenanceId">Deterministic provenance ID.</param>
    /// <param name="summary">Concise calculation summary and citation.</param>
    public void RecordCalculation(string provenanceId, string summary)
    {
        if (!string.IsNullOrWhiteSpace(provenanceId))
        {
            _calculations[provenanceId] = summary ?? string.Empty;
        }
    }

    /// <summary>
    /// Registers retrieved <see cref="EvidenceChunk"/> excerpts in the turn ledger.
    /// </summary>
    /// <param name="chunks">Provenance-hashed biomedical evidence chunks.</param>
    public void RecordEvidenceChunks(IEnumerable<EvidenceChunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        foreach (EvidenceChunk chunk in chunks)
        {
            _evidenceChunks[chunk.ChunkId] = chunk;
        }
    }

    /// <summary>
    /// Registers medication and supplement regimens loaded for the pinned patient.
    /// </summary>
    /// <param name="regimens">Medication and supplement regimens.</param>
    public void RecordMedications(IEnumerable<MedicationRegimenRecord> regimens)
    {
        ArgumentNullException.ThrowIfNull(regimens);
        foreach (MedicationRegimenRecord regimen in regimens)
        {
            _medications[regimen.RegimenId] = regimen;
        }
    }

    /// <summary>
    /// Registers anthropometric measurements loaded for the pinned patient.
    /// </summary>
    /// <param name="entries">Anthropometric entries.</param>
    public void RecordAnthropometrics(IEnumerable<AnthropometricEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (AnthropometricEntry entry in entries)
        {
            _anthropometrics[entry.MeasurementId] = entry;
        }
    }

    /// <summary>
    /// Registers symptom episodes loaded for the pinned patient.
    /// </summary>
    /// <param name="episodes">Symptom episode records.</param>
    public void RecordSymptoms(IEnumerable<SymptomEpisodeRecord> episodes)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        foreach (SymptomEpisodeRecord episode in episodes)
        {
            _symptoms[episode.EpisodeId] = episode;
        }
    }

    /// <summary>
    /// Registers detected pre-analytical medication/supplement lab interference alerts.
    /// </summary>
    /// <param name="alerts">Detected <see cref="LabInterferenceAlert"/> items.</param>
    public void RecordInterferenceAlerts(IEnumerable<LabInterferenceAlert> alerts)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        foreach (LabInterferenceAlert alert in alerts)
        {
            _interferenceAlerts.Add(alert);
        }
    }

    /// <summary>
    /// Registers a validated <see cref="PatientIntakeSubmissionRecord"/> (<c>intake-&lt;uuid&gt;</c>) in the turn ledger,
    /// scrubbing any free-text notes against <paramref name="knownPatientNames"/> (<c>SPEC-13</c> Section 5.3, <c>F7</c>).
    /// </summary>
    /// <param name="submission">Validated patient intake submission.</param>
    /// <param name="piiScrubber">Optional pre-inference PII scrubber.</param>
    /// <param name="knownPatientNames">Optional patient names to scrub from free-text fields.</param>
    public void RecordIntakeSubmission(
        PatientIntakeSubmissionRecord submission,
        LlmPromptPiiScrubber? piiScrubber = null,
        IEnumerable<string>? knownPatientNames = null)
    {
        ArgumentNullException.ThrowIfNull(submission);
        PatientIntakeSubmissionRecord sanitized = piiScrubber is null
            ? submission
            : ScrubIntakeSubmission(submission, piiScrubber, knownPatientNames);
        _intakeSubmissions[sanitized.SubmissionId] = sanitized;
    }

    private static PatientIntakeSubmissionRecord ScrubIntakeSubmission(
        PatientIntakeSubmissionRecord submission,
        LlmPromptPiiScrubber piiScrubber,
        IEnumerable<string>? knownPatientNames)
    {
        List<ValidatedIntakeAnswerItemDto> scrubbedAnswers = submission.Payload.Answers
            .Select(a => string.IsNullOrWhiteSpace(a.TextValue)
                ? a
                : a with { TextValue = piiScrubber.Scrub(a.TextValue, knownPatientNames) })
            .ToList();
        var scrubbedPayload = new ValidatedIntakePayloadDto(scrubbedAnswers, submission.Payload.SelectedBodyZones);
        return submission with { Payload = scrubbedPayload };
    }

    /// <summary>
    /// Registers a critical panic threshold evaluation.
    /// </summary>
    /// <param name="evaluation">Triggered <see cref="PanicThresholdEvaluation"/>.</param>
    public void RecordPanicEvaluation(PanicThresholdEvaluation evaluation)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        _panicEvaluations.Add(evaluation);
    }
}
