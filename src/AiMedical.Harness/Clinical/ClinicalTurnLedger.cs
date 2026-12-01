using System.Collections.Concurrent;
using AiMedical.ClinicalEngine.Calculators;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.Domain.Clinical;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Thread-safe per-turn provenance and record ledger tracking every <see cref="LabObservationRecord"/>,
/// deterministic <c>AiMedical.ClinicalEngine</c> calculation provenance ID, <see cref="EvidenceChunk"/>,
/// regimen, anthropometric measurement, and interference alert retrieved during a clinical turn.
/// </summary>
public sealed class ClinicalTurnLedger
{
    private readonly ConcurrentDictionary<Guid, LabObservationRecord> _observations = new();
    private readonly ConcurrentDictionary<string, string> _calculations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, EvidenceChunk> _evidenceChunks = new();
    private readonly ConcurrentDictionary<Guid, MedicationRegimenRecord> _medications = new();
    private readonly ConcurrentDictionary<Guid, AnthropometricEntry> _anthropometrics = new();
    private readonly ConcurrentDictionary<Guid, SymptomEpisodeRecord> _symptoms = new();
    private readonly ConcurrentBag<LabInterferenceAlert> _interferenceAlerts = [];
    private readonly ConcurrentBag<PanicThresholdEvaluation> _panicEvaluations = [];

    /// <summary>
    /// Gets all laboratory observations loaded during the turn keyed by <see cref="LabObservationRecord.ObservationId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, LabObservationRecord> ObservationsById => _observations;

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
    /// Gets all anthropometric measurements loaded during the turn keyed by <see cref="AnthropometricEntry.MeasurementId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, AnthropometricEntry> AnthropometricsById => _anthropometrics;

    /// <summary>
    /// Gets all symptom episodes loaded during the turn keyed by <see cref="SymptomEpisodeRecord.EpisodeId"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, SymptomEpisodeRecord> SymptomsById => _symptoms;

    /// <summary>
    /// Gets all pre-analytical medication/supplement assay interference alerts detected during the turn.
    /// </summary>
    public IReadOnlyCollection<LabInterferenceAlert> InterferenceAlerts => _interferenceAlerts;

    /// <summary>
    /// Gets all critical panic threshold evaluations triggered during the turn.
    /// </summary>
    public IReadOnlyCollection<PanicThresholdEvaluation> PanicEvaluations => _panicEvaluations;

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
    /// Registers a critical panic threshold evaluation.
    /// </summary>
    /// <param name="evaluation">Triggered <see cref="PanicThresholdEvaluation"/>.</param>
    public void RecordPanicEvaluation(PanicThresholdEvaluation evaluation)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        _panicEvaluations.Add(evaluation);
    }
}
