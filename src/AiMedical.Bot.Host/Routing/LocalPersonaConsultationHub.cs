using System.Collections.Concurrent;
using System.Text;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Training;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// In-process local specialist consultation broker allowing local personas (General Physician, Personal Trainer,
/// Nutritionist, Diabetologist) to consult each other strictly within the active patient's encrypted vault
/// with bounded depth (<see cref="MaxDepth"/>) and live streaming draft progress reporting.
/// </summary>
internal sealed class LocalPersonaConsultationHub : ISpecialistConsultationBroker
{
    public const int DefaultMaxDepth = 2;

    private readonly IClinicalHarnessOrchestrator _clinicalOrchestrator;
    private readonly IPersonalTrainerHarnessOrchestrator _trainerOrchestrator;
    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;
    private readonly Guid _userId;
    private readonly PatientProfile _patient;
    private readonly long _chatId;
    private readonly int _clinicalThreadId;
    private readonly int _trainerThreadId;
    private readonly string _locale;
    private readonly IReadOnlySet<string> _knownPatientNames;
    private readonly ITurnProgressSink? _progressSink;
    private readonly ConcurrentQueue<SpecialistConsultationRecord> _completed;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Composition-root consultation hub binding verified patient scopes, orchestrators, and depth counter.")]
    public LocalPersonaConsultationHub(
        IClinicalHarnessOrchestrator clinicalOrchestrator,
        IPersonalTrainerHarnessOrchestrator trainerOrchestrator,
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider,
        Guid userId,
        PatientProfile patient,
        long chatId,
        int clinicalThreadId,
        int trainerThreadId,
        string locale,
        IReadOnlySet<string> knownPatientNames,
        ITurnProgressSink? progressSink = null,
        int currentDepth = 0,
        int maxDepth = DefaultMaxDepth,
        ConcurrentQueue<SpecialistConsultationRecord>? sharedCompleted = null)
    {
        _clinicalOrchestrator = clinicalOrchestrator;
        _trainerOrchestrator = trainerOrchestrator;
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider;
        _userId = userId;
        _patient = patient;
        _chatId = chatId;
        _clinicalThreadId = clinicalThreadId;
        _trainerThreadId = trainerThreadId > 0 ? trainerThreadId : 1;
        _locale = locale;
        _knownPatientNames = knownPatientNames;
        _progressSink = progressSink;
        CurrentDepth = currentDepth;
        MaxDepth = Math.Clamp(maxDepth, 1, 3);
        _completed = sharedCompleted ?? new ConcurrentQueue<SpecialistConsultationRecord>();
    }

    /// <inheritdoc />
    public int CurrentDepth { get; }

    /// <inheritdoc />
    public int MaxDepth { get; }

    /// <inheritdoc />
    public IReadOnlyList<SpecialistConsultationRecord> CompletedConsultations => _completed.ToArray();

    /// <inheritdoc />
    public async Task<SpecialistConsultationRecord> ConsultAsync(
        SpecialistPersonaKind fromPersona,
        SpecialistPersonaKind targetPersona,
        string scrubbedQuestion,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scrubbedQuestion);
        if (fromPersona == targetPersona)
        {
            throw new InvalidOperationException($"Persona '{fromPersona}' cannot recursively consult itself.");
        }

        if (CurrentDepth >= MaxDepth)
        {
            throw new InvalidOperationException($"Local specialist consultation depth limit ({MaxDepth}) reached.");
        }

        if (_progressSink is not null)
        {
            string stageText = FormatConsultationProgressLine(fromPersona, targetPersona, _locale);
            await _progressSink.ReportStageAsync(stageText, ct).ConfigureAwait(false);
        }

        LocalPersonaConsultationHub childHub = CreateChildHub();
        SpecialistConsultationRecord result = targetPersona == SpecialistPersonaKind.PersonalTrainer
            ? await ExecuteTrainerConsultationAsync(fromPersona, scrubbedQuestion, childHub, ct).ConfigureAwait(false)
            : await ExecuteClinicalSpecialtyConsultationAsync(fromPersona, targetPersona, scrubbedQuestion, childHub, ct).ConfigureAwait(false);

