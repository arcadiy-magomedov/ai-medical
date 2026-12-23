using System.Globalization;
using AiMedical.ClinicalEngine.Calculators;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.ClinicalEngine.Units;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Observability;
using AiMedical.Harness.Security;
using Microsoft.Extensions.AI;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Constructs role-scoped, closure-pinned <see cref="AIFunction"/> tools over <see cref="IPatientClinicalScope"/>,
/// <see cref="ClinicalCalculators"/>, <see cref="UcumUnitConverter"/>, <see cref="ReferenceIntervalEvaluator"/>,
/// and <see cref="IBiomedicalEvidenceProvider"/> with strictly zero <c>userId</c> or <c>patientId</c> parameters.
/// </summary>
public static partial class ClinicalScopedToolFactory
{
    /// <summary>
    /// Builds the explicit per-role allowlist of closure-pinned <see cref="AIFunction"/> tools.
    /// Verifier roles always receive an empty tool list (<c>[]</c>).
    /// </summary>
    /// <param name="role">Target MARC specialist or verifier role.</param>
    /// <param name="context">Patient-pinned tool context.</param>
    /// <returns>An immutable list of closure-pinned <see cref="AIFunction"/> tools.</returns>
    public static IReadOnlyList<AIFunction> CreateToolsForRole(
        AgentRoleKind role,
        ClinicalScopedToolContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<AIFunction> rawTools = role switch
        {
            AgentRoleKind.ClinicalDialogue =>
            [
                .. CreateTriageVaultReadTools(context),
                .. CreateDataGatedFlatQueryTools(context),
                CreateComputeSeriesComparisonTool(context),
                CreateConvertLabUnitTool(context),
                CreateUpdatePatientDemographicsTool(context),
                CreateRememberPatientReportTool(context),
            ],
            AgentRoleKind.ClinicalConsultation when context.IsBackgroundReview => CreateReadOnlyReviewTools(context),
            AgentRoleKind.ClinicalConsultation => CreateConsultationTools(context),
            AgentRoleKind.ClinicalTriageRouter => [.. CreateTriageVaultReadTools(context), .. CreateDataGatedFlatQueryTools(context), .. CreateTriageSpecialtyTools(context), CreateUpdatePatientDemographicsTool(context), CreatePresentIntakeFormTool(context)],
            AgentRoleKind.ClinicalLabAnalyst => [.. CreateVaultReadTools(context), .. CreateDataGatedFlatQueryTools(context), .. CreateCalculatorTools(context), .. CreateDomainSpecialtyCalculatorTools(context), CreateComputeSeriesComparisonTool(context), CreateCodeExecSandboxTool(context)],
            AgentRoleKind.SpecialistEndocrinology
                or AgentRoleKind.SpecialistGastroenterology
                or AgentRoleKind.SpecialistDermatology
                or AgentRoleKind.SpecialistPediatrics =>
                [.. CreateVaultReadTools(context), .. CreateDataGatedFlatQueryTools(context), .. CreateCalculatorTools(context), .. CreateDomainSpecialtyCalculatorTools(context), CreateComputeSeriesComparisonTool(context), CreateCodeExecSandboxTool(context), CreateBiomedicalSearchTool(context), CreatePresentIntakeFormTool(context)],
            AgentRoleKind.ClinicalSynthesis => CreateSynthesisTools(context),
            _ => [],
        };

        return TelemetryDelegatingAIFunction.WrapAll(rawTools, context.TimeProvider);
    }

    private static List<AIFunction> CreateReadOnlyReviewTools(ClinicalScopedToolContext ctx) =>
    [
        .. CreateVaultReadTools(ctx),
        .. CreateDataGatedFlatQueryTools(ctx),
        .. CreateCalculatorTools(ctx),
        .. CreateDomainSpecialtyCalculatorTools(ctx),
        CreateComputeSeriesComparisonTool(ctx),
        CreateCodeExecSandboxTool(ctx),
        CreateBiomedicalSearchTool(ctx),
    ];

    private static List<AIFunction> CreateConsultationTools(ClinicalScopedToolContext ctx) =>
    [
        .. CreateReadOnlyReviewTools(ctx),
        CreateUpdatePatientDemographicsTool(ctx),
        CreateRememberPatientReportTool(ctx),
        .. ctx.SupportsForms ? [CreatePresentIntakeFormTool(ctx)] : Array.Empty<AIFunction>(),
    ];

