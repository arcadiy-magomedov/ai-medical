using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Domain.Steward;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Repositories;

public sealed partial class SqlitePatientClinicalScope
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ActiveSeriesObservationRecord>> QueryActiveSeriesObservationsAsync(
        IReadOnlyCollection<string>? seriesFilter,
        DateOnly? startDate,
        DateOnly? endDate,
        int maxResults,
        CancellationToken ct)
    {
        int clamped = maxResults;
        if (maxResults != int.MaxValue)
        {
            int requestedResults = maxResults <= 0 ? 100 : maxResults;
            clamped = Math.Clamp(requestedResults, 1, 2000);
        }
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT observation_id, patient_id, lineage_root_id, revision_seq,
                       source_document_id, source_page_number, kind, modality, panel_heading_text,
                       observed_at_utc, local_date, name_text, value_text, unit_text,
                       ref_range_text, printed_flag_text, specimen_text, name_key,
                       value_kind, comparator, value_decimal_text, unit_ucum,
                       canonical_value_text, canonical_unit_ucum,
                       canonical_ref_low_num, canonical_ref_high_num, computed_flag, assertion_polarity,
                       coding_outcome, code_system, code_value, display_name_en,
                       series_id, method_equivalence_key, bundle_version
                FROM v_active_observations
                WHERE patient_id = $patient_id
                  AND ($start_date IS NULL OR local_date >= $start_date)
                  AND ($end_date IS NULL OR local_date <= $end_date)
                  AND ($series IS NULL
                       OR series_id COLLATE NOCASE IN (SELECT value FROM json_each($series))
                       OR code_value COLLATE NOCASE IN (SELECT value FROM json_each($series))
                       OR series_id IN (
                           SELECT c.series_id FROM observation_codings c
                           JOIN json_each($series) f ON c.observation_id = lower(substr(f.value, 5))
                           WHERE c.patient_id = $patient_id AND substr(f.value, 1, 4) = 'obs:'))
                ORDER BY local_date DESC, observed_at_utc DESC, observation_id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            cmd.Parameters.AddWithValue("$start_date", SqliteValueCodec.FormatNullableDateOnly(startDate));
            cmd.Parameters.AddWithValue("$end_date", SqliteValueCodec.FormatNullableDateOnly(endDate));
            cmd.Parameters.AddWithValue("$series", seriesFilter is { Count: > 0 } ? JsonSerializer.Serialize(seriesFilter) : DBNull.Value);
            cmd.Parameters.AddWithValue("$limit", clamped);

            List<ActiveSeriesObservationRecord> results = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    results.Add(MapActiveObservation(reader));
                }
            }

            results.Reverse();
            return results;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ActiveSeriesObservationRecord>> AppendSeriesObservationsAsync(
        IReadOnlyList<WriteSeriesObservationRequest> requests,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            return [];
        }

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)tx;
                List<string> writtenIds = new(requests.Count);
                foreach (WriteSeriesObservationRequest req in requests.Where(static r => r.Standardized.IsQualityAccepted))
                {
                    string obsId = await AppendSingleSeriesObservationInternalAsync(connection, sqliteTx, req, ct).ConfigureAwait(false);
                    writtenIds.Add(obsId);
                }

                await IncrementVaultMutationSeqAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return await ReloadActiveObservationsByIdAsync(connection, writtenIds, ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MedicationPlanRecord>> QueryMedicationPlansAsync(
        DateOnly? startDate,
        DateOnly? endDate,
        bool activeInWindowOnly,
        CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT p.plan_id, p.patient_id, p.concept_key, p.display_name, p.canonical_generic_en,
                       p.dose_amount_text, p.dose_unit_ucum, p.schedule_grammar_json, p.lifecycle_status,
                       p.started_date, p.ended_date, p.stop_reason, p.washout_window_hours,
                       p.lab_interference_tags, p.source_document_id,
                       m.active_from_utc, m.active_until_utc, m.washout_until_utc
                FROM medication_plans p
                LEFT JOIN medications_and_supplements m ON m.patient_id = p.patient_id AND m.regimen_id = p.plan_id
                WHERE p.patient_id = $patient_id
                ORDER BY p.started_date DESC, p.plan_id ASC;
                """;
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

            List<MedicationPlanRecord> plans = [];
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    MedicationPlanRecord plan = MapMedicationPlan(reader, nowUtc);
                    if (MatchesMedicationWindow(plan, startDate, endDate, activeInWindowOnly))
                    {
                        plans.Add(plan);
                    }
                }
            }

            return plans;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TimelineEventRecord>> QueryTimelineEventsAsync(
        DateOnly? startDate,
        DateOnly? endDate,
        IReadOnlyCollection<string>? eventKinds,
        int maxResults,
        CancellationToken ct)
    {
        int clamped = Math.Clamp(maxResults <= 0 ? 50 : maxResults, 1, 500);
        HashSet<string>? kindFilter = eventKinds is { Count: > 0 }
            ? new HashSet<string>(eventKinds, StringComparer.OrdinalIgnoreCase)
            : null;

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT event_id, patient_id, event_date, event_kind, series_or_concept_key,
                       polarity, headline_scrubbed, structured_payload_json, source_rid, created_at_utc
                FROM clinical_timeline_events
                WHERE patient_id = $patient_id
                  AND ($start_date IS NULL OR event_date >= $start_date)
                  AND ($end_date IS NULL OR event_date <= $end_date)
                ORDER BY event_date DESC, created_at_utc DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            cmd.Parameters.AddWithValue("$start_date", SqliteValueCodec.FormatNullableDateOnly(startDate));
            cmd.Parameters.AddWithValue("$end_date", SqliteValueCodec.FormatNullableDateOnly(endDate));
            cmd.Parameters.AddWithValue("$limit", clamped);

            List<TimelineEventRecord> events = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    TimelineEventRecord ev = MapTimelineEvent(reader);
                    if (kindFilter is null || kindFilter.Contains(ev.EventKind))
                    {
                        events.Add(ev);
                    }
                }
            }

            return events;
        }
    }

    /// <inheritdoc />
    public async Task AppendTimelineEventsAsync(
        IReadOnlyList<TimelineEventRecord> events,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0)
        {
            return;
        }

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)tx;
                foreach (TimelineEventRecord ev in events)
                {
                    await VerifySourceRidOwnershipAsync(connection, sqliteTx, ev.SourceRid, ct).ConfigureAwait(false);
                    await InsertTimelineEventInternalAsync(connection, sqliteTx, ev, ct).ConfigureAwait(false);
                }

                await IncrementVaultMutationSeqAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task<(long VaultMutationSeq, StewardSnapshotRecord? ActiveSnapshot)> GetCurrentStewardStateAsync(
        DateTimeOffset asOfUtc,
        CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            long seq = await ReadCurrentMutationSeqAsync(connection, null, ct).ConfigureAwait(false);
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT snapshot_id, patient_id, version_number, source_revision,
                       source_watermark_sha256, engine_bundle_version, valid_until_utc,
                       snapshot_json, is_current, created_at_utc
                FROM patient_clinical_state_snapshots
                WHERE patient_id = $patient_id AND is_current = 1
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    return (seq, null);
                }

                StewardSnapshotRecord snap = new(
                    SnapshotId: Guid.ParseExact(reader.GetString(0), "D"),
                    PatientId: Guid.ParseExact(reader.GetString(1), "D"),
                    VersionNumber: reader.GetInt32(2),
                    SourceRevision: reader.GetInt64(3),
                    SourceWatermarkSha256: reader.GetString(4),
                    EngineBundleVersion: reader.GetString(5),
                    ValidUntilUtc: SqliteValueCodec.ParseUtc(reader.GetString(6)),
                    SnapshotJson: reader.GetString(7),
                    IsCurrent: reader.GetInt64(8) == 1,
                    CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(9)));

                bool valid = snap.SourceRevision == seq && asOfUtc < snap.ValidUntilUtc;
                return (seq, valid ? snap : null);
            }
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryPublishStewardSnapshotAsync(
        StewardSnapshotRecord snapshot,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SqliteValueCodec.EnsureJsonObject(snapshot.SnapshotJson, nameof(snapshot));

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)tx;
                long currentSeq = await ReadCurrentMutationSeqAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                if (currentSeq != snapshot.SourceRevision)
                {
                    return false;
                }

                int nextVer = await ReadNextSnapshotVersionAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                using (SqliteCommand demote = connection.CreateCommand())
                {
                    demote.Transaction = sqliteTx;
                    demote.CommandText = "UPDATE patient_clinical_state_snapshots SET is_current = 0 WHERE patient_id = $patient_id AND is_current = 1;";
                    demote.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
                    _ = await demote.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                using (SqliteCommand insert = connection.CreateCommand())
                {
                    insert.Transaction = sqliteTx;
                    insert.CommandText = """
                        INSERT INTO patient_clinical_state_snapshots (
                            snapshot_id, patient_id, version_number, source_revision,
                            source_watermark_sha256, engine_bundle_version, valid_until_utc,
                            snapshot_json, is_current, created_at_utc
                        ) VALUES (
                            $id, $patient_id, $ver, $rev, $wm, $bundle, $valid_until, $json, 1, $created
                        );
                        """;
                    insert.Parameters.AddWithValue("$id", VaultKeyManager.ValidateAndFormatUuidV7(snapshot.SnapshotId, nameof(snapshot)));
                    insert.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
                    insert.Parameters.AddWithValue("$ver", nextVer);
                    insert.Parameters.AddWithValue("$rev", snapshot.SourceRevision);
                    insert.Parameters.AddWithValue("$wm", SqliteValueCodec.NormalizeSha256HexLower(snapshot.SourceWatermarkSha256, nameof(snapshot)));
                    insert.Parameters.AddWithValue("$bundle", snapshot.EngineBundleVersion);
                    insert.Parameters.AddWithValue("$valid_until", SqliteValueCodec.FormatUtc(snapshot.ValidUntilUtc));
                    insert.Parameters.AddWithValue("$json", snapshot.SnapshotJson);
                    insert.Parameters.AddWithValue("$created", SqliteValueCodec.FormatUtc(snapshot.CreatedAtUtc));
                    _ = await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);
                return true;
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, string>> GetUserCodingAliasesAsync(CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT name_key, unit_ucum, target_code_value FROM user_coding_aliases WHERE patient_id = $patient_id;";
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

            Dictionary<string, string> map = new(StringComparer.Ordinal);
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    map[$"{reader.GetString(0)}|{reader.GetString(1)}"] = reader.GetString(2);
                }
            }

            return map;
        }
    }

    private async Task MirrorMedicationPlanToV3InternalAsync(
        SqliteConnection connection,
        SqliteTransaction tx,
        string canonicalRegimenId,
        UpsertMedicationRegimenRequestDto request,
        CancellationToken ct)
    {
        string conceptKey = request.RxCui is { } cui
            ? $"rxnorm:{cui.Value}"
            : $"text:{SqliteMedicalVaultRepository.ToLowerKey(request.CanonicalNameEn.Trim())}";
        string startedDate = SqliteValueCodec.FormatUtc(request.ActiveFromUtc)[..10];
        string? endedDate = request.ActiveUntilUtc is { } u ? SqliteValueCodec.FormatUtc(u)[..10] : null;
        string status = endedDate is null ? "active" : "stopped";
        string schedJson = JsonSerializer.Serialize(new { scheduleCode = request.ScheduleCode, route = request.AdministrationRoute.ToString() });
        string tagsJson = SqliteValueCodec.SerializeStringList(request.LabInterferenceTags);
        string nowIso = SqliteValueCodec.FormatUtc(request.RequestedAtUtc);

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO medication_plans (
                plan_id, patient_id, concept_key, display_name, canonical_generic_en,
                dose_amount_text, dose_unit_ucum, schedule_grammar_json, lifecycle_status,
                started_date, ended_date, stop_reason, washout_window_hours, lab_interference_tags,
                source_document_id, created_at_utc, updated_at_utc
            ) VALUES (
                $plan_id, $patient_id, $concept, $disp, $generic,
                $dose_amt, $dose_u, $sched, $status,
                $start_d, $end_d, NULL, $washout, $tags,
                NULL, $now, $now
            )
            ON CONFLICT(plan_id) DO UPDATE SET
                concept_key = excluded.concept_key,
                display_name = excluded.display_name,
                canonical_generic_en = excluded.canonical_generic_en,
                dose_amount_text = excluded.dose_amount_text,
                dose_unit_ucum = excluded.dose_unit_ucum,
                schedule_grammar_json = excluded.schedule_grammar_json,
                lifecycle_status = excluded.lifecycle_status,
                started_date = excluded.started_date,
                ended_date = excluded.ended_date,
                washout_window_hours = excluded.washout_window_hours,
                lab_interference_tags = excluded.lab_interference_tags,
                updated_at_utc = excluded.updated_at_utc;
            """;
        cmd.Parameters.AddWithValue("$plan_id", canonicalRegimenId);
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        cmd.Parameters.AddWithValue("$concept", conceptKey);
        cmd.Parameters.AddWithValue("$disp", request.RawDisplayName.Trim());
        cmd.Parameters.AddWithValue("$generic", request.CanonicalNameEn.Trim());
        cmd.Parameters.AddWithValue("$dose_amt", request.SingleDoseAmount?.ToString(CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$dose_u", SqliteValueCodec.FormatNullableString(request.DoseUnit?.Value));
        cmd.Parameters.AddWithValue("$sched", schedJson);
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$start_d", startedDate);
        cmd.Parameters.AddWithValue("$end_d", SqliteValueCodec.FormatNullableString(endedDate));
        cmd.Parameters.AddWithValue("$washout", SqliteValueCodec.FormatDecimalAsReal(request.WashoutWindowHours));
        cmd.Parameters.AddWithValue("$tags", tagsJson);
        cmd.Parameters.AddWithValue("$now", nowIso);
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await IncrementVaultMutationSeqAsync(connection, tx, ct).ConfigureAwait(false);
    }

    private async Task<string> AppendSingleSeriesObservationInternalAsync(
        SqliteConnection connection,
        SqliteTransaction tx,
        WriteSeriesObservationRequest req,
        CancellationToken ct)
    {
        string obsId = VaultKeyManager.ValidateAndFormatUuidV7(req.ObservationId, nameof(req));
        (string rootId, int revSeq, string? supersedesId) = await ResolveRevisionChainAsync(connection, tx, obsId, req.SupersedesObservationId, ct)
            .ConfigureAwait(false);

        StandardizedReadingResult std = req.Standardized;
        string nowIso = SqliteValueCodec.FormatUtc(_timeProvider.GetUtcNow());
        string obsUtc = SqliteValueCodec.FormatUtc(req.ObservedAtUtc);
        string localDate = SqliteValueCodec.FormatDateOnly(req.LocalDate);
        string fp = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{std.NameKey}|{std.ValueDecimalText ?? req.Standardized.NameText}|{obsUtc}|{req.SourceRowIndex}")));

        await InsertV3ObservationSqlAsync(connection, tx, obsId, rootId, revSeq, supersedesId, obsUtc, localDate, fp, nowIso, req).ConfigureAwait(false);
        await InsertV3CodingSqlAsync(connection, tx, obsId, std, nowIso).ConfigureAwait(false);
        return obsId;
    }

    private async Task<(string RootId, int RevisionSeq, string? SupersedesId)> ResolveRevisionChainAsync(
        SqliteConnection connection,
        SqliteTransaction tx,
        string newObsId,
        Guid? supersedesGuid,
        CancellationToken ct)
    {
        if (supersedesGuid is not Guid sup)
        {
            return (newObsId, 1, null);
        }

        string supId = VaultKeyManager.ValidateAndFormatUuidV7(sup, nameof(supersedesGuid));
        using SqliteCommand loadPrior = connection.CreateCommand();
        loadPrior.Transaction = tx;
        loadPrior.CommandText = "SELECT lineage_root_id, revision_seq FROM observations WHERE patient_id = $patient_id AND observation_id = $obs_id AND record_status = 'final';";
        loadPrior.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        loadPrior.Parameters.AddWithValue("$obs_id", supId);

        SqliteDataReader reader = await loadPrior.ExecuteReaderAsync(ct).ConfigureAwait(false);
        string rootId;
        int nextSeq;
        await using (reader.ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Active observation '{supId}' not found for patient amendment.");
            }

            rootId = reader.GetString(0);
            nextSeq = reader.GetInt32(1) + 1;
        }

        using SqliteCommand demote = connection.CreateCommand();
        demote.Transaction = tx;
        demote.CommandText = "UPDATE observations SET record_status = 'superseded' WHERE patient_id = $patient_id AND observation_id = $obs_id;";
        demote.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        demote.Parameters.AddWithValue("$obs_id", supId);
        _ = await demote.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return (rootId, nextSeq, supId);
    }

    private async Task InsertV3ObservationSqlAsync(
        SqliteConnection connection,
        SqliteTransaction tx,
        string obsId,
        string rootId,
        int revSeq,
        string? supersedesId,
        string obsUtc,
        string localDate,
        string fp,
        string nowIso,
        WriteSeriesObservationRequest req)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = InsertV3ObservationSql;
        BindV3ObservationParameters(cmd, obsId, rootId, revSeq, supersedesId, obsUtc, localDate, fp, nowIso, req);
        _ = await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private const string InsertV3ObservationSql = """
        INSERT INTO observations (
            observation_id, patient_id, lineage_root_id, revision_seq, supersedes_observation_id,
            extraction_id, source_document_id, source_page_number, source_row_index,
            kind, modality, panel_heading_text, observed_at_utc, observed_end_utc,
            local_date, timezone_id, grain, name_text, value_text, unit_text,
            ref_range_text, printed_flag_text, method_text, specimen_text, source_facility_text,
            name_key, value_kind, comparator, value_decimal_text, value_num,
            unit_ucum, canonical_value_text, canonical_value_num, canonical_unit_ucum,
            canonical_ref_low_num, canonical_ref_high_num, computed_flag,
            assertion_polarity, source_priority_class, fingerprint_sha256, record_status, created_at_utc
        ) VALUES (
            $obs_id, $patient_id, $root_id, $rev_seq, $sup_id,
            $ext_id, $doc_id, $page_no, $row_ix,
            $kind, $modality, $panel, $obs_utc, $obs_utc,
            $local_d, 'UTC', 'instant', $name_txt, $val_txt, $unit_txt,
            $ref_txt, $flag_txt, '', $spec_txt, '',
            $name_k, $val_k, $cmp, $val_dec, $val_num,
            $u_ucum, $c_dec, $c_num, $c_ucum,
            $c_lo, $c_hi, $c_flag,
            $pol, 'lab_verified', $fp, 'final', $now
        );
        """;

    private void BindV3ObservationParameters(
        SqliteCommand cmd,
        string obsId,
        string rootId,
        int revSeq,
        string? supersedesId,
        string obsUtc,
        string localDate,
        string fp,
        string nowIso,
        WriteSeriesObservationRequest req)
    {
        StandardizedReadingResult std = req.Standardized;
        string valKind = MapValueKindWire(std.ValueKind);
        string kindWire = MapObservationKindWire(req.Kind);
        cmd.Parameters.AddWithValue("$obs_id", obsId);
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        cmd.Parameters.AddWithValue("$root_id", rootId);
        cmd.Parameters.AddWithValue("$rev_seq", revSeq);
        cmd.Parameters.AddWithValue("$sup_id", SqliteValueCodec.FormatNullableString(supersedesId));
        cmd.Parameters.AddWithValue("$ext_id", SqliteValueCodec.FormatNullableGuid(req.ExtractionId));
        cmd.Parameters.AddWithValue("$doc_id", SqliteValueCodec.FormatNullableGuid(req.SourceDocumentId));
        cmd.Parameters.AddWithValue("$page_no", SqliteValueCodec.FormatNullableObject(req.SourcePageNumber));
        cmd.Parameters.AddWithValue("$row_ix", req.SourceRowIndex);
        cmd.Parameters.AddWithValue("$kind", kindWire);
        cmd.Parameters.AddWithValue("$modality", req.Modality);
        cmd.Parameters.AddWithValue("$panel", req.PanelHeadingText);
        cmd.Parameters.AddWithValue("$obs_utc", obsUtc);
        cmd.Parameters.AddWithValue("$local_d", localDate);
        cmd.Parameters.AddWithValue("$name_txt", std.NameText);
        cmd.Parameters.AddWithValue("$val_txt", std.ValueDecimalText ?? std.NameText);
        cmd.Parameters.AddWithValue("$unit_txt", std.UnitText);
        cmd.Parameters.AddWithValue("$ref_txt", req.RefRangeText);
        cmd.Parameters.AddWithValue("$flag_txt", req.PrintedFlagText);
        cmd.Parameters.AddWithValue("$spec_txt", req.SpecimenText);
        cmd.Parameters.AddWithValue("$name_k", std.NameKey);
        cmd.Parameters.AddWithValue("$val_k", valKind);
        cmd.Parameters.AddWithValue("$cmp", std.Comparator);
        cmd.Parameters.AddWithValue("$val_dec", SqliteValueCodec.FormatNullableString(std.ValueDecimalText));
        cmd.Parameters.AddWithValue("$val_num", SqliteValueCodec.FormatNullableDecimalAsReal(std.NumericValue));
        cmd.Parameters.AddWithValue("$u_ucum", std.NormalizedUcumUnit);
        cmd.Parameters.AddWithValue("$c_dec", std.CanonicalValue?.ToString(CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$c_num", SqliteValueCodec.FormatNullableDecimalAsReal(std.NumericValue.HasValue ? std.CanonicalValue : null));
        cmd.Parameters.AddWithValue("$c_ucum", std.CanonicalUnitUcum);
        cmd.Parameters.AddWithValue("$c_lo", SqliteValueCodec.FormatNullableDecimalAsReal(std.CanonicalRefLow));
        cmd.Parameters.AddWithValue("$c_hi", SqliteValueCodec.FormatNullableDecimalAsReal(std.CanonicalRefHigh));
        cmd.Parameters.AddWithValue("$c_flag", std.ComputedFlag);
        cmd.Parameters.AddWithValue("$pol", req.AssertionPolarity);
        cmd.Parameters.AddWithValue("$fp", fp);
        cmd.Parameters.AddWithValue("$now", nowIso);
    }

    private static string MapValueKindWire(ObservationValueKind kind) =>
        kind switch
        {
            ObservationValueKind.Quantity => "quantity",
            ObservationValueKind.Ordinal => "ordinal",
            ObservationValueKind.Nominal => "nominal",
            ObservationValueKind.Narrative => "narrative",
            _ => "absent",
        };

    private static string MapObservationKindWire(ObservationKind kind) =>
        kind switch
        {
            ObservationKind.Symptom => "symptom",
            ObservationKind.Condition => "condition",
            ObservationKind.ClinicalFinding => "clinical_finding",
            ObservationKind.Note => "note",
            _ => "measurement",
        };

    private async Task InsertV3CodingSqlAsync(
        SqliteConnection connection,
        SqliteTransaction tx,
        string obsId,
        StandardizedReadingResult std,
        string nowIso)
    {
        string outcome = std.Outcome switch
        {
            CodingOutcome.Coded => "coded",
            CodingOutcome.Refused => "refused",
            _ => "needs_input",
        };
        string reasonKind = string.Empty;
        if (!string.Equals(outcome, "coded", StringComparison.Ordinal))
        {
            reasonKind = string.IsNullOrEmpty(std.ReasonKind) ? "engine:no-match" : std.ReasonKind;
        }

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO observation_codings (
                observation_id, patient_id, coding_outcome, code_system, code_value,
                display_name_en, series_id, method_equivalence_key, reason_kind, reason_detail,
                bundle_version, decided_by_rule, updated_at_utc
            ) VALUES (
                $obs_id, $patient_id, $outcome, $sys, $code,
                $disp, $series_id, $method_key, $r_kind, $r_detail,
                $bundle, $rule, $now
            );
            """;
        cmd.Parameters.AddWithValue("$obs_id", obsId);
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$sys", std.CodeSystem);
        cmd.Parameters.AddWithValue("$code", std.CodeValue);
        cmd.Parameters.AddWithValue("$disp", std.DisplayNameEn);
        cmd.Parameters.AddWithValue("$series_id", std.SeriesId);
        cmd.Parameters.AddWithValue("$method_key", std.MethodEquivalenceKey);
        cmd.Parameters.AddWithValue("$r_kind", reasonKind);
        cmd.Parameters.AddWithValue("$r_detail", std.ReasonDetail);
        cmd.Parameters.AddWithValue("$bundle", std.BundleVersion);
        cmd.Parameters.AddWithValue("$rule", std.DecidedByRule);
        cmd.Parameters.AddWithValue("$now", nowIso);
        _ = await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private async Task VerifySourceRidOwnershipAsync(
        SqliteConnection connection,
        SqliteTransaction tx,
        string sourceRid,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        string idPart;
        if (sourceRid.StartsWith("obs:", StringComparison.Ordinal))
        {
            cmd.CommandText = "SELECT 1 FROM observations WHERE patient_id = $patient_id AND observation_id = $id;";
            idPart = sourceRid[4..];
        }
        else if (sourceRid.StartsWith("med:", StringComparison.Ordinal))
        {
            cmd.CommandText = "SELECT 1 FROM medication_plans WHERE patient_id = $patient_id AND plan_id = $id;";
            idPart = sourceRid[4..];
        }
        else if (sourceRid.StartsWith("doc:", StringComparison.Ordinal))
        {
            cmd.CommandText = "SELECT 1 FROM clinical_documents WHERE patient_id = $patient_id AND document_id = $id;";
            string docPart = sourceRid[4..];
            int hash = docPart.IndexOf('#', StringComparison.Ordinal);
            idPart = hash > 0 ? docPart[..hash] : docPart;
        }
        else
        {
            throw new ArgumentException($"Unsupported source_rid prefix '{sourceRid}'.", nameof(sourceRid));
        }

        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        cmd.Parameters.AddWithValue("$id", idPart);
        if (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
        {
            throw new InvalidOperationException($"Source citation handle '{sourceRid}' does not belong to the bound patient.");
        }
    }

    private async Task InsertTimelineEventInternalAsync(
        SqliteConnection connection,
        SqliteTransaction tx,
        TimelineEventRecord ev,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO clinical_timeline_events (
                event_id, patient_id, event_date, event_kind, series_or_concept_key,
                polarity, headline_scrubbed, structured_payload_json, source_rid, created_at_utc
            ) VALUES (
                $id, $patient_id, $date, $kind, $key, $pol, $headline, $payload, $rid, $created
            );
            """;
        cmd.Parameters.AddWithValue("$id", VaultKeyManager.ValidateAndFormatUuidV7(ev.EventId, nameof(ev)));
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        cmd.Parameters.AddWithValue("$date", SqliteValueCodec.FormatDateOnly(ev.EventDate));
        cmd.Parameters.AddWithValue("$kind", ev.EventKind);
        cmd.Parameters.AddWithValue("$key", ev.SeriesOrConceptKey);
        cmd.Parameters.AddWithValue("$pol", ev.Polarity);
        cmd.Parameters.AddWithValue("$headline", ev.HeadlineScrubbed);
        cmd.Parameters.AddWithValue("$payload", ev.StructuredPayloadJson);
        cmd.Parameters.AddWithValue("$rid", ev.SourceRid);
        cmd.Parameters.AddWithValue("$created", SqliteValueCodec.FormatUtc(ev.CreatedAtUtc));
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private Task IncrementVaultMutationSeqAsync(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct) =>
        SqliteMedicalVaultRepository.AdvancePatientRevisionAsync(connection, tx, _canonicalPatientId, ct);

    private async Task<long> ReadCurrentMutationSeqAsync(SqliteConnection connection, SqliteTransaction? tx, CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT vault_mutation_seq FROM patients WHERE patient_id = $patient_id;";
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        object? val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return val is long s ? s : 1L;
    }

    private async Task<int> ReadNextSnapshotVersionAsync(SqliteConnection connection, SqliteTransaction tx, CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COALESCE(MAX(version_number), 0) + 1 FROM patient_clinical_state_snapshots WHERE patient_id = $patient_id;";
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        object? val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return val is long v ? (int)v : 1;
    }

    private async Task<IReadOnlyList<ActiveSeriesObservationRecord>> ReloadActiveObservationsByIdAsync(
        SqliteConnection connection,
        List<string> ids,
        CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        HashSet<string> set = new(ids, StringComparer.OrdinalIgnoreCase);
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT observation_id, patient_id, lineage_root_id, revision_seq,
                   source_document_id, source_page_number, kind, modality, panel_heading_text,
                   observed_at_utc, local_date, name_text, value_text, unit_text,
                   ref_range_text, printed_flag_text, specimen_text, name_key,
                   value_kind, comparator, value_decimal_text, unit_ucum,
                   canonical_value_text, canonical_unit_ucum,
                   canonical_ref_low_num, canonical_ref_high_num, computed_flag, assertion_polarity,
                   coding_outcome, code_system, code_value, display_name_en,
                   series_id, method_equivalence_key, bundle_version
            FROM v_active_observations
            WHERE patient_id = $patient_id;
            """;
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

        List<ActiveSeriesObservationRecord> list = [];
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (set.Contains(reader.GetString(0)))
                {
                    list.Add(MapActiveObservation(reader));
                }
            }
        }

        return list;
    }

    private static bool MatchesMedicationWindow(MedicationPlanRecord plan, DateOnly? start, DateOnly? end, bool activeOnly)
    {
        if (end.HasValue && plan.StartedDate > end.Value)
        {
            return false;
        }

        if (start.HasValue && plan.EndedDate.HasValue && plan.EndedDate.Value < start.Value)
        {
            return false;
        }

        return !activeOnly || string.Equals(plan.LifecycleStatus, "active", StringComparison.Ordinal);
    }

    private static ActiveSeriesObservationRecord MapActiveObservation(SqliteDataReader r) =>
        new(
            ObservationId: Guid.ParseExact(r.GetString(0), "D"),
            PatientId: Guid.ParseExact(r.GetString(1), "D"),
            LineageRootId: Guid.ParseExact(r.GetString(2), "D"),
            RevisionSeq: r.GetInt32(3),
            SourceDocumentId: SqliteValueCodec.ReadNullableGuid(r, 4),
            SourcePageNumber: SqliteValueCodec.ReadNullableInt32(r, 5),
            Kind: r.GetString(6) switch
            {
                "symptom" => ObservationKind.Symptom,
                "condition" => ObservationKind.Condition,
                "clinical_finding" => ObservationKind.ClinicalFinding,
                "note" => ObservationKind.Note,
                _ => ObservationKind.Measurement,
            },
            Modality: r.GetString(7),
            PanelHeadingText: r.GetString(8),
            ObservedAtUtc: SqliteValueCodec.ParseUtc(r.GetString(9)),
            LocalDate: SqliteValueCodec.ParseDateOnly(r.GetString(10)),
            NameText: r.GetString(11),
            ValueText: r.GetString(12),
            UnitText: r.GetString(13),
            RefRangeText: r.GetString(14),
            PrintedFlagText: r.GetString(15),
            SpecimenText: r.GetString(16),
            NameKey: r.GetString(17),
            ValueKind: r.GetString(18) switch
            {
                "quantity" => ObservationValueKind.Quantity,
                "ordinal" => ObservationValueKind.Ordinal,
                "nominal" => ObservationValueKind.Nominal,
                "narrative" => ObservationValueKind.Narrative,
                _ => ObservationValueKind.Absent,
            },
            Comparator: r.GetString(19),
            NumericValue: r.IsDBNull(20) ? null : decimal.Parse(r.GetString(20), CultureInfo.InvariantCulture),
            UnitUcum: r.GetString(21),
            CanonicalValue: r.IsDBNull(22) ? null : decimal.Parse(r.GetString(22), CultureInfo.InvariantCulture),
            CanonicalUnitUcum: r.GetString(23),
            CanonicalRefLow: SqliteValueCodec.ReadNullableDecimalFromReal(r, 24),
            CanonicalRefHigh: SqliteValueCodec.ReadNullableDecimalFromReal(r, 25),
            ComputedFlag: r.GetString(26),
            AssertionPolarity: r.GetString(27),
            CodingOutcome: r.GetString(28) switch
            {
                "coded" => CodingOutcome.Coded,
                "refused" => CodingOutcome.Refused,
                _ => CodingOutcome.NeedsInput,
            },
            CodeSystem: r.GetString(29),
            CodeValue: r.GetString(30),
            DisplayNameEn: r.GetString(31),
            SeriesId: r.GetString(32),
            MethodEquivalenceKey: r.GetString(33),
            BundleVersion: r.GetString(34));

    private static MedicationPlanRecord MapMedicationPlan(SqliteDataReader r, DateTimeOffset nowUtc)
    {
        MedicationPeriod? period = SqliteValueCodec.ReadNullableUtc(r, 15) is { } from
            ? new MedicationPeriod(from, SqliteValueCodec.ReadNullableUtc(r, 16), SqliteValueCodec.ReadNullableUtc(r, 17))
            : null;
        return new MedicationPlanRecord(
            PlanId: Guid.ParseExact(r.GetString(0), "D"),
            PatientId: Guid.ParseExact(r.GetString(1), "D"),
            ConceptKey: r.GetString(2),
            DisplayName: r.GetString(3),
            CanonicalGenericEn: SqliteValueCodec.ReadNullableString(r, 4),
            DoseAmountText: SqliteValueCodec.ReadNullableString(r, 5),
            DoseUnitUcum: SqliteValueCodec.ReadNullableString(r, 6),
            ScheduleGrammarJson: r.GetString(7),
            LifecycleStatus: period?.At(nowUtc).Status ?? r.GetString(8),
            StartedDate: SqliteValueCodec.ParseDateOnly(r.GetString(9)),
            EndedDate: SqliteValueCodec.ReadNullableDateOnly(r, 10),
            StopReason: SqliteValueCodec.ReadNullableString(r, 11),
            WashoutWindowHours: SqliteValueCodec.ReadDecimalFromReal(r, 12),
            LabInterferenceTags: SqliteValueCodec.DeserializeStringList(r.GetString(13)),
            SourceDocumentId: SqliteValueCodec.ReadNullableGuid(r, 14))
        { Period = period };
    }

    private static TimelineEventRecord MapTimelineEvent(SqliteDataReader r) =>
        new(
            EventId: Guid.ParseExact(r.GetString(0), "D"),
            PatientId: Guid.ParseExact(r.GetString(1), "D"),
            EventDate: SqliteValueCodec.ParseDateOnly(r.GetString(2)),
            EventKind: r.GetString(3),
            SeriesOrConceptKey: r.GetString(4),
            Polarity: r.GetString(5),
            HeadlineScrubbed: r.GetString(6),
            StructuredPayloadJson: r.GetString(7),
            SourceRid: r.GetString(8),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(r.GetString(9)));
}
