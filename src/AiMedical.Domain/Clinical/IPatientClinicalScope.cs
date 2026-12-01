using AiMedical.Domain.Primitives;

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
    /// Queries longitudinal laboratory observations strictly for the bound patient.
    /// </summary>
    /// <param name="loincFilter">Optional LOINC filter for a single analyte series.</param>
    /// <param name="fromUtc">Optional inclusive lower specimen timestamp bound.</param>
    /// <param name="toUtc">Optional inclusive upper specimen timestamp bound.</param>
    /// <param name="maxResults">Maximum observations to return (<c>&gt; 0</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Chronologically ordered laboratory observations for the bound patient.</returns>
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

    /// <summary>
    /// Retrieves the active clinical <see cref="CopilotSessionBinding"/> for the bound patient, if one exists.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The active clinical <see cref="CopilotSessionBinding"/>, or <see langword="null"/>.</returns>
    Task<CopilotSessionBinding?> GetActiveCopilotSessionAsync(CancellationToken ct);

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
}