    private static AIFunction CreateRememberPatientReportTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (JournalRawEntryCandidate entry) =>
            {
                string? reason = ctx.Ledger.Dialogue is { } dialogue ? dialogue.Remember(entry) : "no_active_dialogue";
                return new { Accepted = reason is null, Reason = reason };
            },
            name: "remember_patient_report",
            description: "Retain a short first-person health update as unverified history. Quote the entire current UserMessage verbatim, including negations. Use kind symptom, condition, medication or measurement; name must occur in the quote, subject self, assertion present/negated/stopped. Never record hypotheses or other people's data.");

    private static AIFunction CreatePresentIntakeFormTool(ClinicalScopedToolContext ctx) =>
        PresentIntakeFormToolBuilder.Create(
            async ct =>
            {
                PatientProfile profile = ctx.Ledger.LatestPatientProfile
                    ?? await ctx.Scope.GetPatientProfileAsync(ct).ConfigureAwait(false);
                ctx.Ledger.RecordPatientProfile(profile);
                ExactClinicalAge age = profile.GetCurrentAge(ctx.TimeProvider);
                DateOnly todayUtc = DateOnly.FromDateTime(ctx.TimeProvider.GetUtcNow().UtcDateTime);
                string locale = string.IsNullOrWhiteSpace(ctx.TargetLocale)
                    ? ctx.Scope.ExecutionScope.DetectedTurnLanguage
                    : ctx.TargetLocale;
                return (locale, age.IsPediatric, todayUtc);
            },
            ctx.IntakeBudget,
            ctx.MiniAppIntakeBridge,
            sub => ctx.Ledger.RecordIntakeSubmission(sub, ctx.PiiScrubber, ctx.KnownPatientNames));

    private static List<AIFunction> CreateSynthesisTools(ClinicalScopedToolContext ctx) =>
    [
        .. CreateVaultReadTools(ctx),
        .. CreateDataGatedFlatQueryTools(ctx),
        .. CreatePersonaSynthesisSpecialtyTools(ctx),
        CreateComputeSeriesComparisonTool(ctx),
        CreateBiomedicalSearchTool(ctx),
    ];

    private static List<AIFunction> CreateTriageVaultReadTools(ClinicalScopedToolContext ctx) =>
    [
        CreatePatientSnapshotTool(ctx),
        CreateLabObservationsTool(ctx),
        CreateMedicationsTool(ctx),
        CreateAnthropometricsTool(ctx),
        CreateSymptomEpisodesTool(ctx),
    ];

    private static List<AIFunction> CreateVaultReadTools(ClinicalScopedToolContext ctx) =>
    [
        CreatePatientSnapshotTool(ctx),
        CreateLabObservationsTool(ctx),
        CreateClinicalDocumentExcerptsTool(ctx),
        CreateMedicationsTool(ctx),
        CreateAnthropometricsTool(ctx),
        CreateSymptomEpisodesTool(ctx),
    ];

    private static AIFunction CreatePatientSnapshotTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (CancellationToken ct) =>
            {
                PatientProfile profile = await ctx.Scope.GetPatientProfileAsync(ct).ConfigureAwait(false);
                ctx.Ledger.RecordPatientProfile(profile);
                ExactClinicalAge age = profile.GetCurrentAge(ctx.TimeProvider);
                return new
                {
                    AgeYears = age.Years,
                    AgeMonths = age.Months,
                    AgeDays = age.TotalDays,
                    Stratum = age.Stratum.ToString(),
                    ClinicalMode = age.Mode.ToString(),
                    age.IsPediatric,
                    profile.IsDemographicsConfirmed,
                    SexAtBirth = profile.SexAtBirth.ToString(),
                    Allergies = profile.KnownAllergies.Select(a => ctx.PiiScrubber.Scrub(a, ctx.KnownPatientNames)).ToArray(),
                    ChronicConditions = profile.ChronicConditions.Select(c => ctx.PiiScrubber.Scrub(c, ctx.KnownPatientNames)).ToArray(),
                };
            },
            name: "get_patient_clinical_snapshot",
            description: "Returns the pseudonymized demographic, confirmation status, age/pediatric stratum, allergy, and chronic-condition snapshot for the bound patient.");

    private static AIFunction CreateClinicalDocumentExcerptsTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (int maxResults, CancellationToken ct) =>
            {
                int boundedMax = Math.Clamp(maxResults <= 0 ? 25 : maxResults, 1, 100);
                IReadOnlyList<ClinicalDocumentRecord> docs = await ctx.Scope
                    .GetClinicalDocumentsAsync(boundedMax, ct)
                    .ConfigureAwait(false);
                List<ClinicalDocumentRecord> verified = docs
                    .Where(static d => d.VerificationState == DocumentVerificationState.Verified)
                    .ToList();
                ctx.Ledger.RecordDocuments(verified);

                IReadOnlySet<string> docKnownNames = LlmPromptPiiScrubber.ExpandKnownPatientNames(
                    ctx.KnownPatientNames,
                    verified.Where(static d => !string.IsNullOrWhiteSpace(d.ExtractedHeaderName)).Select(static d => d.ExtractedHeaderName!));

                return verified.Select(d => new
                {
                    DocumentId = UuidV7.FormatCanonical(d.DocumentId),
                    DocumentProvenanceId = ClinicalTurnLedger.FormatDocumentProvenanceId(d.DocumentId),
                    DocumentKind = d.DocumentKind.ToString(),
                    d.LanguageTag,
                    SourceFacility = string.IsNullOrWhiteSpace(d.SourceFacilityName)
                        ? null
                        : ctx.PiiScrubber.Scrub(d.SourceFacilityName, docKnownNames),
                    d.SpecimenOrExamAtUtc,
                    d.ReportedAtUtc,
                    d.IngestedAtUtc,
                    ExtractedRedactedText = ClinicalTurnLedger.FormatScrubbedDocumentExcerpt(
                        d.ExtractedRedactedText,
                        ctx.PiiScrubber,
                        docKnownNames,
                        extractedHeaderDob: d.ExtractedHeaderDob),
                }).ToArray();
            },
            name: "get_clinical_document_excerpts",
            description: "Returns scrubbed extracted text excerpts and metadata of verified clinical documents (lab reports, consultation notes, glucose summaries) stored for the bound patient.");

    private static AIFunction CreateUpdatePatientDemographicsTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (
                string? dateOfBirthIso,
                int? approximateAgeYears,
                string? sexAtBirth,
                string[]? knownAllergies,
                string[]? chronicConditions,
                CancellationToken ct) =>
            {
                PatientProfile existingProfile = await ctx.Scope.GetPatientProfileAsync(ct).ConfigureAwait(false);
                DateOnly todayUtc = DateOnly.FromDateTime(ctx.TimeProvider.GetUtcNow().UtcDateTime);
                (DateOnly? resolvedDob, bool isExactBirthDate) = existingProfile.IsDemographicsConfirmed
                    ? (null, false)
                    : ResolveDemographicBirthDate(dateOfBirthIso, approximateAgeYears, todayUtc);
                SexAtBirth? resolvedSex = TryParseSexAtBirth(sexAtBirth);
                IReadOnlyList<string>? scrubbedAllergies = MergeHistory(existingProfile.KnownAllergies, knownAllergies, ctx);
                IReadOnlyList<string>? scrubbedConditions = MergeHistory(existingProfile.ChronicConditions, chronicConditions, ctx);

                PatientProfile updated = await ctx.Scope
                    .UpdatePatientDemographicsAsync(
                        resolvedDob,
                        confirmDateOfBirth: isExactBirthDate,
                        resolvedSex,
                        scrubbedAllergies,
                        scrubbedConditions,
                        ct)
                    .ConfigureAwait(false);
                ctx.Ledger.RecordPatientProfile(updated);

                ExactClinicalAge updatedAge = updated.GetCurrentAge(ctx.TimeProvider);
                string provId = $"demographics-{UuidV7.FormatCanonical(UuidV7.NewUuidV7(updated.UpdatedAtUtc))}";
                ctx.Ledger.RecordCalculation(
                    provId,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"UpdatedPatientDemographics(Age={updatedAge.Years}y {updatedAge.Months}m, Sex={updated.SexAtBirth}, Mode={updatedAge.Mode}, Confirmed={updated.IsDemographicsConfirmed})"));

                return new
                {
                    AgeYears = updatedAge.Years,
                    AgeMonths = updatedAge.Months,
                    ClinicalMode = updatedAge.Mode.ToString(),
                    updatedAge.IsPediatric,
                    SexAtBirth = updated.SexAtBirth.ToString(),
                    updated.IsDemographicsConfirmed,
                    Allergies = updated.KnownAllergies.Select(a => ctx.PiiScrubber.Scrub(a, ctx.KnownPatientNames)).ToArray(),
                    ChronicConditions = updated.ChronicConditions.Select(c => ctx.PiiScrubber.Scrub(c, ctx.KnownPatientNames)).ToArray(),
                    CalculationProvenanceId = provId,
                };
            },
            name: "update_patient_demographics",
            description: "Update explicitly shared date of birth (ISO YYYY-MM-DD or approximateAgeYears) or sex at birth (male/female/intersex). Add explicitly reported allergies and chronic conditions without erasing prior entries. Pass null for unchanged fields. Do not infer from questions, historical chat or relatives.");

    private static AIFunction CreateLabObservationsTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string? loincCode, int maxResults, CancellationToken ct) =>
            {
                int boundedMax = Math.Clamp(maxResults <= 0 ? 50 : maxResults, 1, 200);
                LoincCode? filter = LoincCode.TryParse(loincCode, out LoincCode? parsed) ? parsed : null;
                IReadOnlyList<LabObservationRecord> rows = await ctx.Scope
                    .GetLabObservationsAsync(filter, null, ctx.TimeProvider.GetUtcNow(), boundedMax, ct)
                    .ConfigureAwait(false);
                ctx.Ledger.RecordObservations(rows);
                return rows.Select(r => FormatObservationProjection(r, ctx)).ToArray();
            },
            name: "get_lab_observations",
            description: "Loads longitudinal laboratory observations for the bound patient with optional LOINC filter.");

    private static AIFunction CreateMedicationsTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (bool activeOrInWashoutOnly, CancellationToken ct) =>
            {
                DateTimeOffset nowUtc = ctx.TimeProvider.GetUtcNow();
                IReadOnlyList<MedicationRegimenRecord> meds = await ctx.Scope
                    .GetMedicationsAsync(activeOrInWashoutOnly, nowUtc, ct)
                    .ConfigureAwait(false);
                ctx.Ledger.RecordMedications(meds);
                return meds.Select(m => new
                {
                    RegimenId = UuidV7.FormatCanonical(m.RegimenId),
                    Status = m.StatusAt(nowUtc),
                    m.ActiveFromUtc,
                    m.ActiveUntilUtc,
                    m.WashoutUntilUtc,
                    CanonicalNameEn = m.CanonicalNameEn is null ? null : ctx.PiiScrubber.Scrub(m.CanonicalNameEn, ctx.KnownPatientNames),
                    RawDisplayName = ctx.PiiScrubber.Scrub(m.RawDisplayName, ctx.KnownPatientNames),
                    m.SingleDoseAmount,
                    DoseUnit = m.DoseUnit?.Value,
                    ScheduleCode = m.ScheduleCode is null ? null : ctx.PiiScrubber.Scrub(m.ScheduleCode, ctx.KnownPatientNames),
                    m.WashoutWindowHours,
                    m.LabInterferenceTags,
                }).ToArray();
            },
            name: "get_medications_and_washouts",
            description: "Loads current medications and supplements with status and dates. Set activeOrInWashoutOnly=false to include stopped and scheduled regimens. Only active means currently taken.");

    private static AIFunction CreateAnthropometricsTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (int maxResults, CancellationToken ct) =>
            {
                int boundedMax = Math.Clamp(maxResults <= 0 ? 20 : maxResults, 1, 100);
                IReadOnlyList<AnthropometricEntry> entries = await ctx.Scope
                    .GetAnthropometricsAsync(null, null, boundedMax, ct)
                    .ConfigureAwait(false);
                ctx.Ledger.RecordAnthropometrics(entries);
                return entries.Select(static e => new
                {
                    MeasurementId = UuidV7.FormatCanonical(e.MeasurementId),
                    e.MeasuredAtUtc,
                    e.WeightKg,
                    e.HeightCm,
                    e.BmiKgPerM2,
                    e.WaistCm,
                    e.SystolicBpMmHg,
                    e.DiastolicBpMmHg,
                }).ToArray();
            },
            name: "get_anthropometrics",
            description: "Loads anthropometric weight, height, BMI, and blood-pressure measurements for the bound patient.");

    private static AIFunction CreateSymptomEpisodesTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (bool ongoingOnly, int maxResults, CancellationToken ct) =>
            {
                int boundedMax = Math.Clamp(maxResults <= 0 ? 20 : maxResults, 1, 100);
                IReadOnlyList<SymptomEpisodeRecord> symptoms = await ctx.Scope
                    .GetSymptomEpisodesAsync(ongoingOnly, boundedMax, ct)
                    .ConfigureAwait(false);
                ctx.Ledger.RecordSymptoms(symptoms);
                return symptoms.Select(s => new
                {
                    EpisodeId = UuidV7.FormatCanonical(s.EpisodeId),
                    SymptomCanonicalEn = s.SymptomCanonicalEn is null ? null : ctx.PiiScrubber.Scrub(s.SymptomCanonicalEn, ctx.KnownPatientNames),
                    SymptomText = ctx.PiiScrubber.Scrub(s.SymptomRawText, ctx.KnownPatientNames),
                    BodySystem = s.BodySystem.ToString(),
                    s.SeverityOneToTen,
                    s.OnsetAtUtc,
                }).ToArray();
            },
            name: "get_symptom_episodes",
            description: "Loads recorded symptom episodes for the bound patient.");

    private static List<AIFunction> CreateCalculatorTools(ClinicalScopedToolContext ctx) =>
    [
        CreateConvertLabUnitTool(ctx),
        CreateReferenceIntervalTool(ctx),
        CreateEgfrTool(ctx),
        CreateBmiAndGrowthTool(ctx),
        CreateHomaIrAndLipidTool(ctx),
        CreateFib4AndTrendTool(ctx),
        CreateInterferenceAndPediatricDoseTool(ctx),
    ];

    private static AIFunction CreateConvertLabUnitTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (string loincCode, decimal value, string fromUnit, string toUnit) =>
            {
                if (!LoincCode.TryParse(loincCode, out LoincCode? loinc))
                {
                    return (object)new { IsSuccess = false, ErrorCode = "INVALID_LOINC_CODE" };
                }

                CalculationOutcome<decimal> outcome = UcumUnitConverter.Convert(loinc, value, fromUnit, toUnit);
                ctx.Ledger.RecordCalculation(
                    outcome.CalculationProvenanceId,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"UnitConvert({loinc.Value}: {value.ToString(CultureInfo.InvariantCulture)} {fromUnit} -> {outcome.Value.ToString(CultureInfo.InvariantCulture)} {toUnit})"));
                return outcome;
            },
            name: "convert_lab_unit",
            description: "Deterministically converts a laboratory measurement between SI and conventional UCUM units (zero mental math).");

    private static AIFunction CreateReferenceIntervalTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (string loincCode, decimal value, string unit, decimal? labLow, decimal? labHigh) =>
            {
                if (!LoincCode.TryParse(loincCode, out LoincCode? loinc))
                {
                    return (object)new { IsSuccess = false, ErrorCode = "INVALID_LOINC_CODE" };
                }

                ExactClinicalAge age = ResolveCurrentAge(ctx);
                CalculationOutcome<ReferenceIntervalEvaluationResult> outcome = ReferenceIntervalEvaluator.Evaluate(
                    loinc,
                    value,
                    unit,
                    age,
                    ResolveSexAtBirth(ctx),
                    labLow,
                    labHigh);
                ctx.Ledger.RecordCalculation(
                    outcome.CalculationProvenanceId,
                    string.Create(CultureInfo.InvariantCulture, $"RefInterval({loinc.Value}: {outcome.Value?.Classification})"));
                return outcome;
            },
            name: "evaluate_reference_interval",
            description: "Evaluates a biomarker against lab-printed bounds, CALIPER pediatric intervals, adult sex-stratified intervals, and panic bounds.");

    private static AIFunction CreateEgfrTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (decimal serumCreatinine, string unit, decimal? standingHeightCm) =>
            {
                ExactClinicalAge age = ResolveCurrentAge(ctx);
                CalculationOutcome<EgfrCalculationResult> outcome = ClinicalCalculators.ComputeEgfrAuto(
                    serumCreatinine,
                    unit,
                    age,
                    ResolveSexAtBirth(ctx),
                    standingHeightCm);
                ctx.Ledger.RecordCalculation(
                    outcome.CalculationProvenanceId,
                    string.Create(CultureInfo.InvariantCulture, $"eGFR({outcome.Value?.EquationUsed ?? outcome.ErrorCode}: {FormatInvariant(outcome.Value?.EgfrMlMinPer173M2)})"));
                return outcome;
            },
            name: "compute_egfr",
            description: "Deterministically computes Bedside Schwartz eGFR (<18y) or race-free 2021 CKD-EPI eGFR (>=18y).");

    private static AIFunction CreateBmiAndGrowthTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (decimal weightKg, decimal heightCm, decimal? waistCm) =>
            {
                ExactClinicalAge age = ResolveCurrentAge(ctx);
                CalculationOutcome<BmiCalculationResult> bmi = ClinicalCalculators.ComputeBmi(weightKg, heightCm, age, waistCm);
                ctx.Ledger.RecordCalculation(
                    bmi.CalculationProvenanceId,
                    string.Create(CultureInfo.InvariantCulture, $"BMI({FormatInvariant(bmi.Value?.BmiKgPerM2)})"));

                if (!age.IsPediatric)
                {
                    return (object)new { Bmi = bmi, PediatricZScore = (CalculationOutcome<PediatricBmiZScoreResult>?)null };
                }

                CalculationOutcome<PediatricBmiZScoreResult> zScore = ClinicalCalculators.ComputePediatricBmiZScore(
                    weightKg,
                    heightCm,
                    age,
                    ResolveSexAtBirth(ctx));
                ctx.Ledger.RecordCalculation(
                    zScore.CalculationProvenanceId,
                    string.Create(CultureInfo.InvariantCulture, $"PediatricBmiZScore({FormatInvariant(zScore.Value?.ZScore)})"));
                return new { Bmi = bmi, PediatricZScore = zScore };
            },
            name: "compute_bmi_and_growth",
            description: "Deterministically computes BMI and WHO/CDC LMS pediatric BMI-for-age Z-score/percentile (<18y).");

    private static AIFunction CreateHomaIrAndLipidTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (decimal? fastingGlucose, string? glucoseUnit, decimal? fastingInsulin, string? insulinUnit, decimal? totalCholesterol, decimal? hdlCholesterol, string? lipidUnit) =>
            {
                ExactClinicalAge age = ResolveCurrentAge(ctx);
                CalculationOutcome<HomaIrResult>? homa = null;
                if (fastingGlucose.HasValue && fastingInsulin.HasValue)
                {
                    homa = ClinicalCalculators.ComputeHomaIr(
                        fastingGlucose.Value,
                        glucoseUnit ?? "mmol/L",
                        fastingInsulin.Value,
                        insulinUnit ?? "uIU/mL",
                        age);
                    ctx.Ledger.RecordCalculation(
                        homa.CalculationProvenanceId,
                        string.Create(CultureInfo.InvariantCulture, $"HOMA-IR({FormatInvariant(homa.Value?.HomaIr)})"));
                }

                CalculationOutcome<NonHdlCholesterolResult>? nonHdl = null;
                if (totalCholesterol.HasValue && hdlCholesterol.HasValue)
                {
                    nonHdl = ClinicalCalculators.ComputeNonHdlCholesterol(
                        totalCholesterol.Value,
                        hdlCholesterol.Value,
                        lipidUnit ?? "mmol/L",
                        age);
                    ctx.Ledger.RecordCalculation(
                        nonHdl.CalculationProvenanceId,
                        string.Create(CultureInfo.InvariantCulture, $"NonHDL({FormatInvariant(nonHdl.Value?.NonHdlCholesterolMmolPerL)})"));
                }

                return new { HomaIr = homa, NonHdlCholesterol = nonHdl };
            },
            name: "compute_metabolic_and_lipid_indices",
            description: "Deterministically computes HOMA-IR and Non-HDL cholesterol with age-appropriate pediatric/adult risk cutoffs.");

    private static AIFunction CreateFib4AndTrendTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string? trendLoincCode, decimal? astUnitsPerL, decimal? altUnitsPerL, decimal? platelets10E9PerL, CancellationToken ct) =>
            {
                ExactClinicalAge age = ResolveCurrentAge(ctx);
                CalculationOutcome<Fib4Result>? fib4 = null;
                if (astUnitsPerL.HasValue && altUnitsPerL.HasValue && platelets10E9PerL.HasValue)
                {
                    fib4 = ClinicalCalculators.ComputeFib4Index(age, astUnitsPerL.Value, altUnitsPerL.Value, platelets10E9PerL.Value);
                    string fibSummary = fib4.Value is not null
                        ? fib4.Value.Fib4Score.ToString(CultureInfo.InvariantCulture)
                        : (fib4.ErrorCode ?? "guarded");
                    ctx.Ledger.RecordCalculation(
                        fib4.CalculationProvenanceId,
                        string.Create(CultureInfo.InvariantCulture, $"FIB4({fibSummary})"));
                }

                CalculationOutcome<LongitudinalTrendResult>? trend = null;
                if (LoincCode.TryParse(trendLoincCode, out LoincCode? loinc))
                {
                    IReadOnlyList<LabObservationRecord> series = await ctx.Scope.GetLabObservationsAsync(loinc, null, null, 50, ct).ConfigureAwait(false);
                    ctx.Ledger.RecordObservations(series);
                    List<LongitudinalPointInput> points = series
                        .Where(static s => (s.NumericValueCanonical ?? s.NumericValueRaw).HasValue)
                        .Select(static s => new LongitudinalPointInput(s.SpecimenCollectedAtUtc, (s.NumericValueCanonical ?? s.NumericValueRaw)!.Value, s.ObservationId.ToString("D", CultureInfo.InvariantCulture)))
                        .ToList();
                    trend = ClinicalCalculators.ComputeLongitudinalTrend(points);
                    ctx.Ledger.RecordCalculation(
                        trend.CalculationProvenanceId,
                        string.Create(CultureInfo.InvariantCulture, $"LongitudinalTrend({loinc.Value})"));
                }

                return new { Fib4 = fib4, LongitudinalTrend = trend };
            },
            name: "compute_fib4_and_longitudinal_trend",
            description: "Deterministically computes adult FIB-4 (rejected <18y) and OLS longitudinal biomarker trend slopes.");

    private static AIFunction CreateInterferenceAndPediatricDoseTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string? loincCode, string? pediatricSubstanceOrRxCui, decimal? weightKg, decimal? liquidConcentrationMgPerMl, CancellationToken ct) =>
            {
                ExactClinicalAge age = ResolveCurrentAge(ctx);
                CalculationOutcome<IReadOnlyList<LabInterferenceAlert>>? interference = null;
                if (LoincCode.TryParse(loincCode, out LoincCode? loinc))
                {
                    DateTimeOffset nowUtc = ctx.TimeProvider.GetUtcNow();
                    IReadOnlyList<MedicationRegimenRecord> meds = await ctx.Scope.GetMedicationsAsync(false, nowUtc, ct).ConfigureAwait(false);
                    ctx.Ledger.RecordMedications(meds);
                    interference = ClinicalCalculators.EvaluateLabInterferences(loinc, nowUtc, meds);
                    ctx.Ledger.RecordCalculation(
                        interference.CalculationProvenanceId,
                        string.Create(CultureInfo.InvariantCulture, $"LabInterference({loinc.Value})"));
                    if (interference.Value is { Count: > 0 })
                    {
                        ctx.Ledger.RecordInterferenceAlerts(interference.Value);
                    }
                }

                CalculationOutcome<PediatricDoseBoundsResult>? pedDose = null;
                if (!string.IsNullOrWhiteSpace(pediatricSubstanceOrRxCui))
                {
                    pedDose = ClinicalCalculators.ComputePediatricWeightBasedDoseBounds(
                        pediatricSubstanceOrRxCui,
                        weightKg,
                        age,
                        null,
                        liquidConcentrationMgPerMl);
                    string scrubbedSubstance = ctx.PiiScrubber.Scrub(pediatricSubstanceOrRxCui, ctx.KnownPatientNames);
                    ctx.Ledger.RecordCalculation(
                        pedDose.CalculationProvenanceId,
                        string.Create(CultureInfo.InvariantCulture, $"PediatricDose({scrubbedSubstance})"));
                }

                return new { Interference = interference, PediatricDoseBounds = pedDose };
            },
            name: "evaluate_interferences_and_pediatric_dosing",
            description: "Checks Biotin/medication immunoassay washout interferences and computes pediatric mg/kg dose ceilings (<18y).");

    private static AIFunction CreateBiomedicalSearchTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string canonicalEnglishQuery, string[]? loincCodes, string[]? rxCuis, int maxChunks, CancellationToken ct) =>
            {
                ExactClinicalAge age = ResolveCurrentAge(ctx);
                List<LoincCode> loincs = ParseLoincList(loincCodes);
                List<RxCui> rxList = ParseRxCuiList(rxCuis);
                var rawQuery = new BiomedicalEvidenceQuery(
                    CanonicalEnglishQuery: canonicalEnglishQuery,
                    LoincCodes: loincs,
                    RxCuis: rxList,
                    IsPediatricContext: age.IsPediatric,
                    MaxChunks: Math.Clamp(maxChunks <= 0 ? 6 : maxChunks, 1, 12))
                {
                    RecentPubMedOnly = ctx.Ledger.Dialogue?.RequestsResearch == true,
                };

                BiomedicalEvidenceQuery safeQuery = ctx.PhiFirewall.EnforceAndNormalize(rawQuery, ctx.KnownPatientNames);
                IReadOnlyList<EvidenceChunk> chunks = await ctx.EvidenceProvider.SearchAsync(safeQuery, ct).ConfigureAwait(false);
                ctx.Ledger.RecordEvidenceChunks(chunks);

                return chunks.Select(static c => new
                {
                    EvidenceChunkId = UuidV7.FormatCanonical(c.ChunkId),
                    EvidenceSourceId = UuidV7.FormatCanonical(c.SourceId),
                    Tier = c.Tier.ToString(),
                    c.Provider,
                    c.CanonicalExternalId,
                    c.Title,
                    c.PublicationYear,
                    c.FetchedAtUtc,
                    c.SectionHeading,
                    c.VerbatimExcerpt,
                    c.SpontaneousReportingSignalOnly,
                }).ToArray();
            },
            name: "search_biomedical_evidence",
            description: "Searches authoritative biomedical guidelines, MedlinePlus, StatPearls, and DailyMed/FDA using strictly PHI-free canonical English/LOINC/RxCUI queries.");

    private static object FormatObservationProjection(LabObservationRecord r, ClinicalScopedToolContext ctx) =>
        new
        {
            ObservationId = UuidV7.FormatCanonical(r.ObservationId),
            r.SpecimenCollectedAtUtc,
            LoincCode = r.LoincCode?.Value,
            CanonicalAnalyteNameEn = r.CanonicalAnalyteNameEn is null ? null : ctx.PiiScrubber.Scrub(r.CanonicalAnalyteNameEn, ctx.KnownPatientNames),
            RawAnalyteName = ctx.PiiScrubber.Scrub(r.RawAnalyteName, ctx.KnownPatientNames),
            r.ValueComparator,
            Value = r.NumericValueCanonical ?? r.NumericValueRaw,
            Unit = r.CanonicalUcumUnit?.Value ?? (r.RawUnit is null ? null : ctx.PiiScrubber.Scrub(r.RawUnit, ctx.KnownPatientNames)),
            QualitativeValue = r.QualitativeValue is null ? null : ctx.PiiScrubber.Scrub(r.QualitativeValue, ctx.KnownPatientNames),
            r.EffectiveReferenceRangeLow,
            r.EffectiveReferenceRangeHigh,
            EvaluatedAbnormalFlag = r.EvaluatedAbnormalFlag.ToString(),
            ClinicalModeAtObservation = r.ClinicalModeAtObservation.ToString(),
        };

    private static string FormatInvariant(decimal? value) =>
        value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;

    private static ExactClinicalAge ResolveCurrentAge(ClinicalScopedToolContext ctx) =>
        ctx.Ledger.LatestPatientProfile is PatientProfile latest
            ? latest.GetCurrentAge(ctx.TimeProvider)
            : ExactClinicalAge.FromBirthDate(ctx.Scope.ExecutionScope.DateOfBirth, ctx.TimeProvider.GetUtcNow());

    private static SexAtBirth ResolveSexAtBirth(ClinicalScopedToolContext ctx) =>
        ctx.Ledger.LatestPatientProfile?.SexAtBirth ?? ctx.Scope.ExecutionScope.SexAtBirth;

    private static readonly string[] _exactBirthDateFormats =
    [
        "yyyy-MM-dd",
        "dd.MM.yyyy",
        "d.M.yyyy",
        "dd.M.yyyy",
        "d.MM.yyyy",
        "MM/dd/yyyy",
    ];

    private static (DateOnly? BirthDate, bool IsExactBirthDate) ResolveDemographicBirthDate(
        string? dateOfBirthIso,
        int? approximateAgeYears,
        DateOnly todayUtc)
    {
        if (!string.IsNullOrWhiteSpace(dateOfBirthIso)
            && DateOnly.TryParseExact(
                dateOfBirthIso.Trim(),
                _exactBirthDateFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly parsed)
            && parsed <= todayUtc
            && parsed >= todayUtc.AddYears(-130))
        {
            return (parsed, IsExactBirthDate: true);
        }

        if (approximateAgeYears is >= 0 and <= 130)
        {
            return (todayUtc.AddYears(-approximateAgeYears.Value), IsExactBirthDate: false);
        }

        return (null, IsExactBirthDate: false);
    }

    private static SexAtBirth? TryParseSexAtBirth(string? rawSex)
    {
        if (string.IsNullOrWhiteSpace(rawSex))
        {
            return null;
        }

        string normalized = rawSex.Trim().ToUpperInvariant();
        return normalized switch
        {
            "MALE" or "M" or "MAN" or "BOY" or "МУЖСКОЙ" or "МУЖЧИНА" or "МУЖ" or "МАЛЬЧИК" or "MUŽ" or "MUZ" or "MUŽSKÉ" or "CHLAPEC" => SexAtBirth.Male,
            "FEMALE" or "F" or "WOMAN" or "GIRL" or "ЖЕНСКИЙ" or "ЖЕНЩИНА" or "ЖЕН" or "ДЕВОЧКА" or "ŽENA" or "ZENA" or "ŽENSKÉ" or "DÍVKA" => SexAtBirth.Female,
            "INTERSEX" => SexAtBirth.Intersex,
            _ => Enum.TryParse<SexAtBirth>(rawSex.Trim(), ignoreCase: true, out SexAtBirth parsed) ? parsed : null,
        };
    }

    private static List<string>? MergeHistory(IReadOnlyList<string> existing, string[]? rawItems, ClinicalScopedToolContext ctx)
    {
        if (rawItems is not { Length: > 0 })
        {
            return null;
        }

        return existing.Concat(rawItems
            .Where(static item => !string.IsNullOrWhiteSpace(item))
            .Select(item => ctx.PiiScrubber.Scrub(item.Trim(), ctx.KnownPatientNames)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<LoincCode> ParseLoincList(string[]? rawCodes) =>
        rawCodes is null
            ? []
            : rawCodes
                .Select(static raw => LoincCode.TryParse(raw, out LoincCode? parsed) ? parsed : null)
                .OfType<LoincCode>()
                .ToList();

    private static List<RxCui> ParseRxCuiList(string[]? rawCodes) =>
        rawCodes is null
            ? []
            : rawCodes
                .Select(static raw => RxCui.TryParse(raw, out RxCui? parsed) ? parsed : null)
                .OfType<RxCui>()
                .ToList();
}
