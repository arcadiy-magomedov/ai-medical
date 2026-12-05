using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Repositories;

/// <summary>
/// Closure-bound SQLCipher implementation of <see cref="IPatientClinicalScope"/> pinned strictly to a single
/// verified <c>(UserId, PatientId)</c> pair in <c>{DataRoot}/users/{userId}/medical.db</c> (ADR-003 &amp; ADR-007).
/// </summary>
public sealed partial class SqlitePatientClinicalScope : IPatientClinicalScope
{
    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;
    private readonly string _canonicalPatientId;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqlitePatientClinicalScope"/> class pinned to <paramref name="executionScope"/>.
    /// </summary>
    /// <param name="executionScope">Verified clinical tenant and patient scope.</param>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="timeProvider">Optional deterministic clock source (defaults to <see cref="TimeProvider.System"/>).</param>
    public SqlitePatientClinicalScope(
        PatientExecutionScope executionScope,
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(executionScope);
        ArgumentNullException.ThrowIfNull(connectionFactory);

        _ = VaultKeyManager.ValidateAndFormatUuidV7(executionScope.UserId, nameof(executionScope));
        _canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(executionScope.PatientId, nameof(executionScope));

        ExecutionScope = executionScope;
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public PatientExecutionScope ExecutionScope { get; }

    /// <inheritdoc />
    public async Task<PatientProfile> GetPatientProfileAsync(CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            PatientProfile? profile = await SqliteMedicalVaultRepository.ReadPatientByIdInternalAsync(
                connection,
                _canonicalPatientId,
                ct).ConfigureAwait(false);
            return profile ?? throw new InvalidOperationException($"Bound patient '{_canonicalPatientId}' was not found in medical.db.");
        }
    }

