using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Domain.Steward;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Closure-bound clinical repository port pinned to a single verified <c>(UserId, PatientId)</c> via <see cref="ExecutionScope"/>.
/// Contains zero <c>userId</c> or <c>patientId</c> method arguments so LLM tool closures can never address another household member or tenant (ADR-003 &amp; ADR-007).
/// </summary>
public interface IPatientClinicalScope
{
    /// <summary>
    /// Gets the server-verified <see cref="PatientExecutionScope"/> for this turn.
    /// </summary>
    PatientExecutionScope ExecutionScope { get; }

    /// <summary>
    /// Loads the bound patient's <see cref="PatientProfile"/>.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The bound <see cref="PatientProfile"/>.</returns>
    Task<PatientProfile> GetPatientProfileAsync(CancellationToken ct);

    /// <summary>
    /// Updates demographic and baseline history fields (<c>DateOfBirth</c>, <c>SexAtBirth</c>, <c>IsDemographicsConfirmed</c>,
    /// <c>KnownAllergies</c>, and <c>ChronicConditions</c>) strictly for the bound patient (ADR-012).
    /// Confirmed <c>DateOfBirth</c> values remain immutable once <see cref="PatientProfile.IsDemographicsConfirmed"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="dateOfBirth">Optional calendar date of birth to store when demographics are not yet confirmed.</param>
    /// <param name="sexAtBirth">Optional biological sex at birth to store.</param>
    /// <param name="knownAllergies">Optional updated list of documented allergies when non-null.</param>
    /// <param name="chronicConditions">Optional updated list of documented chronic conditions when non-null.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated <see cref="PatientProfile"/>.</returns>
    Task<PatientProfile> UpdatePatientDemographicsAsync(
        DateOnly? dateOfBirth,
        SexAtBirth? sexAtBirth,
        IReadOnlyList<string>? knownAllergies,
        IReadOnlyList<string>? chronicConditions,
        CancellationToken ct = default) =>
        UpdatePatientDemographicsAsync(
            dateOfBirth,
            confirmDateOfBirth: dateOfBirth.HasValue,
            sexAtBirth,
            knownAllergies,
            chronicConditions,
            ct);

    /// <summary>
    /// Updates demographic and baseline history fields (<c>DateOfBirth</c>, <c>SexAtBirth</c>, <c>IsDemographicsConfirmed</c>,
    /// <c>KnownAllergies</c>, and <c>ChronicConditions</c>) strictly for the bound patient (ADR-012).
    /// Confirmed <c>DateOfBirth</c> values remain immutable once <see cref="PatientProfile.IsDemographicsConfirmed"/> is <see langword="true"/>,
    /// and approximate ages leave <see cref="PatientProfile.IsDemographicsConfirmed"/> set to <see langword="false"/>.
    /// </summary>
    /// <param name="dateOfBirth">Optional calendar date of birth to store when demographics are not yet confirmed.</param>
    /// <param name="confirmDateOfBirth">When <see langword="true"/> and <paramref name="dateOfBirth"/> is provided, marks <see cref="PatientProfile.IsDemographicsConfirmed"/> as <see langword="true"/>.</param>
    /// <param name="sexAtBirth">Optional biological sex at birth to store.</param>
    /// <param name="knownAllergies">Optional updated list of documented allergies when non-null.</param>
    /// <param name="chronicConditions">Optional updated list of documented chronic conditions when non-null.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated <see cref="PatientProfile"/>.</returns>
    Task<PatientProfile> UpdatePatientDemographicsAsync(
        DateOnly? dateOfBirth,
        bool confirmDateOfBirth,
        SexAtBirth? sexAtBirth,
        IReadOnlyList<string>? knownAllergies,
        IReadOnlyList<string>? chronicConditions,
        CancellationToken ct = default);

    /// <summary>
    /// Queries longitudinal laboratory observations strictly for the bound patient.
    /// </summary>
    /// <param name="loincFilter">Optional LOINC filter for a single analyte series.</param>
    /// <param name="fromUtc">Optional inclusive lower specimen timestamp bound.</param>
    /// <param name="toUtc">Optional inclusive upper specimen timestamp bound.</param>
    /// <param name="maxResults">Maximum observations to return (<c>&gt; 0</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The most recent matching observations for the bound patient, in chronological order.</returns>
    Task<IReadOnlyList<LabObservationRecord>> GetLabObservationsAsync(
        LoincCode? loincFilter,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        int maxResults,
        CancellationToken ct);

