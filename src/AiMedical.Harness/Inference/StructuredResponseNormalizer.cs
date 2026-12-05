using System.Text.Json;
using System.Text.Json.Serialization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Training;

namespace AiMedical.Harness.Inference;

/// <summary>
/// Hardens deserialized LLM structured responses against omitted JSON arrays/strings so missing optional properties
/// never cause <see cref="NullReferenceException"/> or <see cref="ArgumentNullException"/> in downstream orchestrators.
/// </summary>
public static class StructuredResponseNormalizer
{
    /// <summary>
    /// Normalizes a deserialized LLM structured response DTO by coalescing omitted collection/string properties
    /// and ensuring generated <c>ClaimId</c> values are valid RFC 9562 UUIDv7 identifiers.
    /// </summary>
    /// <typeparam name="TResponse">Structured response DTO type.</typeparam>
    /// <param name="response">Deserialized response instance.</param>
    /// <returns>The normalized response instance.</returns>
    public static TResponse Normalize<TResponse>(TResponse response)
        where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(response);

        object normalized = response switch
        {
            ClinicalTriagePlanDto triage => triage with
            {
                SuggestedQuestionChoices = triage.SuggestedQuestionChoices ?? [],
                SelectedSpecialists = triage.SelectedSpecialists ?? [],
                CanonicalEvidenceQueries = triage.CanonicalEvidenceQueries ?? [],
            },
            LabAnalystReportDto lab => lab with
            {
                AnalyzedObservationIds = lab.AnalyzedObservationIds ?? [],
                CalculationProvenanceIds = lab.CalculationProvenanceIds ?? [],
                InterferenceFindings = lab.InterferenceFindings ?? [],
                QuantitativeHighlights = lab.QuantitativeHighlights ?? [],
                CanonicalEvidenceQueries = lab.CanonicalEvidenceQueries ?? [],
            },
            SpecialistOpinionDto opinion => opinion with
            {
                DifferentialAndPhysiologyNotes = opinion.DifferentialAndPhysiologyNotes ?? [],
                PremiseChallengeNotes = opinion.PremiseChallengeNotes ?? [],
                CitedObservationIds = opinion.CitedObservationIds ?? [],
                CalculationProvenanceIds = opinion.CalculationProvenanceIds ?? [],
                CitedEvidenceChunkIds = opinion.CitedEvidenceChunkIds ?? [],
                ClinicianFollowUpQuestions = opinion.ClinicianFollowUpQuestions ?? [],
            },
            GroundedClinicalAdviceDto advice => NormalizeClinicalAdvice(advice),
            EntailmentVerdictDto verdict => verdict with
            {
                ClaimVerdicts = verdict.ClaimVerdicts ?? [],
                RevisionDirectives = verdict.RevisionDirectives ?? [],
            },
            PersonalTrainerAgentDraftDto draft => draft with
            {
                TargetLocale = draft.TargetLocale ?? string.Empty,
                CoachingMessageLocalized = draft.CoachingMessageLocalized ?? string.Empty,
                DisclaimerText = draft.DisclaimerText ?? string.Empty,
                ProposedRoutine = draft.ProposedRoutine is null ? null : NormalizeRoutineProposal(draft.ProposedRoutine),
            },
            TrainerSafetyVerdictDto trainerVerdict => trainerVerdict with
            {
                Defects = trainerVerdict.Defects ?? [],
                RevisionDirectives = trainerVerdict.RevisionDirectives ?? [],
            },
            ClinicalVisionIntakeResultDto vision => NormalizeVisionIntake(vision),
            _ => response,
        };