        _completed.Enqueue(result);
        return result;
    }

    private LocalPersonaConsultationHub CreateChildHub() =>
        new(
            _clinicalOrchestrator,
            _trainerOrchestrator,
            _connectionFactory,
            _timeProvider,
            _userId,
            _patient,
            _chatId,
            _clinicalThreadId,
            _trainerThreadId,
            _locale,
            _knownPatientNames,
            _progressSink,
            CurrentDepth + 1,
            MaxDepth,
            _completed);

    private async Task<SpecialistConsultationRecord> ExecuteClinicalSpecialtyConsultationAsync(
        SpecialistPersonaKind fromPersona,
        SpecialistPersonaKind targetPersona,
        string scrubbedQuestion,
        LocalPersonaConsultationHub childHub,
        CancellationToken ct)
    {
        PatientExecutionScope clinicalExecScope = new(
            userId: _userId,
            patientId: _patient.PatientId,
            relationship: _patient.Relationship,
            telegramChatId: _chatId,
            messageThreadId: _clinicalThreadId,
            dateOfBirth: _patient.DateOfBirth,
            sexAtBirth: _patient.SexAtBirth,
            detectedTurnLanguage: _locale,
            isDemographicsConfirmed: _patient.IsDemographicsConfirmed);

        var scope = new SqlitePatientClinicalScope(clinicalExecScope, _connectionFactory, _timeProvider);
        ClinicalTurnResultDto turn = await _clinicalOrchestrator
            .ExecuteTurnAsync(
                scope,
                scrubbedQuestion,
                elicitationBridge: null,
                knownPatientNames: _knownPatientNames,
                activePersona: targetPersona,
                consultationBroker: childHub,
                progressSink: _progressSink,
                ct: ct)
            .ConfigureAwait(false);

        StringBuilder summary = new();
        if (turn.Advice.PremiseEvaluation is { } premise && !string.IsNullOrWhiteSpace(premise.ExplanationLocalized))
        {
            summary.AppendLine(premise.ExplanationLocalized);
        }

        foreach (ClinicalClaimDto claim in turn.Advice.Claims)
        {
            summary.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"- {claim.Statement}");
        }

        string cleanedSummary = summary.Length > 0
            ? summary.ToString().Trim()
            : turn.Advice.DisclaimerText;

        string[] citations = turn.Advice.Claims
            .SelectMany(static c => c.EvidenceChunkIds.Select(static id => id.ToString("D")))
            .Distinct(StringComparer.Ordinal)
            .Take(5)
            .ToArray();

        return new SpecialistConsultationRecord(
            FromPersona: fromPersona,
            TargetPersona: targetPersona,
            ScrubbedQuestion: scrubbedQuestion,
            VerifiedSummary: cleanedSummary,
            Citations: citations);
    }

    private async Task<SpecialistConsultationRecord> ExecuteTrainerConsultationAsync(
        SpecialistPersonaKind fromPersona,
        string scrubbedQuestion,
        LocalPersonaConsultationHub childHub,
        CancellationToken ct)
    {
        TrainerExecutionScope trainerExecScope = new(
            userId: _userId,
            patientId: _patient.PatientId,
            relationship: _patient.Relationship,
            telegramChatId: _chatId,
            messageThreadId: _trainerThreadId,
            dateOfBirth: _patient.DateOfBirth,
            sexAtBirth: _patient.SexAtBirth,
            detectedTurnLanguage: _locale,
            isDemographicsConfirmed: _patient.IsDemographicsConfirmed);

        var scope = new SqliteTrainerPatientScope(trainerExecScope, _connectionFactory, _timeProvider);
        PersonalTrainerTurnResultDto turn = await _trainerOrchestrator
            .ExecuteTurnAsync(
                scope,
                scrubbedQuestion,
                elicitationBridge: null,
                knownPatientNames: _knownPatientNames,
                consultationBroker: childHub,
                progressSink: _progressSink,
                ct: ct)
            .ConfigureAwait(false);

        string summary = !string.IsNullOrWhiteSpace(turn.CoachingMessageLocalized)
            ? turn.CoachingMessageLocalized.Trim()
            : turn.DisclaimerText;

        return new SpecialistConsultationRecord(
            FromPersona: fromPersona,
            TargetPersona: SpecialistPersonaKind.PersonalTrainer,
            ScrubbedQuestion: scrubbedQuestion,
            VerifiedSummary: summary,
            Citations: []);
    }

    private static string FormatConsultationProgressLine(
        SpecialistPersonaKind fromPersona,
        SpecialistPersonaKind targetPersona,
        string locale)
    {
        string fromLabel = SpecialistPersonaPromptCatalog.GetDisplayTitle(fromPersona, locale);
        string targetLabel = SpecialistPersonaPromptCatalog.GetDisplayTitle(targetPersona, locale);
        return LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => $"{fromLabel} консультируется с локальным специалистом: {targetLabel}...",
            LanguageMirroringService.CzechLocale => $"{fromLabel} konzultuje s lokálním specialistou: {targetLabel}...",
            _ => $"{fromLabel} is consulting local specialist: {targetLabel}...",
        };
    }
}