    /// <summary>
    /// Queries longitudinal anthropometric and vital-signs entries strictly for the bound patient.
    /// </summary>
    /// <param name="fromUtc">Optional inclusive lower measurement timestamp bound.</param>
    /// <param name="toUtc">Optional inclusive upper measurement timestamp bound.</param>
    /// <param name="maxResults">Maximum entries to return (<c>&gt; 0</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered anthropometric entries for the bound patient.</returns>
    Task<IReadOnlyList<AnthropometricEntry>> GetAnthropometricsAsync(
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        int maxResults,
        CancellationToken ct);

    /// <summary>
    /// Records a new anthropometric or vital-signs measurement strictly under the bound patient.
    /// </summary>
    /// <param name="request">Patient-pinned measurement payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="AnthropometricEntry"/>.</returns>
    Task<AnthropometricEntry> RecordAnthropometricEntryAsync(
        RecordAnthropometricRequestDto request,
        CancellationToken ct);

    /// <summary>
    /// Queries medication and supplement regimens strictly for the bound patient.
    /// </summary>
    /// <param name="activeOrInWashoutOnly">When <see langword="true"/>, filters to regimens active or within washout at <paramref name="asOfUtc"/>.</param>
    /// <param name="asOfUtc">Reference UTC timestamp for active/washout evaluation.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Matching regimens for the bound patient.</returns>
    Task<IReadOnlyList<MedicationRegimenRecord>> GetMedicationsAsync(
        bool activeOrInWashoutOnly,
        DateTimeOffset asOfUtc,
        CancellationToken ct);

    /// <summary>
    /// Inserts or updates a medication or supplement regimen strictly under the bound patient.
    /// </summary>
    /// <param name="request">Patient-pinned regimen payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="MedicationRegimenRecord"/>.</returns>
    Task<MedicationRegimenRecord> UpsertMedicationRegimenAsync(
        UpsertMedicationRegimenRequestDto request,
        CancellationToken ct);

    /// <summary>
    /// Queries logged symptom episodes strictly for the bound patient.
    /// </summary>
    /// <param name="ongoingOnly">When <see langword="true"/>, returns only unresolved episodes.</param>
    /// <param name="maxResults">Maximum episodes to return (<c>&gt; 0</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered symptom episodes for the bound patient.</returns>
    Task<IReadOnlyList<SymptomEpisodeRecord>> GetSymptomEpisodesAsync(
        bool ongoingOnly,
        int maxResults,
        CancellationToken ct);

    /// <summary>
    /// Records a symptom episode strictly under the bound patient.
    /// </summary>
    /// <param name="request">Patient-pinned symptom episode payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="SymptomEpisodeRecord"/>.</returns>
    Task<SymptomEpisodeRecord> RecordSymptomEpisodeAsync(
        RecordSymptomEpisodeRequestDto request,
        CancellationToken ct);

    /// <summary>
    /// Lists verified clinical documents strictly for the bound patient.
    /// </summary>
    /// <param name="maxResults">Maximum documents to return (<c>&gt; 0</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered verified clinical documents for the bound patient.</returns>
    Task<IReadOnlyList<ClinicalDocumentRecord>> GetClinicalDocumentsAsync(
        int maxResults,
        CancellationToken ct);