        return (TResponse)normalized;
    }

    private static ClinicalVisionIntakeResultDto NormalizeVisionIntake(ClinicalVisionIntakeResultDto vision) =>
        vision with
        {
            VisualObservationSummary = vision.VisualObservationSummary ?? string.Empty,
            TableReadings = vision.TableReadings?
                .Where(static r => r is not null)
                .Select(static r => r with
                {
                    PanelHeadingText = r.PanelHeadingText ?? string.Empty,
                    NameText = r.NameText ?? string.Empty,
                    ValueText = r.ValueText ?? string.Empty,
                    UnitText = r.UnitText ?? string.Empty,
                    RefRangeText = r.RefRangeText ?? string.Empty,
                    PrintedFlagText = r.PrintedFlagText ?? string.Empty,
                })
                .ToList() ?? [],
            ProseFacts = vision.ProseFacts?
                .Where(static f => f is not null)
                .Select(static f => f with
                {
                    VerbatimQuote = f.VerbatimQuote ?? string.Empty,
                    NameText = f.NameText ?? string.Empty,
                    ValueText = f.ValueText ?? string.Empty,
                    UnitText = f.UnitText ?? string.Empty,
                    Polarity = string.IsNullOrWhiteSpace(f.Polarity) ? "present" : f.Polarity,
                })
                .ToList() ?? [],
        };

    private static GroundedClinicalAdviceDto NormalizeClinicalAdvice(GroundedClinicalAdviceDto advice)
    {
        IReadOnlyList<ClinicalClaimDto> claims = advice.Claims is null
            ? []
            : advice.Claims
                .Where(static c => c is not null)
                .Select(static c => c with
                {
                    ClaimId = UuidV7.IsUuidV7(c.ClaimId) ? c.ClaimId : UuidV7.NewUuidV7(),
                    Statement = c.Statement ?? string.Empty,
                    LabObservationIds = c.LabObservationIds ?? [],
                    CalculationProvenanceIds = c.CalculationProvenanceIds ?? [],
                    EvidenceChunkIds = c.EvidenceChunkIds ?? [],
                })
                .ToList();

        IReadOnlyList<SpecialistReferralDto> referrals = advice.SpecialistReferrals is null
            ? []
            : advice.SpecialistReferrals
                .Where(static r => r is not null && !string.IsNullOrWhiteSpace(r.RequestedSpecialtyCode))
                .Select(static r => new SpecialistReferralDto(
                    RequestedSpecialtyCode: AiMedical.Harness.Abstractions.SpecialistPersonaPromptCatalog.NormalizeRequestedSpecialtyCode(r.RequestedSpecialtyCode),
                    ReferralReasonLocalized: r.ReferralReasonLocalized ?? string.Empty,
                    ClinicalHandoffSummary: r.ClinicalHandoffSummary ?? string.Empty,
                    CitedProvenanceOrObservationIds: r.CitedProvenanceOrObservationIds?
                        .Where(static id => !string.IsNullOrWhiteSpace(id))
                        .Select(static id => id.Trim())
                        .ToList() ?? []))
                .ToList();

        return advice with
        {
            DetectedLocale = advice.DetectedLocale ?? string.Empty,
            Claims = claims,
            ClarifyingQuestions = advice.ClarifyingQuestions ?? [],
            DisclaimerText = advice.DisclaimerText ?? string.Empty,
            RequestedCharts = advice.RequestedCharts ?? [],
            SpecialistReferrals = referrals,
        };
    }

    private static TrainingRoutineProposalDto NormalizeRoutineProposal(TrainingRoutineProposalDto proposal)
    {
        IReadOnlyList<PrescribedWorkoutDayDto> days = proposal.WorkoutDays is null
            ? []
            : proposal.WorkoutDays
                .Where(static d => d is not null)
                .Select(static d => d with
                {
                    DayTitleLocalized = d.DayTitleLocalized ?? string.Empty,
                    Exercises = d.Exercises ?? [],
                })
                .ToList();

        return proposal with
        {
            Title = proposal.Title ?? string.Empty,
            AppliedMedicalConstraintNotes = proposal.AppliedMedicalConstraintNotes ?? [],
            WorkoutDays = days,
            CalculationProvenanceIds = proposal.CalculationProvenanceIds ?? [],
            EvidenceCitations = proposal.EvidenceCitations ?? [],
            UserLanguageTag = proposal.UserLanguageTag ?? string.Empty,
        };
    }

    /// <summary>
    /// Creates <see cref="JsonSerializerOptions"/> that preserve enum string value lists in generated JSON Schemas.
    /// </summary>
    /// <returns>Schema-generation <see cref="JsonSerializerOptions"/>.</returns>
    public static JsonSerializerOptions CreateSchemaGenerationOptions() =>
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Converters =
            {
                new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower),
            },
        };

    /// <summary>
    /// Creates <see cref="JsonSerializerOptions"/> that accept both <c>snake_case</c> and <c>PascalCase</c> enum tokens
    /// emitted by different LLM backends while writing canonical <c>snake_case</c>.
    /// </summary>
    /// <returns>Tolerant deserialization <see cref="JsonSerializerOptions"/>.</returns>
    public static JsonSerializerOptions CreateTolerantWireOptions() =>
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            Converters =
            {
                new FlexibleSnakeCaseEnumConverterFactory(),
            },
        };
}
