using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Ingestion;

/// <summary>
/// Persists, loads, confirms, and discards staged multimodal extractions in <c>medical.db.extractions</c> (<c>SPEC-10</c> Section 2.3).
/// </summary>
public sealed class SqliteExtractionStagingRepository
{
    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteExtractionStagingRepository"/> class.
    /// </summary>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="timeProvider">Clock provider.</param>
    public SqliteExtractionStagingRepository(SqlCipherConnectionFactory connectionFactory, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Stages an extraction draft in <c>medical.db.extractions</c> (<c>awaiting_user_confirmation</c>).
    /// </summary>
    public async Task StageDraftAsync(
        Guid userId,
        ReadOnlyMemory<byte> kdfSalt,
        StagedExtractionDraftRecord draft,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draft);
        string extId = VaultKeyManager.ValidateAndFormatUuidV7(draft.ExtractionId, nameof(draft));
        string patId = VaultKeyManager.ValidateAndFormatUuidV7(draft.PatientId, nameof(draft));
        string draftJson = JsonSerializer.Serialize(new DraftEnvelope(draft.TableReadings, draft.ProseFacts));
        string payloadSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(draftJson)));
        string reviewState = MapToSchemaReviewState(draft.Status);

        SqliteConnection conn = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, kdfSalt, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO extractions (
                    extraction_id, patient_id, source_kind, source_ref, source_document_id,
                    attempt_number, extractor_tag, review_state, report_date_local,
                    date_source, raw_draft_json, payload_sha256, created_at_utc
                ) VALUES (
                    $ext_id, $pat_id, 'document', $src_ref, $doc_id,
                    1, $ext_tag, $state, NULL,
                    'message_timestamp', $json, $sha, $now
                );
                """;
            cmd.Parameters.AddWithValue("$ext_id", extId);
            cmd.Parameters.AddWithValue("$pat_id", patId);
            cmd.Parameters.AddWithValue("$src_ref", draft.SourceDocumentId?.ToString("D") ?? extId);
            cmd.Parameters.AddWithValue("$doc_id", SqliteValueCodec.FormatNullableGuid(draft.SourceDocumentId));
            cmd.Parameters.AddWithValue("$ext_tag", draft.SourceKind);
            cmd.Parameters.AddWithValue("$state", reviewState);
            cmd.Parameters.AddWithValue("$json", draftJson);
            cmd.Parameters.AddWithValue("$sha", payloadSha);
            cmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(draft.CreatedAtUtc));
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Loads a staged extraction draft for a specific patient, or <see langword="null"/> if not found.
    /// </summary>
    public async Task<StagedExtractionDraftRecord?> GetDraftAsync(
        Guid userId,
        ReadOnlyMemory<byte> kdfSalt,
        Guid patientId,
        Guid extractionId,
        CancellationToken ct)
    {
        string patId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));
        string extId = VaultKeyManager.ValidateAndFormatUuidV7(extractionId, nameof(extractionId));

        SqliteConnection conn = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, kdfSalt, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT source_document_id, extractor_tag, review_state, raw_draft_json, created_at_utc
                FROM extractions
                WHERE patient_id = $pat_id AND extraction_id = $ext_id;
                """;
            cmd.Parameters.AddWithValue("$pat_id", patId);
            cmd.Parameters.AddWithValue("$ext_id", extId);
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    return null;
                }

                Guid? docId = await reader.IsDBNullAsync(0, ct).ConfigureAwait(false) ? null : Guid.ParseExact(reader.GetString(0), "D");
                string srcKind = reader.GetString(1);
                string status = reader.GetString(2);
                DraftEnvelope env = JsonSerializer.Deserialize<DraftEnvelope>(reader.GetString(3)) ?? new DraftEnvelope([], []);
                DateTimeOffset created = SqliteValueCodec.ParseUtc(reader.GetString(4));

                return new StagedExtractionDraftRecord(
                    extractionId, patientId, docId, srcKind, status,
                    string.Equals(status, "awaiting_user_confirmation", StringComparison.Ordinal),
                    env.TableReadings, env.ProseFacts, created);
            }
        }
    }

    /// <summary>
    /// Retrieves the newest extraction awaiting confirmation for a patient.
    /// </summary>
    public async Task<StagedExtractionDraftRecord?> GetLatestPendingDraftAsync(
        Guid userId,
        ReadOnlyMemory<byte> kdfSalt,
        Guid patientId,
        CancellationToken ct)
    {
        string patId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));
        SqliteConnection conn = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, kdfSalt, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT extraction_id, source_document_id, extractor_tag, raw_draft_json, created_at_utc
                FROM extractions
                WHERE patient_id = $pat_id AND review_state = 'awaiting_user_confirmation'
                ORDER BY created_at_utc DESC, extraction_id DESC
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$pat_id", patId);
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    return null;
                }

                Guid extractionId = Guid.ParseExact(reader.GetString(0), "D");
                Guid? documentId = await reader.IsDBNullAsync(1, ct).ConfigureAwait(false)
                    ? null
                    : Guid.ParseExact(reader.GetString(1), "D");
                DraftEnvelope envelope = JsonSerializer.Deserialize<DraftEnvelope>(reader.GetString(3)) ?? new DraftEnvelope([], []);
                return new StagedExtractionDraftRecord(
                    extractionId,
                    patientId,
                    documentId,
                    reader.GetString(2),
                    "awaiting_user_confirmation",
                    true,
                    envelope.TableReadings,
                    envelope.ProseFacts,
                    SqliteValueCodec.ParseUtc(reader.GetString(4)));
            }
        }
    }

    /// <summary>
    /// Atomically commits an <c>awaiting_user_confirmation</c> extraction through <see cref="IStandardizationEngine"/> into <see cref="IPatientClinicalScope"/>.
    /// </summary>
    public async Task<int> ConfirmAndCommitDraftAsync(
        Guid userId,
        ReadOnlyMemory<byte> kdfSalt,
        IPatientClinicalScope clinicalScope,
        Guid patientId,
        Guid extractionId,
        IStandardizationEngine standardizationEngine,
        DateOnly fallbackDate,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clinicalScope);
        ArgumentNullException.ThrowIfNull(standardizationEngine);

        StagedExtractionDraftRecord? draft = await GetDraftAsync(userId, kdfSalt, patientId, extractionId, ct).ConfigureAwait(false);
        if (draft is null || !string.Equals(draft.Status, "awaiting_user_confirmation", StringComparison.Ordinal))
        {
            return 0;
        }

        IReadOnlyDictionary<string, string> userAliases = await clinicalScope.GetUserCodingAliasesAsync(ct).ConfigureAwait(false);
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        List<WriteSeriesObservationRequest> writes = BuildWriteRequests(draft, standardizationEngine, userAliases, fallbackDate, nowUtc);

        if (writes.Count > 0)
        {
            _ = await clinicalScope.AppendSeriesObservationsAsync(writes, ct).ConfigureAwait(false);
        }

        await UpdateExtractionStatusAsync(userId, kdfSalt, patientId, extractionId, "user_confirmed", ct).ConfigureAwait(false);
        return writes.Count;
    }

    /// <summary>
    /// Marks a staged extraction as <c>rejected</c> without writing observations.
    /// </summary>
    public Task DiscardDraftAsync(
        Guid userId,
        ReadOnlyMemory<byte> kdfSalt,
        Guid patientId,
        Guid extractionId,
        CancellationToken ct) =>
        UpdateExtractionStatusAsync(userId, kdfSalt, patientId, extractionId, "rejected", ct);

    /// <summary>
    /// Validates composite ownership, revision fencing, and absence of hard-DOB document quarantine (<c>SPEC-13</c> <c>F14</c>),
    /// then standardizes and commits the included edited table rows to <c>observations</c>.
    /// </summary>
    public async Task<(bool Accepted, string? RejectReason, int CommittedCount)> ConfirmEditedTableRowsAsync(
        Guid userId,
        ReadOnlyMemory<byte> kdfSalt,
        IPatientClinicalScope clinicalScope,
        Guid patientId,
        Guid extractionId,
        int expectedRevision,
        IReadOnlyList<AiMedical.Domain.Ui.EditableTableRowDto> editedRows,
        IStandardizationEngine standardizationEngine,
        DateOnly fallbackDate,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clinicalScope);
        ArgumentNullException.ThrowIfNull(editedRows);
        ArgumentNullException.ThrowIfNull(standardizationEngine);

        (StagedExtractionDraftRecord? draft, int actualRevision, bool hasHardDobQuarantine) =
            await LoadDraftWithRevisionAndQuarantineStateAsync(userId, kdfSalt, patientId, extractionId, ct).ConfigureAwait(false);
        if (hasHardDobQuarantine)
        {
            return (false, "hard_dob_quarantine_unoverridable", 0);
        }

        if (draft is null || !string.Equals(draft.Status, "awaiting_user_confirmation", StringComparison.Ordinal))
        {
            return (false, "extraction_not_pending", 0);
        }

        if (actualRevision != expectedRevision)
        {
            return (false, "revision_mismatch", 0);
        }

        List<TableExtractedReadingDraft> updatedReadings = MapEditedRowsToReadings(editedRows, fallbackDate);
        StagedExtractionDraftRecord mergedDraft = draft with { TableReadings = updatedReadings };
        IReadOnlyDictionary<string, string> userAliases = await clinicalScope.GetUserCodingAliasesAsync(ct).ConfigureAwait(false);
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        List<WriteSeriesObservationRequest> writes = BuildWriteRequests(mergedDraft, standardizationEngine, userAliases, fallbackDate, nowUtc);
        if (writes.Count > 0)
        {
            _ = await clinicalScope.AppendSeriesObservationsAsync(writes, ct).ConfigureAwait(false);
        }

        await UpdateExtractionStatusAsync(userId, kdfSalt, patientId, extractionId, "user_confirmed", ct).ConfigureAwait(false);
        return (true, null, writes.Count);
    }

    private async Task<(StagedExtractionDraftRecord? Draft, int AttemptNumber, bool HasHardDobQuarantine)> LoadDraftWithRevisionAndQuarantineStateAsync(
        Guid userId,
        ReadOnlyMemory<byte> kdfSalt,
        Guid patientId,
        Guid extractionId,
        CancellationToken ct)
    {
        string patId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));
        string extId = VaultKeyManager.ValidateAndFormatUuidV7(extractionId, nameof(extractionId));

        SqliteConnection conn = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, kdfSalt, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            bool hardDobQuarantined = await HasActiveHardDobQuarantineAsync(conn, patId, ct).ConfigureAwait(false);
            (StagedExtractionDraftRecord? draft, int attempt) = await ReadDraftAndAttemptAsync(conn, patientId, extractionId, patId, extId, ct)
                .ConfigureAwait(false);
            return (draft, attempt, hardDobQuarantined);
        }
    }

    private static async Task<bool> HasActiveHardDobQuarantineAsync(SqliteConnection conn, string patId, CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT 1
            FROM document_intake_staging
            WHERE uploaded_in_patient_id = $pat_id
              AND resolution_state = 'awaiting_user'
              AND mismatch_reason_code IN ('sibling_or_self_match', 'dob_mismatch_unknown_person')
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$pat_id", patId);
        object? val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return val is not null and not DBNull;
    }

    private static async Task<(StagedExtractionDraftRecord? Draft, int Attempt)> ReadDraftAndAttemptAsync(
        SqliteConnection conn,
        Guid patientId,
        Guid extractionId,
        string patId,
        string extId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT source_document_id, extractor_tag, review_state, raw_draft_json, created_at_utc, attempt_number
            FROM extractions
            WHERE patient_id = $pat_id AND extraction_id = $ext_id;
            """;
        cmd.Parameters.AddWithValue("$pat_id", patId);
        cmd.Parameters.AddWithValue("$ext_id", extId);
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return (null, 0);
            }

            Guid? docId = await reader.IsDBNullAsync(0, ct).ConfigureAwait(false) ? null : Guid.ParseExact(reader.GetString(0), "D");
            string srcKind = reader.GetString(1);
            string status = reader.GetString(2);
            DraftEnvelope env = JsonSerializer.Deserialize<DraftEnvelope>(reader.GetString(3)) ?? new DraftEnvelope([], []);
            DateTimeOffset created = SqliteValueCodec.ParseUtc(reader.GetString(4));
            int attempt = reader.GetInt32(5);
            var record = new StagedExtractionDraftRecord(
                extractionId, patientId, docId, srcKind, status,
                string.Equals(status, "awaiting_user_confirmation", StringComparison.Ordinal),
                env.TableReadings, env.ProseFacts, created);
            return (record, attempt);
        }
    }

    private static List<TableExtractedReadingDraft> MapEditedRowsToReadings(
        IReadOnlyList<AiMedical.Domain.Ui.EditableTableRowDto> editedRows,
        DateOnly fallbackDate)
    {
        List<TableExtractedReadingDraft> list = [];
        foreach (AiMedical.Domain.Ui.EditableTableRowDto row in editedRows)
        {
            if (!row.Included || string.IsNullOrWhiteSpace(row.NameText) || string.IsNullOrWhiteSpace(row.ValueText))
            {
                continue;
            }

            DateOnly rowDate = DateOnly.TryParseExact(row.LocalDateIso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed)
                ? parsed
                : fallbackDate;
            list.Add(new TableExtractedReadingDraft(
                PageNumber: 1,
                RowIndex: Math.Max(0, row.RowIndex),
                PanelHeadingText: string.Empty,
                NameText: row.NameText.Trim(),
                ValueText: row.ValueText.Trim(),
                UnitText: row.UnitText?.Trim() ?? string.Empty,
                RefRangeText: row.RefRangeText?.Trim() ?? string.Empty,
                PrintedFlagText: row.PrintedFlagText?.Trim() ?? string.Empty,
                RowDate: rowDate));
        }

        return list;
    }

    private static List<WriteSeriesObservationRequest> BuildWriteRequests(
        StagedExtractionDraftRecord draft,
        IStandardizationEngine engine,
        IReadOnlyDictionary<string, string> userAliases,
        DateOnly fallbackDate,
        DateTimeOffset nowUtc)
    {
        List<WriteSeriesObservationRequest> writes = [];
        AppendTableRowWrites(draft, engine, userAliases, fallbackDate, nowUtc, writes);
        AppendProseFactWrites(draft, engine, userAliases, fallbackDate, nowUtc, writes);
        return writes;
    }

    private static void AppendTableRowWrites(
        StagedExtractionDraftRecord draft,
        IStandardizationEngine engine,
        IReadOnlyDictionary<string, string> userAliases,
        DateOnly fallbackDate,
        DateTimeOffset nowUtc,
        List<WriteSeriesObservationRequest> writes)
    {
        foreach (TableExtractedReadingDraft row in draft.TableReadings)
        {
            DateOnly localDate = row.RowDate ?? fallbackDate;
            StandardizedReadingResult std = engine.Standardize(new StandardizationDraftInput(
                NameText: row.NameText,
                ValueText: row.ValueText,
                UnitText: row.UnitText,
                RefRangeText: row.RefRangeText,
                PrintedFlagText: row.PrintedFlagText,
                PanelHeadingText: row.PanelHeadingText,
                SpecimenText: string.Empty,
                Kind: ObservationKind.Measurement,
                LocalDate: localDate,
                ReferenceToday: fallbackDate,
                UserConfirmedAliases: userAliases));

            if (!std.IsQualityAccepted)
            {
                continue;
            }

            DateTimeOffset obsUtc = new(localDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            writes.Add(new WriteSeriesObservationRequest(
                ObservationId: UuidV7.NewUuidV7(nowUtc),
                Standardized: std,
                Kind: ObservationKind.Measurement,
                Modality: "lab_report",
                ObservedAtUtc: obsUtc,
                LocalDate: localDate,
                AssertionPolarity: "present",
                ExtractionId: draft.ExtractionId,
                SourceDocumentId: draft.SourceDocumentId,
                SourcePageNumber: row.PageNumber,
                SourceRowIndex: row.RowIndex,
                PanelHeadingText: row.PanelHeadingText,
                RefRangeText: row.RefRangeText,
                PrintedFlagText: row.PrintedFlagText));
        }
    }

    private static void AppendProseFactWrites(
        StagedExtractionDraftRecord draft,
        IStandardizationEngine engine,
        IReadOnlyDictionary<string, string> userAliases,
        DateOnly fallbackDate,
        DateTimeOffset nowUtc,
        List<WriteSeriesObservationRequest> writes)
    {
        foreach (ProseExtractedFactDraft fact in draft.ProseFacts)
        {
            if (fact.Kind is not (ProseExtractedFactKind.DiagnosisOrCondition or ProseExtractedFactKind.InProseMeasurement))
            {
                continue;
            }

            ObservationKind kind = fact.Kind == ProseExtractedFactKind.DiagnosisOrCondition ? ObservationKind.Condition : ObservationKind.Measurement;
            DateOnly localDate = fact.EventDate ?? fallbackDate;
            StandardizedReadingResult std = engine.Standardize(new StandardizationDraftInput(
                NameText: fact.NameText,
                ValueText: fact.ValueText,
                UnitText: fact.UnitText,
                Kind: kind,
                LocalDate: localDate,
                ReferenceToday: fallbackDate,
                UserConfirmedAliases: userAliases));

            if (!std.IsQualityAccepted)
            {
                continue;
            }

            DateTimeOffset obsUtc = new(localDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            writes.Add(new WriteSeriesObservationRequest(
                ObservationId: UuidV7.NewUuidV7(nowUtc),
                Standardized: std,
                Kind: kind,
                Modality: "clinical_note_prose",
                ObservedAtUtc: obsUtc,
                LocalDate: localDate,
                AssertionPolarity: NormalizePolarity(fact.Polarity),
                ExtractionId: draft.ExtractionId,
                SourceDocumentId: draft.SourceDocumentId,
                SourcePageNumber: fact.PageNumber,
                SourceRowIndex: 0));
        }
    }

    private static string NormalizePolarity(string raw) =>
        raw switch
        {
            "absent_negated" => "absent_negated",
            "resolved" => "resolved",
            "historical" => "historical",
            _ => "present",
        };

    private static string MapToSchemaReviewState(string rawStatus) =>
        rawStatus switch
        {
            "auto_verified" => "auto_verified",
            "user_confirmed" or "committed" => "user_confirmed",
            "rejected" or "discarded" => "rejected",
            _ => "awaiting_user_confirmation",
        };

    private async Task UpdateExtractionStatusAsync(
        Guid userId,
        ReadOnlyMemory<byte> kdfSalt,
        Guid patientId,
        Guid extractionId,
        string reviewState,
        CancellationToken ct)
    {
        SqliteConnection conn = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, kdfSalt, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE extractions
                SET review_state = $state
                WHERE patient_id = $pat_id AND extraction_id = $ext_id;
                """;
            cmd.Parameters.AddWithValue("$state", reviewState);
            cmd.Parameters.AddWithValue("$pat_id", VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId)));
            cmd.Parameters.AddWithValue("$ext_id", VaultKeyManager.ValidateAndFormatUuidV7(extractionId, nameof(extractionId)));
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private sealed record DraftEnvelope(
        IReadOnlyList<TableExtractedReadingDraft> TableReadings,
        IReadOnlyList<ProseExtractedFactDraft> ProseFacts);
}