    /// <summary>Loads only the requested verified documents belonging to this patient, independent of exam date.</summary>
    /// <param name="documentIds">Server-selected document identifiers.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Matching verified documents.</returns>
    Task<IReadOnlyList<ClinicalDocumentRecord>> GetClinicalDocumentsByIdAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct);

    /// <summary>Reads only verified document header names for the local pre-inference scrubber.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Distinct names for this patient, without loading document text.</returns>
    Task<IReadOnlyList<string>> GetVerifiedDocumentNamesAsync(CancellationToken ct);

    /// <summary>
    /// Retrieves the active clinical <see cref="CopilotSessionBinding"/> for the bound patient, if one exists.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The active clinical <see cref="CopilotSessionBinding"/>, or <see langword="null"/>.</returns>
    Task<CopilotSessionBinding?> GetActiveCopilotSessionAsync(CancellationToken ct);

    /// <summary>
    /// Retrieves the active purpose-isolated <see cref="CopilotSessionBinding"/> (<c>clinical</c>, <c>nutritionist</c>, or <c>diabetologist</c>) for the bound patient (<c>SPEC-14</c>).
    /// </summary>
    /// <param name="sessionPurpose">Target specialist session purpose.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The active <see cref="CopilotSessionBinding"/> for <paramref name="sessionPurpose"/>, or <see langword="null"/>.</returns>
    Task<CopilotSessionBinding?> GetActiveCopilotSessionAsync(TopicPurpose sessionPurpose, CancellationToken ct) =>
        sessionPurpose == TopicPurpose.Clinical
            ? GetActiveCopilotSessionAsync(ct)
            : Task.FromResult<CopilotSessionBinding?>(null);

    /// <summary>
    /// Creates or rotates the clinical <see cref="CopilotSessionBinding"/> (<c>session_purpose = 'clinical'</c>) for the bound patient.
    /// </summary>
    /// <param name="copilotSessionId">New <c>Microsoft.Copilot.SDK</c> session identifier.</param>
    /// <param name="clinicalModeSnapshot">Current pediatric/adult mode snapshot.</param>
    /// <param name="lastUserLanguageTag">Detected BCP-47 user turn language tag.</param>
    /// <param name="timestampUtc">UTC operation timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="CopilotSessionBinding"/>.</returns>
    Task<CopilotSessionBinding> UpsertCopilotSessionAsync(
        string copilotSessionId,
        ClinicalMode clinicalModeSnapshot,
        string lastUserLanguageTag,
        DateTimeOffset timestampUtc,
        CancellationToken ct);

    /// <summary>
    /// Creates or rotates a purpose-isolated <see cref="CopilotSessionBinding"/> (<c>UNIQUE (patient_id, session_purpose)</c>) for the bound patient (<c>SPEC-14</c>).
    /// </summary>
    /// <param name="sessionPurpose">Target specialist session purpose.</param>
    /// <param name="copilotSessionId">New <c>Microsoft.Copilot.SDK</c> session identifier.</param>
    /// <param name="clinicalModeSnapshot">Current pediatric/adult mode snapshot.</param>
    /// <param name="lastUserLanguageTag">Detected BCP-47 user turn language tag.</param>
    /// <param name="timestampUtc">UTC operation timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="CopilotSessionBinding"/>.</returns>
    Task<CopilotSessionBinding> UpsertCopilotSessionAsync(
        TopicPurpose sessionPurpose,
        string copilotSessionId,
        ClinicalMode clinicalModeSnapshot,
        string lastUserLanguageTag,
        DateTimeOffset timestampUtc,
        CancellationToken ct) =>
        sessionPurpose == TopicPurpose.Clinical
            ? UpsertCopilotSessionAsync(copilotSessionId, clinicalModeSnapshot, lastUserLanguageTag, timestampUtc, ct)
            : Task.FromResult(new CopilotSessionBinding(
                SessionBindingId: UuidV7.NewUuidV7(timestampUtc),
                PatientId: ExecutionScope.PatientId,
                SessionPurpose: sessionPurpose,
                CopilotSessionId: copilotSessionId,
                PreviousCopilotSessionId: null,
                SessionState: CopilotSessionState.Active,
                ClinicalModeSnapshot: clinicalModeSnapshot,
                LastUserLanguageTag: lastUserLanguageTag,
                CreatedAtUtc: timestampUtc,
                LastTurnAtUtc: timestampUtc,
                RotatedAtUtc: null,
                ClosedAtUtc: null));

    /// <summary>
    /// Queries active unified series observations from <c>v_active_observations</c> for the bound patient (<c>SPEC-09</c> &amp; <c>SPEC-11</c>).
    /// </summary>
    /// <param name="seriesFilter">Optional exact series IDs, codes or <c>obs:uuid</c> references to the same series.</param>
    /// <param name="startDate">Optional inclusive start local date.</param>
    /// <param name="endDate">Optional inclusive end local date.</param>
    /// <param name="maxResults">Maximum rows to return.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Chronologically ordered active observations.</returns>
    Task<IReadOnlyList<ActiveSeriesObservationRecord>> QueryActiveSeriesObservationsAsync(
        IReadOnlyCollection<string>? seriesFilter,
        DateOnly? startDate,
        DateOnly? endDate,
        int maxResults,
        CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ActiveSeriesObservationRecord>>([]);

    /// <summary>
    /// Appends one or more standardized observations (or linear amendments) atomically to <c>observations</c> and <c>observation_codings</c>.
    /// </summary>
    /// <param name="requests">Observations to commit.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Persisted <see cref="ActiveSeriesObservationRecord"/> items.</returns>
    Task<IReadOnlyList<ActiveSeriesObservationRecord>> AppendSeriesObservationsAsync(
        IReadOnlyList<WriteSeriesObservationRequest> requests,
        CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ActiveSeriesObservationRecord>>([]);

    /// <summary>
    /// Queries medication and supplement courses from <c>medication_plans</c> for the bound patient (<c>SPEC-09</c> &amp; <c>SPEC-11</c>).
    /// </summary>
    /// <param name="startDate">Optional window start date.</param>
    /// <param name="endDate">Optional window end date.</param>
    /// <param name="activeInWindowOnly">True for <c>plan</c> view; false for full <c>history</c>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Matching <see cref="MedicationPlanRecord"/> courses.</returns>
    Task<IReadOnlyList<MedicationPlanRecord>> QueryMedicationPlansAsync(
        DateOnly? startDate,
        DateOnly? endDate,
        bool activeInWindowOnly,
        CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MedicationPlanRecord>>([]);

    /// <summary>
    /// Queries indexed cross-modal events from <c>clinical_timeline_events</c> (<c>SPEC-09</c> &amp; <c>SPEC-11</c>).
    /// </summary>
    /// <param name="startDate">Optional inclusive start date.</param>
    /// <param name="endDate">Optional inclusive end date.</param>
    /// <param name="eventKinds">Optional event kind filter.</param>
    /// <param name="maxResults">Maximum events to return.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered <see cref="TimelineEventRecord"/> items.</returns>
    Task<IReadOnlyList<TimelineEventRecord>> QueryTimelineEventsAsync(
        DateOnly? startDate,
        DateOnly? endDate,
        IReadOnlyCollection<string>? eventKinds,
        int maxResults,
        CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TimelineEventRecord>>([]);

    /// <summary>
    /// Appends verified cross-modal timeline events to <c>clinical_timeline_events</c>.
    /// </summary>
    /// <param name="events">Events to persist.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous write.</returns>
    Task AppendTimelineEventsAsync(
        IReadOnlyList<TimelineEventRecord> events,
        CancellationToken ct) =>
        Task.CompletedTask;

    /// <summary>
    /// Reads the bound patient's current <c>vault_mutation_seq</c> and active <c>Steward 2.0</c> snapshot if unexpired (<c>SPEC-11</c> H10).
    /// </summary>
    /// <param name="asOfUtc">Evaluation UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Current mutation sequence and unexpired active snapshot (if valid).</returns>
    Task<(long VaultMutationSeq, StewardSnapshotRecord? ActiveSnapshot)> GetCurrentStewardStateAsync(
        DateTimeOffset asOfUtc,
        CancellationToken ct) =>
        Task.FromResult<(long, StewardSnapshotRecord?)>((1L, null));

    /// <summary>
    /// Publishes a verified <c>Steward 2.0</c> snapshot via optimistic compare-and-swap on <c>source_revision</c> (<c>SPEC-11</c> H10).
    /// </summary>
    /// <param name="snapshot">Verified snapshot record.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> if published; <see langword="false"/> if superseded by a newer vault mutation.</returns>
    Task<bool> TryPublishStewardSnapshotAsync(
        StewardSnapshotRecord snapshot,
        CancellationToken ct) =>
        Task.FromResult(false);

    /// <summary>
    /// Loads user-confirmed coding aliases (<c>name_key|unit_ucum -&gt; code</c>) for the bound patient.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Dictionary of confirmed aliases.</returns>
    Task<IReadOnlyDictionary<string, string>> GetUserCodingAliasesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(StringComparer.Ordinal));
}