    /// <inheritdoc />
    public Task<PatientProfile> UpdatePatientDemographicsAsync(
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

    /// <inheritdoc />
    public async Task<PatientProfile> UpdatePatientDemographicsAsync(
        DateOnly? dateOfBirth,
        bool confirmDateOfBirth,
        SexAtBirth? sexAtBirth,
        IReadOnlyList<string>? knownAllergies,
        IReadOnlyList<string>? chronicConditions,
        CancellationToken ct = default)
    {
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await SqliteMedicalVaultRepository.UpdatePatientDemographicsInternalAsync(
                connection,
                _canonicalPatientId,
                new SqliteMedicalVaultRepository.PatientDemographicsPatch(
                    DateOfBirth: dateOfBirth,
                    ConfirmDateOfBirth: confirmDateOfBirth,
                    SexAtBirth: sexAtBirth,
                    KnownAllergies: knownAllergies,
                    ChronicConditions: chronicConditions,
                    VerifiedNameAlias: null,
                    UpdatedAtUtc: _timeProvider.GetUtcNow()),
                ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LabObservationRecord>> GetLabObservationsAsync(
        LoincCode? loincFilter,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        int maxResults,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxResults, 0);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT observation_id, patient_id, document_id, specimen_collected_at_utc,
                       loinc_code, loinc_mapping_status, canonical_analyte_name_en, raw_analyte_name,
                       specimen_matrix, fasting_status, assay_methodology, value_comparator,
                       numeric_value_raw, raw_unit, numeric_value_canonical, canonical_ucum_unit,
                       qualitative_value, lab_ref_range_low, lab_ref_range_high, lab_ref_range_raw_text,
                       lab_printed_abnormal_flag, evaluated_abnormal_flag,
                       effective_ref_range_low, effective_ref_range_high, ref_range_source,
                       age_days_at_observation, clinical_mode_at_obs, extraction_confidence, created_at_utc
                FROM lab_observations
                WHERE patient_id = $patient_id
                  AND ($loinc IS NULL OR loinc_code = $loinc)
                  AND ($from_utc IS NULL OR specimen_collected_at_utc >= $from_utc)
                  AND ($to_utc IS NULL OR specimen_collected_at_utc <= $to_utc)
                ORDER BY specimen_collected_at_utc ASC, observation_id ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            cmd.Parameters.AddWithValue("$loinc", SqliteValueCodec.FormatNullableString(loincFilter?.Value));
            cmd.Parameters.AddWithValue("$from_utc", SqliteValueCodec.FormatNullableUtc(fromUtc));
            cmd.Parameters.AddWithValue("$to_utc", SqliteValueCodec.FormatNullableUtc(toUtc));
            cmd.Parameters.AddWithValue("$limit", maxResults);

            List<LabObservationRecord> observations = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    observations.Add(MapLabObservation(reader));
                }
            }

            return observations;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AnthropometricEntry>> GetAnthropometricsAsync(
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        int maxResults,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxResults, 0);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT measurement_id, patient_id, measured_at_utc, weight_kg, height_cm,
                       height_method, bmi_kg_m2, head_circumference_cm, waist_cm,
                       systolic_bp_mmhg, diastolic_bp_mmhg, heart_rate_bpm,
                       source_kind, source_document_id, notes, recorded_at_utc
                FROM anthropometrics_timeseries
                WHERE patient_id = $patient_id
                  AND ($from_utc IS NULL OR measured_at_utc >= $from_utc)
                  AND ($to_utc IS NULL OR measured_at_utc <= $to_utc)
                ORDER BY measured_at_utc ASC, measurement_id ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            cmd.Parameters.AddWithValue("$from_utc", SqliteValueCodec.FormatNullableUtc(fromUtc));
            cmd.Parameters.AddWithValue("$to_utc", SqliteValueCodec.FormatNullableUtc(toUtc));
            cmd.Parameters.AddWithValue("$limit", maxResults);

            List<AnthropometricEntry> entries = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    entries.Add(MapAnthropometric(reader));
                }
            }

            return entries;
        }
    }

    /// <inheritdoc />
    public async Task<AnthropometricEntry> RecordAnthropometricEntryAsync(
        RecordAnthropometricRequestDto request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        Guid measurementId = UuidV7.NewUuidV7(request.RecordedAtUtc);
        decimal? computedBmi = ComputeOptionalBmi(request.WeightKg, request.HeightCm);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO anthropometrics_timeseries (
                    measurement_id, patient_id, measured_at_utc, weight_kg, height_cm,
                    height_method, bmi_kg_m2, head_circumference_cm, waist_cm,
                    systolic_bp_mmhg, diastolic_bp_mmhg, heart_rate_bpm,
                    source_kind, source_document_id, notes, recorded_at_utc
                ) VALUES (
                    $measurement_id, $patient_id, $measured_at, $weight_kg, $height_cm,
                    $height_method, $bmi, $head_cm, $waist_cm,
                    $sys_bp, $dia_bp, $hr_bpm,
                    'user_reported', NULL, $notes, $recorded_at
                );
                """;
            BindAnthropometricInsertParameters(cmd, measurementId, computedBmi, request);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            return new AnthropometricEntry(
                MeasurementId: measurementId,
                PatientId: ExecutionScope.PatientId,
                MeasuredAtUtc: request.MeasuredAtUtc,
                WeightKg: request.WeightKg,
                HeightCm: request.HeightCm,
                HeightMethod: request.HeightMethod,
                BmiKgPerM2: computedBmi,
                HeadCircumferenceCm: request.HeadCircumferenceCm,
                WaistCm: request.WaistCm,
                SystolicBpMmHg: request.SystolicBpMmHg,
                DiastolicBpMmHg: request.DiastolicBpMmHg,
                HeartRateBpm: request.HeartRateBpm,
                SourceKind: AnthropometricSourceKind.UserReported,
                SourceDocumentId: null,
                Notes: request.Notes,
                RecordedAtUtc: request.RecordedAtUtc);
        }
    }

    private static decimal? ComputeOptionalBmi(decimal? weightKg, decimal? heightCm)
    {
        if (weightKg is decimal w && heightCm is decimal h && h > 0m)
        {
            decimal hm = h / 100m;
            return Math.Round(w / (hm * hm), 2, MidpointRounding.AwayFromZero);
        }

        return null;
    }

    private void BindAnthropometricInsertParameters(
        SqliteCommand cmd,
        Guid measurementId,
        decimal? computedBmi,
        RecordAnthropometricRequestDto request)
    {
        cmd.Parameters.AddWithValue("$measurement_id", UuidV7.FormatCanonical(measurementId));
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        cmd.Parameters.AddWithValue("$measured_at", SqliteValueCodec.FormatUtc(request.MeasuredAtUtc));
        cmd.Parameters.AddWithValue("$weight_kg", SqliteValueCodec.FormatNullableDecimalAsReal(request.WeightKg));
        cmd.Parameters.AddWithValue("$height_cm", SqliteValueCodec.FormatNullableDecimalAsReal(request.HeightCm));
        cmd.Parameters.AddWithValue("$height_method", request.HeightMethod.HasValue ? SqliteValueCodec.ToWireEnum(request.HeightMethod.Value) : DBNull.Value);
        cmd.Parameters.AddWithValue("$bmi", SqliteValueCodec.FormatNullableDecimalAsReal(computedBmi));
        cmd.Parameters.AddWithValue("$head_cm", SqliteValueCodec.FormatNullableDecimalAsReal(request.HeadCircumferenceCm));
        cmd.Parameters.AddWithValue("$waist_cm", SqliteValueCodec.FormatNullableDecimalAsReal(request.WaistCm));
        cmd.Parameters.AddWithValue("$sys_bp", SqliteValueCodec.FormatNullableObject(request.SystolicBpMmHg));
        cmd.Parameters.AddWithValue("$dia_bp", SqliteValueCodec.FormatNullableObject(request.DiastolicBpMmHg));
        cmd.Parameters.AddWithValue("$hr_bpm", SqliteValueCodec.FormatNullableObject(request.HeartRateBpm));
        cmd.Parameters.AddWithValue("$notes", SqliteValueCodec.FormatNullableString(request.Notes));
        cmd.Parameters.AddWithValue("$recorded_at", SqliteValueCodec.FormatUtc(request.RecordedAtUtc));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MedicationRegimenRecord>> GetMedicationsAsync(
        bool activeOrInWashoutOnly,
        DateTimeOffset asOfUtc,
        CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT regimen_id, patient_id, item_category, rxnorm_rxcui, unii_or_atc_code,
                       canonical_name_en, raw_display_name, single_dose_amount, dose_ucum_unit,
                       concentration_mg_per_ml, administration_route, schedule_code,
                       doses_per_day_typical, schedule_notes_raw, active_from_utc, active_until_utc,
                       last_dose_at_utc, washout_half_life_hours, washout_window_hours,
                       washout_until_utc, lab_interference_tags_json, source_document_id,
                       created_at_utc, updated_at_utc
                FROM medications_and_supplements
                WHERE patient_id = $patient_id
                ORDER BY active_from_utc DESC, regimen_id ASC;
                """;
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

            List<MedicationRegimenRecord> regimens = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    MedicationRegimenRecord record = MapMedication(reader);
                    if (!activeOrInWashoutOnly || record.IsActiveOrInWashoutAt(asOfUtc))
                    {
                        regimens.Add(record);
                    }
                }
            }

            return regimens;
        }
    }

    /// <inheritdoc />
    public async Task<MedicationRegimenRecord> UpsertMedicationRegimenAsync(
        UpsertMedicationRegimenRequestDto request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateMedicationUpsertRequest(request);

        Guid regimenId = request.RegimenId ?? UuidV7.NewUuidV7(request.RequestedAtUtc);
        string canonicalRegimenId = VaultKeyManager.ValidateAndFormatUuidV7(regimenId, nameof(request));
        DateTimeOffset? washoutUntilUtc = ComputeWashoutUntilUtc(request);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                await EnsureRegimenOwnedOrAbsentAsync(connection, sqliteTx, canonicalRegimenId, ct).ConfigureAwait(false);
                await ExecuteMedicationUpsertSqlAsync(connection, sqliteTx, canonicalRegimenId, washoutUntilUtc, request, ct).ConfigureAwait(false);
                await MirrorMedicationPlanToV3InternalAsync(connection, sqliteTx, canonicalRegimenId, request, ct).ConfigureAwait(false);
                MedicationRegimenRecord persisted = await ReloadMedicationRegimenAsync(connection, sqliteTx, canonicalRegimenId, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return persisted;
            }
        }
    }

    private static void ValidateMedicationUpsertRequest(UpsertMedicationRegimenRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.CanonicalNameEn)
            || string.IsNullOrWhiteSpace(request.RawDisplayName)
            || string.IsNullOrWhiteSpace(request.ScheduleCode))
        {
            throw new ArgumentException("CanonicalNameEn, RawDisplayName, and ScheduleCode must not be blank.", nameof(request));
        }

        if (request.WashoutWindowHours < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "WashoutWindowHours must be non-negative.");
        }
    }

    private static DateTimeOffset? ComputeWashoutUntilUtc(UpsertMedicationRegimenRequestDto request)
    {
        if (request.ActiveUntilUtc is not DateTimeOffset stoppedAt)
        {
            return null;
        }

        DateTimeOffset anchor = request.LastDoseAtUtc is DateTimeOffset lastDose && lastDose > stoppedAt
            ? lastDose
            : stoppedAt;
        return anchor.AddHours(Convert.ToDouble(request.WashoutWindowHours, System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task EnsureRegimenOwnedOrAbsentAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalRegimenId,
        CancellationToken ct)
    {
        using SqliteCommand checkOwner = connection.CreateCommand();
        checkOwner.Transaction = transaction;
        checkOwner.CommandText = "SELECT patient_id FROM medications_and_supplements WHERE regimen_id = $regimen_id;";
        checkOwner.Parameters.AddWithValue("$regimen_id", canonicalRegimenId);
        object? existingOwner = await checkOwner.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (existingOwner is string ownerId && !string.Equals(ownerId, _canonicalPatientId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Cannot update a medication regimen belonging to a different patient.");
        }
    }

    private async Task ExecuteMedicationUpsertSqlAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalRegimenId,
        DateTimeOffset? washoutUntilUtc,
        UpsertMedicationRegimenRequestDto request,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO medications_and_supplements (
                regimen_id, patient_id, item_category, rxnorm_rxcui, unii_or_atc_code,
                canonical_name_en, raw_display_name, single_dose_amount, dose_ucum_unit,
                concentration_mg_per_ml, administration_route, schedule_code,
                doses_per_day_typical, schedule_notes_raw, active_from_utc, active_until_utc,
                last_dose_at_utc, washout_half_life_hours, washout_window_hours,
                washout_until_utc, lab_interference_tags_json, source_document_id,
                created_at_utc, updated_at_utc
            ) VALUES (
                $regimen_id, $patient_id, $category, $rxcui, $unii_atc,
                $canonical_name, $raw_name, $dose_amount, $dose_unit,
                $conc_mg_ml, $route, $schedule_code,
                $doses_per_day, $schedule_notes, $active_from, $active_until,
                $last_dose, $half_life, $washout_hours,
                $washout_until, $tags_json, NULL,
                $now, $now
            )
            ON CONFLICT(regimen_id) DO UPDATE SET
                item_category = excluded.item_category,
                rxnorm_rxcui = excluded.rxnorm_rxcui,
                unii_or_atc_code = excluded.unii_or_atc_code,
                canonical_name_en = excluded.canonical_name_en,
                raw_display_name = excluded.raw_display_name,
                single_dose_amount = excluded.single_dose_amount,
                dose_ucum_unit = excluded.dose_ucum_unit,
                concentration_mg_per_ml = excluded.concentration_mg_per_ml,
                administration_route = excluded.administration_route,
                schedule_code = excluded.schedule_code,
                doses_per_day_typical = excluded.doses_per_day_typical,
                schedule_notes_raw = excluded.schedule_notes_raw,
                active_from_utc = excluded.active_from_utc,
                active_until_utc = excluded.active_until_utc,
                last_dose_at_utc = excluded.last_dose_at_utc,
                washout_half_life_hours = excluded.washout_half_life_hours,
                washout_window_hours = excluded.washout_window_hours,
                washout_until_utc = excluded.washout_until_utc,
                lab_interference_tags_json = excluded.lab_interference_tags_json,
                updated_at_utc = excluded.updated_at_utc
            WHERE medications_and_supplements.patient_id = $patient_id;
            """;
        BindMedicationUpsertParameters(cmd, canonicalRegimenId, washoutUntilUtc, request);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private void BindMedicationUpsertParameters(
        SqliteCommand cmd,
        string canonicalRegimenId,
        DateTimeOffset? washoutUntilUtc,
        UpsertMedicationRegimenRequestDto request)
    {
        cmd.Parameters.AddWithValue("$regimen_id", canonicalRegimenId);
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        cmd.Parameters.AddWithValue("$category", SqliteValueCodec.ToWireEnum(request.ItemCategory));
        cmd.Parameters.AddWithValue("$rxcui", SqliteValueCodec.FormatNullableString(request.RxCui?.Value));
        cmd.Parameters.AddWithValue("$unii_atc", SqliteValueCodec.FormatNullableString(request.UniiOrAtcCode));
        cmd.Parameters.AddWithValue("$canonical_name", request.CanonicalNameEn.Trim());
        cmd.Parameters.AddWithValue("$raw_name", request.RawDisplayName.Trim());
        cmd.Parameters.AddWithValue("$dose_amount", SqliteValueCodec.FormatNullableDecimalAsReal(request.SingleDoseAmount));
        cmd.Parameters.AddWithValue("$dose_unit", SqliteValueCodec.FormatNullableString(request.DoseUnit?.Value));
        cmd.Parameters.AddWithValue("$conc_mg_ml", SqliteValueCodec.FormatNullableDecimalAsReal(request.ConcentrationMgPerMl));
        cmd.Parameters.AddWithValue("$route", SqliteValueCodec.ToWireEnum(request.AdministrationRoute));
        cmd.Parameters.AddWithValue("$schedule_code", request.ScheduleCode.Trim());
        cmd.Parameters.AddWithValue("$doses_per_day", SqliteValueCodec.FormatNullableDecimalAsReal(request.DosesPerDayTypical));
        cmd.Parameters.AddWithValue("$schedule_notes", SqliteValueCodec.FormatNullableString(request.ScheduleNotesRaw));
        cmd.Parameters.AddWithValue("$active_from", SqliteValueCodec.FormatUtc(request.ActiveFromUtc));
        cmd.Parameters.AddWithValue("$active_until", SqliteValueCodec.FormatNullableUtc(request.ActiveUntilUtc));
        cmd.Parameters.AddWithValue("$last_dose", SqliteValueCodec.FormatNullableUtc(request.LastDoseAtUtc));
        cmd.Parameters.AddWithValue("$half_life", SqliteValueCodec.FormatNullableDecimalAsReal(request.WashoutHalfLifeHours));
        cmd.Parameters.AddWithValue("$washout_hours", SqliteValueCodec.FormatDecimalAsReal(request.WashoutWindowHours));
        cmd.Parameters.AddWithValue("$washout_until", SqliteValueCodec.FormatNullableUtc(washoutUntilUtc));
        cmd.Parameters.AddWithValue("$tags_json", SqliteValueCodec.SerializeStringList(request.LabInterferenceTags ?? []));
        cmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(request.RequestedAtUtc));
    }

    private async Task<MedicationRegimenRecord> ReloadMedicationRegimenAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalRegimenId,
        CancellationToken ct)
    {
        using SqliteCommand reloadCmd = connection.CreateCommand();
        reloadCmd.Transaction = transaction;
        reloadCmd.CommandText = """
            SELECT regimen_id, patient_id, item_category, rxnorm_rxcui, unii_or_atc_code,
                   canonical_name_en, raw_display_name, single_dose_amount, dose_ucum_unit,
                   concentration_mg_per_ml, administration_route, schedule_code,
                   doses_per_day_typical, schedule_notes_raw, active_from_utc, active_until_utc,
                   last_dose_at_utc, washout_half_life_hours, washout_window_hours,
                   washout_until_utc, lab_interference_tags_json, source_document_id,
                   created_at_utc, updated_at_utc
            FROM medications_and_supplements
            WHERE regimen_id = $regimen_id AND patient_id = $patient_id;
            """;
        reloadCmd.Parameters.AddWithValue("$regimen_id", canonicalRegimenId);
        reloadCmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

        SqliteDataReader reader = await reloadCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false)
                ? MapMedication(reader)
                : throw new InvalidOperationException("Persisted medication regimen could not be reloaded.");
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SymptomEpisodeRecord>> GetSymptomEpisodesAsync(
        bool ongoingOnly,
        int maxResults,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxResults, 0);

        const string ongoingSql = """
            SELECT episode_id, patient_id, symptom_canonical_en, symptom_raw_text,
                   body_system, severity_1_to_10, onset_at_utc, resolved_at_utc,
                   red_flag_screened, context_tags_json, linked_regimen_id, notes, recorded_at_utc
            FROM symptom_episodes
            WHERE patient_id = $patient_id AND resolved_at_utc IS NULL
            ORDER BY onset_at_utc DESC, episode_id ASC
            LIMIT $limit;
            """;

        const string allEpisodesSql = """
            SELECT episode_id, patient_id, symptom_canonical_en, symptom_raw_text,
                   body_system, severity_1_to_10, onset_at_utc, resolved_at_utc,
                   red_flag_screened, context_tags_json, linked_regimen_id, notes, recorded_at_utc
            FROM symptom_episodes
            WHERE patient_id = $patient_id
            ORDER BY onset_at_utc DESC, episode_id ASC
            LIMIT $limit;
            """;

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            if (ongoingOnly)
            {
                cmd.CommandText = ongoingSql;
            }
            else
            {
                cmd.CommandText = allEpisodesSql;
            }

            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            cmd.Parameters.AddWithValue("$limit", maxResults);

            List<SymptomEpisodeRecord> episodes = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    episodes.Add(MapSymptomEpisode(reader));
                }
            }

            return episodes;
        }
    }

    /// <inheritdoc />
    public async Task<SymptomEpisodeRecord> RecordSymptomEpisodeAsync(
        RecordSymptomEpisodeRequestDto request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SymptomCanonicalEn) || string.IsNullOrWhiteSpace(request.SymptomRawText))
        {
            throw new ArgumentException("SymptomCanonicalEn and SymptomRawText must not be blank.", nameof(request));
        }

        Guid episodeId = UuidV7.NewUuidV7(request.RecordedAtUtc);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO symptom_episodes (
                    episode_id, patient_id, symptom_canonical_en, symptom_raw_text,
                    body_system, severity_1_to_10, onset_at_utc, resolved_at_utc,
                    red_flag_screened, context_tags_json, linked_regimen_id, linked_exposure_id, notes, recorded_at_utc
                ) VALUES (
                    $episode_id, $patient_id, $canonical_en, $raw_text,
                    $body_system, $severity, $onset_utc, $resolved_utc,
                    $red_flag, $tags_json, $linked_regimen, NULL, $notes, $recorded_utc
                );
                """;
            cmd.Parameters.AddWithValue("$episode_id", UuidV7.FormatCanonical(episodeId));
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            cmd.Parameters.AddWithValue("$canonical_en", request.SymptomCanonicalEn.Trim());
            cmd.Parameters.AddWithValue("$raw_text", request.SymptomRawText.Trim());
            cmd.Parameters.AddWithValue("$body_system", SqliteValueCodec.ToWireEnum(request.BodySystem));
            cmd.Parameters.AddWithValue("$severity", SqliteValueCodec.FormatNullableObject(request.SeverityOneToTen));
            cmd.Parameters.AddWithValue("$onset_utc", SqliteValueCodec.FormatUtc(request.OnsetAtUtc));
            cmd.Parameters.AddWithValue("$resolved_utc", SqliteValueCodec.FormatNullableUtc(request.ResolvedAtUtc));
            cmd.Parameters.AddWithValue("$red_flag", request.RedFlagScreened ? 1 : 0);
            cmd.Parameters.AddWithValue("$tags_json", SqliteValueCodec.SerializeStringList(request.ContextTags ?? []));
            cmd.Parameters.AddWithValue("$linked_regimen", SqliteValueCodec.FormatNullableGuid(request.LinkedRegimenId));
            cmd.Parameters.AddWithValue("$notes", SqliteValueCodec.FormatNullableString(request.Notes));
            cmd.Parameters.AddWithValue("$recorded_utc", SqliteValueCodec.FormatUtc(request.RecordedAtUtc));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            return new SymptomEpisodeRecord(
                EpisodeId: episodeId,
                PatientId: ExecutionScope.PatientId,
                SymptomCanonicalEn: request.SymptomCanonicalEn.Trim(),
                SymptomRawText: request.SymptomRawText.Trim(),
                BodySystem: request.BodySystem,
                SeverityOneToTen: request.SeverityOneToTen,
                OnsetAtUtc: request.OnsetAtUtc,
                ResolvedAtUtc: request.ResolvedAtUtc,
                RedFlagScreened: request.RedFlagScreened,
                ContextTags: request.ContextTags ?? [],
                LinkedRegimenId: request.LinkedRegimenId,
                Notes: request.Notes,
                RecordedAtUtc: request.RecordedAtUtc);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ClinicalDocumentRecord>> GetClinicalDocumentsAsync(
        int maxResults,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxResults, 0);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT document_id, patient_id, blob_id, blob_sha256_hex, blob_relative_path,
                       blob_size_bytes, mime_type, original_filename, document_kind, verification_state,
                       language_tag, source_facility_name, specimen_or_exam_at_utc, reported_at_utc,
                       extraction_model_id, extraction_confidence, identity_match_mode,
                       extracted_header_name, extracted_header_dob, ingested_at_utc, extracted_redacted_text
                FROM clinical_documents
                WHERE patient_id = $patient_id AND verification_state = 'verified'
                ORDER BY coalesce(specimen_or_exam_at_utc, ingested_at_utc) DESC, document_id ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
            cmd.Parameters.AddWithValue("$limit", maxResults);

            List<ClinicalDocumentRecord> documents = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    documents.Add(MapClinicalDocument(reader));
                }
            }

            return documents;
        }
    }

    /// <inheritdoc />
    public Task<CopilotSessionBinding?> GetActiveCopilotSessionAsync(CancellationToken ct) =>
        GetActiveCopilotSessionAsync(TopicPurpose.Clinical, ct);

    /// <inheritdoc />
    public async Task<CopilotSessionBinding?> GetActiveCopilotSessionAsync(TopicPurpose sessionPurpose, CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await SqliteMedicalVaultRepository.ReadActiveCopilotSessionInternalAsync(
                connection,
                _canonicalPatientId,
                sessionPurpose,
                ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<CopilotSessionBinding> UpsertCopilotSessionAsync(
        string copilotSessionId,
        ClinicalMode clinicalModeSnapshot,
        string lastUserLanguageTag,
        DateTimeOffset timestampUtc,
        CancellationToken ct) =>
        UpsertCopilotSessionAsync(
            TopicPurpose.Clinical,
            copilotSessionId,
            clinicalModeSnapshot,
            lastUserLanguageTag,
            timestampUtc,
            ct);

    /// <inheritdoc />
    public async Task<CopilotSessionBinding> UpsertCopilotSessionAsync(
        TopicPurpose sessionPurpose,
        string copilotSessionId,
        ClinicalMode clinicalModeSnapshot,
        string lastUserLanguageTag,
        DateTimeOffset timestampUtc,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(copilotSessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(lastUserLanguageTag);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await SqliteMedicalVaultRepository.UpsertCopilotSessionInternalAsync(
                connection,
                _canonicalPatientId,
                sessionPurpose,
                copilotSessionId.Trim(),
                clinicalModeSnapshot,
                lastUserLanguageTag.Trim(),
                timestampUtc,
                ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<NutritionTrainingLoadSummaryDto> GetTrainingLoadSummaryAsync(
        int lookbackDays,
        DateTimeOffset asOfUtc,
        CancellationToken ct)
    {
        int boundedDays = Math.Clamp(lookbackDays <= 0 ? 28 : lookbackDays, 7, 90);
        DateTimeOffset windowStartUtc = asOfUtc.AddDays(-boundedDays);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(ExecutionScope.UserId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            (AiMedical.Domain.Training.TrainingGoalType? goalType, string? summary, int? daysPerWeek, int? sessionMinutes) =
                await ReadActiveTrainingGoalSummaryAsync(connection, ct).ConfigureAwait(false);
            (int sessionCount, decimal? avgDuration, DateTimeOffset? latestAtUtc) =
                await ReadWorkoutSessionWindowMetricsAsync(connection, windowStartUtc, asOfUtc, ct).ConfigureAwait(false);
            decimal totalTonnageKg = sessionCount > 0
                ? await ReadWindowTonnageKgAsync(connection, windowStartUtc, asOfUtc, ct).ConfigureAwait(false)
                : 0m;

            decimal weeks = boundedDays / 7m;
            decimal sessionsPerWeek = weeks > 0m ? Math.Round(sessionCount / weeks, 2, MidpointRounding.AwayFromZero) : 0m;

            return new NutritionTrainingLoadSummaryDto(
                LookbackDays: boundedDays,
                ActiveGoalType: goalType,
                TargetSummary: summary,
                PlannedDaysPerWeek: daysPerWeek,
                PlannedSessionMinutes: sessionMinutes,
                CompletedSessionCount: sessionCount,
                SessionsPerWeek: sessionsPerWeek,
                AverageSessionDurationMinutes: avgDuration,
                TotalTonnageKg: totalTonnageKg,
                LatestSessionAtUtc: latestAtUtc);
        }
    }

    private async Task<(AiMedical.Domain.Training.TrainingGoalType? GoalType, string? Summary, int? DaysPerWeek, int? SessionMinutes)> ReadActiveTrainingGoalSummaryAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT goal_type, target_summary, days_per_week, session_minutes
            FROM training_goals
            WHERE patient_id = $patient_id AND status = 'active'
            ORDER BY updated_at_utc DESC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return (null, null, null, null);
            }

            return (
                SqliteValueCodec.ParseWireEnum<AiMedical.Domain.Training.TrainingGoalType>(reader.GetString(0)),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt32(3));
        }
    }

    private async Task<(int SessionCount, decimal? AvgDurationMinutes, DateTimeOffset? LatestSessionAtUtc)> ReadWorkoutSessionWindowMetricsAsync(
        SqliteConnection connection,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT count(*), avg(duration_minutes), max(performed_at_utc)
            FROM workout_sessions
            WHERE patient_id = $patient_id
              AND performed_at_utc >= $from_utc
              AND performed_at_utc <= $to_utc;
            """;
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        cmd.Parameters.AddWithValue("$from_utc", SqliteValueCodec.FormatUtc(fromUtc));
        cmd.Parameters.AddWithValue("$to_utc", SqliteValueCodec.FormatUtc(toUtc));

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return (0, null, null);
            }

            return MapWorkoutWindowAggregate(reader);
        }
    }

    private static (int SessionCount, decimal? AvgDurationMinutes, DateTimeOffset? LatestSessionAtUtc) MapWorkoutWindowAggregate(
        SqliteDataReader reader)
    {
        int count = reader.GetInt32(0);
        decimal? rawAvg = SqliteValueCodec.ReadNullableDecimalFromReal(reader, 1);
        decimal? avgMin = rawAvg.HasValue ? Math.Round(rawAvg.Value, 1, MidpointRounding.AwayFromZero) : null;
        DateTimeOffset? latest = SqliteValueCodec.ReadNullableUtc(reader, 2);
        return (count, avgMin, latest);
    }

    private async Task<decimal> ReadWindowTonnageKgAsync(
        SqliteConnection connection,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT wset.reps, wset.load_kg, wset.is_unilateral
            FROM workout_sets AS wset
            INNER JOIN workout_sessions AS ws
                ON ws.patient_id = wset.patient_id
               AND ws.workout_session_id = wset.workout_session_id
            WHERE wset.patient_id = $patient_id
              AND ws.performed_at_utc >= $from_utc
              AND ws.performed_at_utc <= $to_utc
              AND wset.load_kg IS NOT NULL;
            """;
        cmd.Parameters.AddWithValue("$patient_id", _canonicalPatientId);
        cmd.Parameters.AddWithValue("$from_utc", SqliteValueCodec.FormatUtc(fromUtc));
        cmd.Parameters.AddWithValue("$to_utc", SqliteValueCodec.FormatUtc(toUtc));

        decimal total = 0m;
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                int reps = reader.GetInt32(0);
                decimal load = SqliteValueCodec.ReadDecimalFromReal(reader, 1);
                bool unilateral = reader.GetInt64(2) == 1L;
                total += reps * load * (unilateral ? 2m : 1m);
            }
        }

        return Math.Round(total, 2, MidpointRounding.AwayFromZero);
    }

    internal static LabObservationRecord MapLabObservation(SqliteDataReader reader) =>
        new(
            ObservationId: SqliteValueCodec.ReadGuid(reader, 0),
            PatientId: SqliteValueCodec.ReadGuid(reader, 1),
            DocumentId: SqliteValueCodec.ReadNullableGuid(reader, 2),
            SpecimenCollectedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(3)),
            LoincCode: reader.IsDBNull(4) ? null : LoincCode.Parse(reader.GetString(4)),
            LoincMappingStatus: SqliteValueCodec.ParseWireEnum<LoincMappingStatus>(reader.GetString(5)),
            CanonicalAnalyteNameEn: SqliteValueCodec.ReadNullableString(reader, 6),
            RawAnalyteName: reader.GetString(7),
            SpecimenMatrix: SqliteValueCodec.ParseWireEnum<SpecimenMatrix>(reader.GetString(8)),
            FastingStatus: SqliteValueCodec.ParseWireEnum<FastingStatus>(reader.GetString(9)),
            AssayMethodology: SqliteValueCodec.ReadNullableWireEnum<AssayMethodology>(reader, 10),
            ValueComparator: reader.GetString(11),
            NumericValueRaw: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 12),
            RawUnit: SqliteValueCodec.ReadNullableString(reader, 13),
            NumericValueCanonical: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 14),
            CanonicalUcumUnit: reader.IsDBNull(15) ? null : UcumUnit.Parse(reader.GetString(15)),
            QualitativeValue: SqliteValueCodec.ReadNullableString(reader, 16),
            LabReferenceRangeLow: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 17),
            LabReferenceRangeHigh: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 18),
            LabReferenceRangeRawText: SqliteValueCodec.ReadNullableString(reader, 19),
            LabPrintedAbnormalFlag: SqliteValueCodec.ReadNullableWireEnum<LabAbnormalityClassification>(reader, 20),
            EvaluatedAbnormalFlag: SqliteValueCodec.ParseWireEnum<LabAbnormalityClassification>(reader.GetString(21)),
            EffectiveReferenceRangeLow: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 22),
            EffectiveReferenceRangeHigh: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 23),
            ReferenceRangeSource: SqliteValueCodec.ParseWireEnum<ReferenceRangeSource>(reader.GetString(24)),
            AgeDaysAtObservation: reader.GetInt32(25),
            ClinicalModeAtObservation: SqliteValueCodec.ParseWireEnum<ClinicalMode>(reader.GetString(26)),
            ExtractionConfidence: SqliteValueCodec.ReadDecimalFromReal(reader, 27),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(28)));

    internal static AnthropometricEntry MapAnthropometric(SqliteDataReader reader) =>
        new(
            MeasurementId: SqliteValueCodec.ReadGuid(reader, 0),
            PatientId: SqliteValueCodec.ReadGuid(reader, 1),
            MeasuredAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(2)),
            WeightKg: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 3),
            HeightCm: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 4),
            HeightMethod: SqliteValueCodec.ReadNullableWireEnum<HeightMeasurementMethod>(reader, 5),
            BmiKgPerM2: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 6),
            HeadCircumferenceCm: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 7),
            WaistCm: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 8),
            SystolicBpMmHg: SqliteValueCodec.ReadNullableInt32(reader, 9),
            DiastolicBpMmHg: SqliteValueCodec.ReadNullableInt32(reader, 10),
            HeartRateBpm: SqliteValueCodec.ReadNullableInt32(reader, 11),
            SourceKind: SqliteValueCodec.ParseWireEnum<AnthropometricSourceKind>(reader.GetString(12)),
            SourceDocumentId: SqliteValueCodec.ReadNullableGuid(reader, 13),
            Notes: SqliteValueCodec.ReadNullableString(reader, 14),
            RecordedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(15)));

    internal static MedicationRegimenRecord MapMedication(SqliteDataReader reader) =>
        new(
            RegimenId: SqliteValueCodec.ReadGuid(reader, 0),
            PatientId: SqliteValueCodec.ReadGuid(reader, 1),
            ItemCategory: SqliteValueCodec.ParseWireEnum<MedicationItemCategory>(reader.GetString(2)),
            RxCui: reader.IsDBNull(3) ? null : RxCui.Parse(reader.GetString(3)),
            UniiOrAtcCode: SqliteValueCodec.ReadNullableString(reader, 4),
            CanonicalNameEn: reader.GetString(5),
            RawDisplayName: reader.GetString(6),
            SingleDoseAmount: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 7),
            DoseUnit: reader.IsDBNull(8) ? null : UcumUnit.Parse(reader.GetString(8)),
            ConcentrationMgPerMl: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 9),
            AdministrationRoute: SqliteValueCodec.ParseWireEnum<AdministrationRoute>(reader.GetString(10)),
            ScheduleCode: reader.GetString(11),
            DosesPerDayTypical: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 12),
            ScheduleNotesRaw: SqliteValueCodec.ReadNullableString(reader, 13),
            ActiveFromUtc: SqliteValueCodec.ParseUtc(reader.GetString(14)),
            ActiveUntilUtc: SqliteValueCodec.ReadNullableUtc(reader, 15),
            LastDoseAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 16),
            WashoutHalfLifeHours: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 17),
            WashoutWindowHours: SqliteValueCodec.ReadDecimalFromReal(reader, 18),
            WashoutUntilUtc: SqliteValueCodec.ReadNullableUtc(reader, 19),
            LabInterferenceTags: SqliteValueCodec.DeserializeStringList(reader.GetString(20)),
            SourceDocumentId: SqliteValueCodec.ReadNullableGuid(reader, 21),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(22)),
            UpdatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(23)));

    internal static SymptomEpisodeRecord MapSymptomEpisode(SqliteDataReader reader) =>
        new(
            EpisodeId: SqliteValueCodec.ReadGuid(reader, 0),
            PatientId: SqliteValueCodec.ReadGuid(reader, 1),
            SymptomCanonicalEn: reader.GetString(2),
            SymptomRawText: reader.GetString(3),
            BodySystem: SqliteValueCodec.ParseWireEnum<SymptomBodySystem>(reader.GetString(4)),
            SeverityOneToTen: SqliteValueCodec.ReadNullableInt32(reader, 5),
            OnsetAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(6)),
            ResolvedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 7),
            RedFlagScreened: reader.GetInt64(8) == 1L,
            ContextTags: SqliteValueCodec.DeserializeStringList(reader.GetString(9)),
            LinkedRegimenId: SqliteValueCodec.ReadNullableGuid(reader, 10),
            Notes: SqliteValueCodec.ReadNullableString(reader, 11),
            RecordedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(12)));

    private static ClinicalDocumentRecord MapClinicalDocument(SqliteDataReader reader) =>
        new(
            DocumentId: SqliteValueCodec.ReadGuid(reader, 0),
            PatientId: SqliteValueCodec.ReadGuid(reader, 1),
            BlobId: SqliteValueCodec.ReadGuid(reader, 2),
            BlobSha256Hex: reader.GetString(3),
            BlobRelativePath: reader.GetString(4),
            BlobSizeBytes: reader.GetInt64(5),
            MimeType: reader.GetString(6),
            OriginalFilename: reader.GetString(7),
            DocumentKind: SqliteValueCodec.ParseWireEnum<ClinicalDocumentKind>(reader.GetString(8)),
            VerificationState: SqliteValueCodec.ParseWireEnum<DocumentVerificationState>(reader.GetString(9)),
            LanguageTag: reader.GetString(10),
            SourceFacilityName: SqliteValueCodec.ReadNullableString(reader, 11),
            SpecimenOrExamAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 12),
            ReportedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 13),
            ExtractionModelId: reader.GetString(14),
            ExtractionConfidence: SqliteValueCodec.ReadDecimalFromReal(reader, 15),
            IdentityMatchMode: SqliteValueCodec.ReadNullableWireEnum<DocumentIdentityMatchMode>(reader, 16),
            ExtractedHeaderName: SqliteValueCodec.ReadNullableString(reader, 17),
            ExtractedHeaderDob: SqliteValueCodec.ReadNullableDateOnly(reader, 18),
            IngestedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(19)),
            ExtractedRedactedText: SqliteValueCodec.ReadNullableString(reader, 20));
}
