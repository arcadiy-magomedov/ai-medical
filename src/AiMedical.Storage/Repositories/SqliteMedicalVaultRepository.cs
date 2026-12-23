using System.Security.Cryptography;
using System.Text;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Repositories;

/// <summary>
/// Host-only per-user medical vault repository used by <c>AiMedical.Bot.Host</c> onboarding, <c>/dependant add</c>,
/// PDF identity guard staging/commits, and purpose-isolated <c>CopilotSession</c> management (never exposed to LLM tools).
/// </summary>
public sealed class SqliteMedicalVaultRepository
{
    private const string SelectAllPatientsSql = """
        SELECT patient_id, relationship, display_name, legal_full_name, verified_name_aliases_json,
               sex_at_birth, date_of_birth, gestational_age_at_birth_weeks,
               known_allergies_json, chronic_conditions_json, is_archived, created_at_utc, updated_at_utc,
               demographics_confirmed
        FROM patients
        ORDER BY created_at_utc ASC;
        """;

    private const string SelectActivePatientsSql = """
        SELECT patient_id, relationship, display_name, legal_full_name, verified_name_aliases_json,
               sex_at_birth, date_of_birth, gestational_age_at_birth_weeks,
               known_allergies_json, chronic_conditions_json, is_archived, created_at_utc, updated_at_utc,
               demographics_confirmed
        FROM patients
        WHERE is_archived = 0
        ORDER BY created_at_utc ASC;
        """;

    private const string SelectPatientByIdSql = """
        SELECT patient_id, relationship, display_name, legal_full_name, verified_name_aliases_json,
               sex_at_birth, date_of_birth, gestational_age_at_birth_weeks,
               known_allergies_json, chronic_conditions_json, is_archived, created_at_utc, updated_at_utc,
               demographics_confirmed
        FROM patients
        WHERE patient_id = $patient_id;
        """;

    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteMedicalVaultRepository"/> class.
    /// </summary>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="timeProvider">Optional deterministic clock source (defaults to <see cref="TimeProvider.System"/>).</param>
    public SqliteMedicalVaultRepository(
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Inserts or updates a <see cref="PatientProfile"/> inside <c>{DataRoot}/users/{userId}/medical.db</c>.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="profile">Validated <see cref="PatientProfile"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="PatientProfile"/>.</returns>
    public async Task<PatientProfile> UpsertPatientProfileAsync(
        Guid userId,
        PatientProfile profile,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _ = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(profile.PatientId, nameof(profile));
        (string displayName, string legalName) = ValidatePatientNames(profile);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO patients (
                    patient_id, relationship, display_name, legal_full_name, verified_name_aliases_json,
                    sex_at_birth, date_of_birth, gestational_age_at_birth_weeks,
                    known_allergies_json, chronic_conditions_json, is_archived, created_at_utc, updated_at_utc,
                    demographics_confirmed
                ) VALUES (
                    $patient_id, $relationship, $display_name, $legal_name, $aliases_json,
                    $sex, $dob, $gestational_weeks,
                    $allergies_json, $conditions_json, $is_archived, $created_at, $updated_at,
                    $demographics_confirmed
                )
                ON CONFLICT(patient_id) DO UPDATE SET
                    relationship = excluded.relationship,
                    display_name = excluded.display_name,
                    legal_full_name = excluded.legal_full_name,
                    verified_name_aliases_json = excluded.verified_name_aliases_json,
                    sex_at_birth = excluded.sex_at_birth,
                    date_of_birth = excluded.date_of_birth,
                    gestational_age_at_birth_weeks = excluded.gestational_age_at_birth_weeks,
                    known_allergies_json = excluded.known_allergies_json,
                    chronic_conditions_json = excluded.chronic_conditions_json,
                    is_archived = excluded.is_archived,
                    updated_at_utc = excluded.updated_at_utc,
                    vault_mutation_seq = patients.vault_mutation_seq + 1,
                    demographics_confirmed = excluded.demographics_confirmed;
                """;
            BindPatientProfileParameters(cmd, canonicalPatientId, displayName, legalName, profile);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            return profile with { DisplayName = displayName, LegalFullName = legalName };
        }
    }

    /// <summary>
    /// Updates demographic and baseline history fields (<c>DateOfBirth</c>, <c>SexAtBirth</c>, <c>IsDemographicsConfirmed</c>,
    /// <c>KnownAllergies</c>, and <c>ChronicConditions</c>) for a specific patient inside <paramref name="userId"/>'s vault (ADR-012).
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="patientId">Target patient UUIDv7 identifier.</param>
    /// <param name="dateOfBirth">Optional verified calendar date of birth to store.</param>
    /// <param name="sexAtBirth">Optional biological sex at birth to store.</param>
    /// <param name="knownAllergies">Optional updated allergies list when non-null.</param>
    /// <param name="chronicConditions">Optional updated chronic conditions list when non-null.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated <see cref="PatientProfile"/>.</returns>
    public Task<PatientProfile> UpdatePatientDemographicsAsync(
        Guid userId,
        Guid patientId,
        DateOnly? dateOfBirth,
        SexAtBirth? sexAtBirth,
        IReadOnlyList<string>? knownAllergies = null,
        IReadOnlyList<string>? chronicConditions = null,
        CancellationToken ct = default) =>
        UpdatePatientDemographicsAsync(
            userId,
            patientId,
            dateOfBirth,
            confirmDateOfBirth: dateOfBirth.HasValue,
            sexAtBirth,
            knownAllergies,
            chronicConditions,
            ct);

    /// <summary>
    /// Updates demographic and baseline history fields (<c>DateOfBirth</c>, <c>SexAtBirth</c>, <c>IsDemographicsConfirmed</c>,
    /// <c>KnownAllergies</c>, and <c>ChronicConditions</c>) for a specific patient inside <paramref name="userId"/>'s vault (ADR-012),
    /// preserving confirmed <c>DateOfBirth</c> values immutably once <see cref="PatientProfile.IsDemographicsConfirmed"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="patientId">Target patient UUIDv7 identifier.</param>
    /// <param name="dateOfBirth">Optional calendar date of birth to store when demographics are not yet confirmed.</param>
    /// <param name="confirmDateOfBirth">When <see langword="true"/> and <paramref name="dateOfBirth"/> is provided, confirms demographics.</param>
    /// <param name="sexAtBirth">Optional biological sex at birth to store.</param>
    /// <param name="knownAllergies">Optional updated allergies list when non-null.</param>
    /// <param name="chronicConditions">Optional updated chronic conditions list when non-null.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated <see cref="PatientProfile"/>.</returns>
    public async Task<PatientProfile> UpdatePatientDemographicsAsync(
        Guid userId,
        Guid patientId,
        DateOnly? dateOfBirth,
        bool confirmDateOfBirth,
        SexAtBirth? sexAtBirth,
        IReadOnlyList<string>? knownAllergies = null,
        IReadOnlyList<string>? chronicConditions = null,
        CancellationToken ct = default)
    {
        _ = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await UpdatePatientDemographicsInternalAsync(
                connection,
                canonicalPatientId,
                new PatientDemographicsPatch(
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

    /// <summary>
    /// Confirms an unconfirmed patient's <c>DateOfBirth</c> (and optional extracted header name alias) from a verified clinical PDF upload (ADR-012).
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="patientId">Target patient UUIDv7 identifier.</param>
    /// <param name="dateOfBirth">Verified DateOfBirth extracted from the document.</param>
    /// <param name="verifiedNameAlias">Optional header name extracted from the document to add to <see cref="PatientProfile.VerifiedNameAliases"/>.</param>
    /// <param name="updatedAtUtc">UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated <see cref="PatientProfile"/> with <see cref="PatientProfile.IsDemographicsConfirmed"/> set to <see langword="true"/>.</returns>
    public async Task<PatientProfile> ConfirmPatientDemographicsFromDocumentAsync(
        Guid userId,
        Guid patientId,
        DateOnly dateOfBirth,
        string? verifiedNameAlias,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct = default)
    {
        _ = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await UpdatePatientDemographicsInternalAsync(
                connection,
                canonicalPatientId,
                new PatientDemographicsPatch(
                    DateOfBirth: dateOfBirth,
                    ConfirmDateOfBirth: true,
                    SexAtBirth: null,
                    KnownAllergies: null,
                    ChronicConditions: null,
                    VerifiedNameAlias: verifiedNameAlias,
                    UpdatedAtUtc: updatedAtUtc),
                ct).ConfigureAwait(false);
        }
    }

    private static (string DisplayName, string LegalName) ValidatePatientNames(PatientProfile profile)
    {
        string displayName = profile.DisplayName?.Trim() ?? string.Empty;
        string legalName = profile.LegalFullName?.Trim() ?? string.Empty;
        if (displayName.Length is < 1 or > 120)
        {
            throw new ArgumentException("Patient DisplayName must be between 1 and 120 characters.", nameof(profile));
        }

        if (legalName.Length is < 1 or > 200)
        {
            throw new ArgumentException("Patient LegalFullName must be between 1 and 200 characters.", nameof(profile));
        }

        return (displayName, legalName);
    }

    private static void BindPatientProfileParameters(
        SqliteCommand cmd,
        string canonicalPatientId,
        string displayName,
        string legalName,
        PatientProfile profile)
    {
        cmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        cmd.Parameters.AddWithValue("$relationship", SqliteValueCodec.ToWireEnum(profile.Relationship));
        cmd.Parameters.AddWithValue("$display_name", displayName);
        cmd.Parameters.AddWithValue("$legal_name", legalName);
        cmd.Parameters.AddWithValue("$aliases_json", SqliteValueCodec.SerializeStringList(profile.VerifiedNameAliases));
        cmd.Parameters.AddWithValue("$sex", SqliteValueCodec.ToWireEnum(profile.SexAtBirth));
        cmd.Parameters.AddWithValue("$dob", SqliteValueCodec.FormatDateOnly(profile.DateOfBirth));
        cmd.Parameters.AddWithValue("$gestational_weeks", SqliteValueCodec.FormatNullableDecimalAsReal(profile.GestationalAgeAtBirthWeeks));
        cmd.Parameters.AddWithValue("$allergies_json", SqliteValueCodec.SerializeStringList(profile.KnownAllergies));
        cmd.Parameters.AddWithValue("$conditions_json", SqliteValueCodec.SerializeStringList(profile.ChronicConditions));
        cmd.Parameters.AddWithValue("$is_archived", profile.IsArchived ? 1 : 0);
        cmd.Parameters.AddWithValue("$created_at", SqliteValueCodec.FormatUtc(profile.CreatedAtUtc));
        cmd.Parameters.AddWithValue("$updated_at", SqliteValueCodec.FormatUtc(profile.UpdatedAtUtc));
        cmd.Parameters.AddWithValue("$demographics_confirmed", profile.IsDemographicsConfirmed ? 1 : 0);
    }

    /// <summary>
    /// Retrieves a <see cref="PatientProfile"/> by <paramref name="patientId"/> inside <paramref name="userId"/>'s vault.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="patientId">Target patient UUIDv7 identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The matching <see cref="PatientProfile"/>, or <see langword="null"/>.</returns>
    public async Task<PatientProfile?> GetPatientByIdAsync(
        Guid userId,
        Guid patientId,
        CancellationToken ct)
    {
        _ = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await ReadPatientByIdInternalAsync(connection, canonicalPatientId, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Lists all household <see cref="PatientProfile"/> records in <paramref name="userId"/>'s vault.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="includeArchived">When <see langword="true"/>, includes archived profiles.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered household <see cref="PatientProfile"/> list.</returns>
    public async Task<IReadOnlyList<PatientProfile>> ListHouseholdPatientsAsync(
        Guid userId,
        bool includeArchived,
        CancellationToken ct)
    {
        _ = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            if (includeArchived)
            {
                cmd.CommandText = SelectAllPatientsSql;
            }
            else
            {
                cmd.CommandText = SelectActivePatientsSql;
            }

            List<PatientProfile> patients = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    patients.Add(MapPatient(reader));
                }
            }

            return patients;
        }
    }

    /// <summary>
    /// Atomically commits a verified <see cref="ClinicalDocumentRecord"/> and its normalized <see cref="LabObservationRecord"/> rows for a patient.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="document">Verified clinical document metadata (<see cref="DocumentVerificationState.Verified"/>).</param>
    /// <param name="observations">Normalized laboratory observations extracted from <paramref name="document"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the atomic persistence operation.</returns>
    public async Task CommitVerifiedDocumentWithObservationsAsync(
        Guid userId,
        ClinicalDocumentRecord document,
        IReadOnlyList<LabObservationRecord> observations,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(observations);

        _ = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string canonicalDocId = VaultKeyManager.ValidateAndFormatUuidV7(document.DocumentId, nameof(document));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(document.PatientId, nameof(document));
        string canonicalBlobId = VaultKeyManager.ValidateAndFormatUuidV7(document.BlobId, nameof(document));
        string normalizedBlobSha = SqliteValueCodec.NormalizeSha256HexLower(document.BlobSha256Hex, nameof(document));

        if (document.VerificationState != DocumentVerificationState.Verified || document.IdentityMatchMode is null)
        {
            throw new ArgumentException("Committed clinical document must have VerificationState.Verified and a non-null IdentityMatchMode.", nameof(document));
        }

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                await InsertVerifiedDocumentHeaderAsync(
                    connection,
                    sqliteTx,
                    document,
                    canonicalDocId,
                    canonicalPatientId,
                    canonicalBlobId,
                    normalizedBlobSha,
                    ct).ConfigureAwait(false);

                foreach (LabObservationRecord obs in observations)
                {
                    if (obs.PatientId != document.PatientId)
                    {
                        throw new InvalidOperationException("Observation PatientId does not match owning ClinicalDocumentRecord.PatientId.");
                    }

                    await InsertLabObservationInternalAsync(connection, sqliteTx, obs, ct).ConfigureAwait(false);
                }

                if (observations.Count == 0)
                {
                    await AdvancePatientRevisionAsync(connection, sqliteTx, canonicalPatientId, ct).ConfigureAwait(false);
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task InsertVerifiedDocumentHeaderAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ClinicalDocumentRecord document,
        string canonicalDocId,
        string canonicalPatientId,
        string canonicalBlobId,
        string normalizedBlobSha,
        CancellationToken ct)
    {
        using SqliteCommand docCmd = connection.CreateCommand();
        docCmd.Transaction = transaction;
        docCmd.CommandText = """
            INSERT INTO clinical_documents (
                document_id, patient_id, blob_id, blob_sha256_hex, blob_relative_path,
                blob_encryption_alg, blob_size_bytes, mime_type, original_filename,
                document_kind, verification_state, language_tag, source_facility_name,
                specimen_or_exam_at_utc, reported_at_utc, extraction_model_id,
                extraction_confidence, identity_match_mode, extracted_header_name,
                extracted_header_dob, ingested_at_utc, extracted_redacted_text
            ) VALUES (
                $doc_id, $patient_id, $blob_id, $blob_sha, $blob_path,
                'AES-256-GCM', $blob_size, $mime_type, $orig_filename,
                $doc_kind, 'verified', $lang_tag, $facility,
                $specimen_utc, $reported_utc, $model_id,
                $confidence, $match_mode, $header_name,
                $header_dob, $ingested_utc, $extracted_text
            );
            """;
        docCmd.Parameters.AddWithValue("$doc_id", canonicalDocId);
        docCmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        docCmd.Parameters.AddWithValue("$blob_id", canonicalBlobId);
        docCmd.Parameters.AddWithValue("$blob_sha", normalizedBlobSha);
        docCmd.Parameters.AddWithValue("$blob_path", document.BlobRelativePath);
        docCmd.Parameters.AddWithValue("$blob_size", document.BlobSizeBytes);
        docCmd.Parameters.AddWithValue("$mime_type", document.MimeType);
        docCmd.Parameters.AddWithValue("$orig_filename", document.OriginalFilename);
        docCmd.Parameters.AddWithValue("$doc_kind", SqliteValueCodec.ToWireEnum(document.DocumentKind));
        docCmd.Parameters.AddWithValue("$lang_tag", document.LanguageTag);
        docCmd.Parameters.AddWithValue("$facility", SqliteValueCodec.FormatNullableString(document.SourceFacilityName));
        docCmd.Parameters.AddWithValue("$specimen_utc", SqliteValueCodec.FormatNullableUtc(document.SpecimenOrExamAtUtc));
        docCmd.Parameters.AddWithValue("$reported_utc", SqliteValueCodec.FormatNullableUtc(document.ReportedAtUtc));
        docCmd.Parameters.AddWithValue("$model_id", document.ExtractionModelId);
        docCmd.Parameters.AddWithValue("$confidence", SqliteValueCodec.FormatDecimalAsReal(document.ExtractionConfidence));
        docCmd.Parameters.AddWithValue("$match_mode", SqliteValueCodec.ToWireEnum(document.IdentityMatchMode!.Value));
        docCmd.Parameters.AddWithValue("$header_name", SqliteValueCodec.FormatNullableString(document.ExtractedHeaderName));
        docCmd.Parameters.AddWithValue("$header_dob", SqliteValueCodec.FormatNullableDateOnly(document.ExtractedHeaderDob));
        docCmd.Parameters.AddWithValue("$ingested_utc", SqliteValueCodec.FormatUtc(document.IngestedAtUtc));
        docCmd.Parameters.AddWithValue("$extracted_text", SqliteValueCodec.FormatNullableString(document.ExtractedRedactedText));
        await docCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Persists a quarantined upload in <c>medical.db.document_intake_staging</c> when the 5-branch PDF identity guard blocks direct import.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="staging">Quarantined document staging metadata.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous staging operation.</returns>
    public async Task StageQuarantinedDocumentAsync(
        Guid userId,
        QuarantinedDocumentRecord staging,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(staging);
        _ = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string canonicalStagingId = VaultKeyManager.ValidateAndFormatUuidV7(staging.StagingId, nameof(staging));
        string canonicalUploadedIn = VaultKeyManager.ValidateAndFormatUuidV7(staging.UploadedInPatientId, nameof(staging));
        string canonicalBlobId = VaultKeyManager.ValidateAndFormatUuidV7(staging.BlobId, nameof(staging));
        string normalizedBlobSha = SqliteValueCodec.NormalizeSha256HexLower(staging.BlobSha256Hex, nameof(staging));
        SqliteValueCodec.EnsureJsonObject(staging.StagedExtractionJson, nameof(staging));

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO document_intake_staging (
                    staging_id, uploaded_in_patient_id, suggested_patient_id,
                    blob_id, blob_relative_path, blob_encryption_alg, blob_sha256_hex,
                    blob_size_bytes, original_filename, detected_language_tag,
                    extracted_header_name, extracted_header_dob, mismatch_reason_code,
                    staged_extraction_json, resolution_state, created_at_utc, expires_at_utc, resolved_at_utc
                ) VALUES (
                    $staging_id, $uploaded_in, $suggested_id,
                    $blob_id, $blob_path, 'AES-256-GCM', $blob_sha,
                    $blob_size, $filename, $lang_tag,
                    $header_name, $header_dob, $reason_code,
                    $extraction_json, $resolution_state, $created_at, $expires_at, $resolved_at
                );
                """;
            cmd.Parameters.AddWithValue("$staging_id", canonicalStagingId);
            cmd.Parameters.AddWithValue("$uploaded_in", canonicalUploadedIn);
            cmd.Parameters.AddWithValue("$suggested_id", SqliteValueCodec.FormatNullableGuid(staging.SuggestedPatientId));
            cmd.Parameters.AddWithValue("$blob_id", canonicalBlobId);
            cmd.Parameters.AddWithValue("$blob_path", staging.BlobRelativePath);
            cmd.Parameters.AddWithValue("$blob_sha", normalizedBlobSha);
            cmd.Parameters.AddWithValue("$blob_size", staging.BlobSizeBytes);
            cmd.Parameters.AddWithValue("$filename", staging.OriginalFilename);
            cmd.Parameters.AddWithValue("$lang_tag", staging.DetectedLanguageTag);
            cmd.Parameters.AddWithValue("$header_name", SqliteValueCodec.FormatNullableString(staging.ExtractedHeaderName));
            cmd.Parameters.AddWithValue("$header_dob", SqliteValueCodec.FormatNullableDateOnly(staging.ExtractedHeaderDob));
            cmd.Parameters.AddWithValue("$reason_code", staging.MismatchReasonCode);
            cmd.Parameters.AddWithValue("$extraction_json", staging.StagedExtractionJson);
            cmd.Parameters.AddWithValue("$resolution_state", staging.ResolutionState);
            cmd.Parameters.AddWithValue("$created_at", SqliteValueCodec.FormatUtc(staging.CreatedAtUtc));
            cmd.Parameters.AddWithValue("$expires_at", SqliteValueCodec.FormatUtc(staging.ExpiresAtUtc));
            cmd.Parameters.AddWithValue("$resolved_at", SqliteValueCodec.FormatNullableUtc(staging.ResolvedAtUtc));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Retrieves or creates/rotates a purpose-isolated <see cref="CopilotSessionBinding"/> (<c>UNIQUE (patient_id, session_purpose)</c>).
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="patientId">Bound patient UUIDv7 identifier.</param>
    /// <param name="sessionPurpose">Session purpose (<see cref="TopicPurpose.Clinical"/>, <see cref="TopicPurpose.Nutritionist"/>, or <see cref="TopicPurpose.Diabetologist"/>).</param>
    /// <param name="copilotSessionId">Active Copilot session ID.</param>
    /// <param name="clinicalModeSnapshot">Current pediatric/adult mode snapshot.</param>
    /// <param name="lastUserLanguageTag">Detected BCP-47 user turn language tag.</param>
    /// <param name="timestampUtc">UTC operation timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="CopilotSessionBinding"/>.</returns>
    public async Task<CopilotSessionBinding> UpsertCopilotSessionForPurposeAsync(
        Guid userId,
        Guid patientId,
        TopicPurpose sessionPurpose,
        string copilotSessionId,
        ClinicalMode clinicalModeSnapshot,
        string lastUserLanguageTag,
        DateTimeOffset timestampUtc,
        CancellationToken ct)
    {
        _ = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));
        ArgumentException.ThrowIfNullOrWhiteSpace(copilotSessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(lastUserLanguageTag);

        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await UpsertCopilotSessionInternalAsync(
                connection,
                canonicalPatientId,
                sessionPurpose,
                copilotSessionId.Trim(),
                clinicalModeSnapshot,
                lastUserLanguageTag.Trim(),
                timestampUtc,
                ct).ConfigureAwait(false);
        }
    }

    internal static async Task InsertLabObservationInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        LabObservationRecord obs,
        CancellationToken ct)
    {
        string canonicalObsId = VaultKeyManager.ValidateAndFormatUuidV7(obs.ObservationId, nameof(obs));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(obs.PatientId, nameof(obs));

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO lab_observations (
                observation_id, patient_id, document_id, specimen_collected_at_utc,
                specimen_time_precision, loinc_code, loinc_mapping_status,
                canonical_analyte_name_en, raw_analyte_name, specimen_matrix,
                fasting_status, assay_methodology, value_comparator,
                numeric_value_raw, raw_unit, numeric_value_canonical, canonical_ucum_unit,
                qualitative_value, lab_ref_range_low, lab_ref_range_high, lab_ref_range_raw_text,
                lab_printed_abnormal_flag, evaluated_abnormal_flag,
                effective_ref_range_low, effective_ref_range_high, ref_range_source,
                age_days_at_observation, clinical_mode_at_obs, extraction_confidence, created_at_utc
            ) VALUES (
                $obs_id, $patient_id, $doc_id, $specimen_utc,
                'exact_timestamp', $loinc, $mapping_status,
                $canonical_name, $raw_name, $matrix,
                $fasting, $methodology, $comparator,
                $val_raw, $raw_unit, $val_canonical, $ucum,
                $qualitative, $lab_low, $lab_high, $lab_raw_text,
                $printed_flag, $eval_flag,
                $eff_low, $eff_high, $range_source,
                $age_days, $clinical_mode, $confidence, $created_utc
            );
            """;
        BindLabObservationParameters(cmd, canonicalObsId, canonicalPatientId, obs);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await MirrorLabObservationToV3TablesAsync(connection, transaction, canonicalObsId, canonicalPatientId, obs, ct).ConfigureAwait(false);
    }

    private static async Task MirrorLabObservationToV3TablesAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string canonicalObsId,
        string canonicalPatientId,
        LabObservationRecord obs,
        CancellationToken ct)
    {
        using (SqliteCommand checkCmd = connection.CreateCommand())
        {
            checkCmd.Transaction = transaction;
            checkCmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'observations';";
            if (await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
            {
                return;
            }
        }

        await InsertMirroredV3ObservationRowAsync(connection, transaction, canonicalObsId, canonicalPatientId, obs, ct).ConfigureAwait(false);
        await InsertMirroredV3CodingRowAsync(connection, transaction, canonicalObsId, canonicalPatientId, obs, ct).ConfigureAwait(false);
        await AdvancePatientRevisionAsync(connection, transaction, canonicalPatientId, ct).ConfigureAwait(false);
    }

    internal static async Task AdvancePatientRevisionAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string canonicalPatientId,
        CancellationToken ct)
    {
        using SqliteCommand bumpSeq = connection.CreateCommand();
        bumpSeq.Transaction = transaction;
        bumpSeq.CommandText = "UPDATE patients SET vault_mutation_seq = vault_mutation_seq + 1 WHERE patient_id = $patient_id;";
        bumpSeq.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        _ = await bumpSeq.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertMirroredV3ObservationRowAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string canonicalObsId,
        string canonicalPatientId,
        LabObservationRecord obs,
        CancellationToken ct)
    {
        string specIso = SqliteValueCodec.FormatUtc(obs.SpecimenCollectedAtUtc);
        decimal? rawDec = obs.NumericValueRaw ?? obs.NumericValueCanonical;
        bool isQty = obs.NumericValueCanonical.HasValue;
        string valText = rawDec?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? obs.QualitativeValue ?? string.Empty;
        string cmp = string.IsNullOrWhiteSpace(obs.ValueComparator) || string.Equals(obs.ValueComparator, "=", StringComparison.Ordinal)
            ? string.Empty
            : obs.ValueComparator;
        string flag = MapAbnormalFlagWire(obs.EvaluatedAbnormalFlag);
        string fp = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{canonicalObsId}|{obs.RawAnalyteName}|{valText}")));

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = InsertMirroredV3ObservationSql;
        BindMirroredV3ObservationParameters(cmd, canonicalObsId, canonicalPatientId, obs, specIso, rawDec, isQty, valText, cmp, flag, fp);
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private const string InsertMirroredV3ObservationSql = """
        INSERT OR IGNORE INTO observations (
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
            $obs_id, $patient_id, $obs_id, 1, NULL,
            NULL, $doc_id, NULL, 0,
            'measurement', 'lab_report', '', $spec_utc, $spec_utc,
            $local_date, 'UTC', 'instant', $name_text, $val_text, $unit_text,
            $ref_text, '', $method_text, $spec_text, '',
            $name_key, $val_kind, $cmp, $val_dec, $val_num,
            $unit_ucum, $canon_dec, $canon_num, $canon_ucum,
            $ref_lo, $ref_hi, $flag,
            'present', 'lab_verified', $fp, 'final', $created_utc
        );
        """;

    private static void BindMirroredV3ObservationParameters(
        SqliteCommand cmd,
        string canonicalObsId,
        string canonicalPatientId,
        LabObservationRecord obs,
        string specIso,
        decimal? rawDec,
        bool isQty,
        string valText,
        string cmp,
        string flag,
        string fp)
    {
        cmd.Parameters.AddWithValue("$obs_id", canonicalObsId);
        cmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        cmd.Parameters.AddWithValue("$doc_id", SqliteValueCodec.FormatNullableGuid(obs.DocumentId));
        cmd.Parameters.AddWithValue("$spec_utc", specIso);
        cmd.Parameters.AddWithValue("$local_date", specIso[..10]);
        cmd.Parameters.AddWithValue("$name_text", obs.RawAnalyteName);
        cmd.Parameters.AddWithValue("$val_text", valText);
        cmd.Parameters.AddWithValue("$unit_text", obs.RawUnit ?? obs.CanonicalUcumUnit?.Value ?? string.Empty);
        cmd.Parameters.AddWithValue("$ref_text", obs.LabReferenceRangeRawText ?? string.Empty);
        cmd.Parameters.AddWithValue("$method_text", obs.AssayMethodology.HasValue ? SqliteValueCodec.ToWireEnum(obs.AssayMethodology.Value) : string.Empty);
        cmd.Parameters.AddWithValue("$spec_text", SqliteValueCodec.ToWireEnum(obs.SpecimenMatrix));
        cmd.Parameters.AddWithValue("$name_key", ToLowerKey(obs.RawAnalyteName.Trim()));
        cmd.Parameters.AddWithValue("$val_kind", isQty ? "quantity" : "nominal");
        cmd.Parameters.AddWithValue("$cmp", cmp);
        cmd.Parameters.AddWithValue("$val_dec", isQty ? valText : DBNull.Value);
        cmd.Parameters.AddWithValue("$val_num", SqliteValueCodec.FormatNullableDecimalAsReal(rawDec));
        cmd.Parameters.AddWithValue("$unit_ucum", obs.CanonicalUcumUnit?.Value ?? string.Empty);
        cmd.Parameters.AddWithValue("$canon_dec", obs.NumericValueCanonical?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$canon_num", SqliteValueCodec.FormatNullableDecimalAsReal(obs.NumericValueCanonical));
        cmd.Parameters.AddWithValue("$canon_ucum", obs.CanonicalUcumUnit?.Value ?? string.Empty);
        cmd.Parameters.AddWithValue("$ref_lo", SqliteValueCodec.FormatNullableDecimalAsReal(obs.EffectiveReferenceRangeLow));
        cmd.Parameters.AddWithValue("$ref_hi", SqliteValueCodec.FormatNullableDecimalAsReal(obs.EffectiveReferenceRangeHigh));
        cmd.Parameters.AddWithValue("$flag", flag);
        cmd.Parameters.AddWithValue("$fp", fp);
        cmd.Parameters.AddWithValue("$created_utc", SqliteValueCodec.FormatUtc(obs.CreatedAtUtc));
    }

    private static string MapAbnormalFlagWire(LabAbnormalityClassification flag) =>
        flag switch
        {
            LabAbnormalityClassification.Normal => "N",
            LabAbnormalityClassification.Low => "L",
            LabAbnormalityClassification.CriticalPanicLow => "LL",
            LabAbnormalityClassification.High => "H",
            LabAbnormalityClassification.CriticalPanicHigh => "HH",
            _ => string.Empty,
        };

    internal static string ToLowerKey(string value) =>
        string.Create(value.Length, value, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                span[i] = char.ToLowerInvariant(src[i]);
            }
        });

    private static async Task InsertMirroredV3CodingRowAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string canonicalObsId,
        string canonicalPatientId,
        LabObservationRecord obs,
        CancellationToken ct)
    {
        bool isCoded = obs.LoincCode is not null;
        string seriesSys = obs.SpecimenMatrix switch
        {
            SpecimenMatrix.UrineSpot or SpecimenMatrix.Urine24Hour => "Urine",
            SpecimenMatrix.WholeBlood or SpecimenMatrix.VenousBlood or SpecimenMatrix.CapillaryBlood => "Bld",
            _ => "Ser/Plas",
        };
        string compStem = ToLowerKey((obs.CanonicalAnalyteNameEn ?? obs.LoincCode?.Value ?? obs.RawAnalyteName).Trim());
        string seriesId = isCoded
            ? $"loinc:{compStem}|{seriesSys}|Pt|Qn|QCnc"
            : $"local:{ToLowerKey(obs.RawAnalyteName.Trim())}|{obs.CanonicalUcumUnit?.Value ?? string.Empty}";

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT OR IGNORE INTO observation_codings (
                observation_id, patient_id, coding_outcome, code_system, code_value,
                display_name_en, series_id, method_equivalence_key, reason_kind, reason_detail,
                bundle_version, decided_by_rule, updated_at_utc
            ) VALUES (
                $obs_id, $patient_id, $outcome, $sys, $code,
                $disp, $series_id, $method_key, $reason, '',
                'v3-mirrored', 'lab_ingest_mirror', $updated_utc
            );
            """;
        cmd.Parameters.AddWithValue("$obs_id", canonicalObsId);
        cmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        cmd.Parameters.AddWithValue("$outcome", isCoded ? "coded" : "needs_input");
        cmd.Parameters.AddWithValue("$sys", isCoded ? "loinc" : "local");
        cmd.Parameters.AddWithValue("$code", obs.LoincCode?.Value ?? string.Empty);
        cmd.Parameters.AddWithValue("$disp", obs.CanonicalAnalyteNameEn ?? string.Empty);
        cmd.Parameters.AddWithValue("$series_id", seriesId);
        cmd.Parameters.AddWithValue("$method_key", obs.AssayMethodology.HasValue ? SqliteValueCodec.ToWireEnum(obs.AssayMethodology.Value) : "methodless_or_standard");
        cmd.Parameters.AddWithValue("$reason", isCoded ? string.Empty : "engine:no-match");
        cmd.Parameters.AddWithValue("$updated_utc", SqliteValueCodec.FormatUtc(obs.CreatedAtUtc));
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void BindLabObservationParameters(
        SqliteCommand cmd,
        string canonicalObsId,
        string canonicalPatientId,
        LabObservationRecord obs)
    {
        cmd.Parameters.AddWithValue("$obs_id", canonicalObsId);
        cmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        cmd.Parameters.AddWithValue("$doc_id", SqliteValueCodec.FormatNullableGuid(obs.DocumentId));
        cmd.Parameters.AddWithValue("$specimen_utc", SqliteValueCodec.FormatUtc(obs.SpecimenCollectedAtUtc));
        cmd.Parameters.AddWithValue("$loinc", SqliteValueCodec.FormatNullableString(obs.LoincCode?.Value));
        cmd.Parameters.AddWithValue("$mapping_status", SqliteValueCodec.ToWireEnum(obs.LoincMappingStatus));
        cmd.Parameters.AddWithValue("$canonical_name", SqliteValueCodec.FormatNullableString(obs.CanonicalAnalyteNameEn));
        cmd.Parameters.AddWithValue("$raw_name", obs.RawAnalyteName);
        cmd.Parameters.AddWithValue("$matrix", SqliteValueCodec.ToWireEnum(obs.SpecimenMatrix));
        cmd.Parameters.AddWithValue("$fasting", SqliteValueCodec.ToWireEnum(obs.FastingStatus));
        cmd.Parameters.AddWithValue("$methodology", obs.AssayMethodology.HasValue ? SqliteValueCodec.ToWireEnum(obs.AssayMethodology.Value) : DBNull.Value);
        cmd.Parameters.AddWithValue("$comparator", string.IsNullOrWhiteSpace(obs.ValueComparator) ? "=" : obs.ValueComparator);
        cmd.Parameters.AddWithValue("$val_raw", SqliteValueCodec.FormatNullableDecimalAsReal(obs.NumericValueRaw));
        cmd.Parameters.AddWithValue("$raw_unit", SqliteValueCodec.FormatNullableString(obs.RawUnit));
        cmd.Parameters.AddWithValue("$val_canonical", SqliteValueCodec.FormatNullableDecimalAsReal(obs.NumericValueCanonical));
        cmd.Parameters.AddWithValue("$ucum", SqliteValueCodec.FormatNullableString(obs.CanonicalUcumUnit?.Value));
        cmd.Parameters.AddWithValue("$qualitative", SqliteValueCodec.FormatNullableString(obs.QualitativeValue));
        cmd.Parameters.AddWithValue("$lab_low", SqliteValueCodec.FormatNullableDecimalAsReal(obs.LabReferenceRangeLow));
        cmd.Parameters.AddWithValue("$lab_high", SqliteValueCodec.FormatNullableDecimalAsReal(obs.LabReferenceRangeHigh));
        cmd.Parameters.AddWithValue("$lab_raw_text", SqliteValueCodec.FormatNullableString(obs.LabReferenceRangeRawText));
        cmd.Parameters.AddWithValue("$printed_flag", obs.LabPrintedAbnormalFlag.HasValue ? SqliteValueCodec.ToWireEnum(obs.LabPrintedAbnormalFlag.Value) : DBNull.Value);
        cmd.Parameters.AddWithValue("$eval_flag", SqliteValueCodec.ToWireEnum(obs.EvaluatedAbnormalFlag));
        cmd.Parameters.AddWithValue("$eff_low", SqliteValueCodec.FormatNullableDecimalAsReal(obs.EffectiveReferenceRangeLow));
        cmd.Parameters.AddWithValue("$eff_high", SqliteValueCodec.FormatNullableDecimalAsReal(obs.EffectiveReferenceRangeHigh));
        cmd.Parameters.AddWithValue("$range_source", SqliteValueCodec.ToWireEnum(obs.ReferenceRangeSource));
        cmd.Parameters.AddWithValue("$age_days", obs.AgeDaysAtObservation);
        cmd.Parameters.AddWithValue("$clinical_mode", SqliteValueCodec.ToWireEnum(obs.ClinicalModeAtObservation));
        cmd.Parameters.AddWithValue("$confidence", SqliteValueCodec.FormatDecimalAsReal(obs.ExtractionConfidence));
        cmd.Parameters.AddWithValue("$created_utc", SqliteValueCodec.FormatUtc(obs.CreatedAtUtc));
    }

    internal readonly record struct PatientDemographicsPatch(
        DateOnly? DateOfBirth,
        bool ConfirmDateOfBirth,
        SexAtBirth? SexAtBirth,
        IReadOnlyList<string>? KnownAllergies,
        IReadOnlyList<string>? ChronicConditions,
        string? VerifiedNameAlias,
        DateTimeOffset UpdatedAtUtc);

    internal static async Task<PatientProfile> UpdatePatientDemographicsInternalAsync(
        SqliteConnection connection,
        string canonicalPatientId,
        PatientDemographicsPatch patch,
        CancellationToken ct)
    {
        System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
            PatientProfile existing = await ReadPatientByIdInternalAsync(connection, canonicalPatientId, ct, sqliteTx).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Bound patient '{canonicalPatientId}' was not found in medical.db.");

            PatientProfile updated = MergeDemographicsPatch(existing, patch);
            using (SqliteCommand updateCmd = connection.CreateCommand())
            {
                updateCmd.Transaction = sqliteTx;
                updateCmd.CommandText = """
                    UPDATE patients
                    SET sex_at_birth = $sex,
                        date_of_birth = $dob,
                        verified_name_aliases_json = $aliases_json,
                        known_allergies_json = $allergies_json,
                        chronic_conditions_json = $conditions_json,
                        demographics_confirmed = $demographics_confirmed,
                        vault_mutation_seq = vault_mutation_seq + 1,
                        updated_at_utc = $updated_at
                    WHERE patient_id = $patient_id;
                    """;
                updateCmd.Parameters.AddWithValue("$sex", SqliteValueCodec.ToWireEnum(updated.SexAtBirth));
                updateCmd.Parameters.AddWithValue("$dob", SqliteValueCodec.FormatDateOnly(updated.DateOfBirth));
                updateCmd.Parameters.AddWithValue("$aliases_json", SqliteValueCodec.SerializeStringList(updated.VerifiedNameAliases));
                updateCmd.Parameters.AddWithValue("$allergies_json", SqliteValueCodec.SerializeStringList(updated.KnownAllergies));
                updateCmd.Parameters.AddWithValue("$conditions_json", SqliteValueCodec.SerializeStringList(updated.ChronicConditions));
                updateCmd.Parameters.AddWithValue("$demographics_confirmed", updated.IsDemographicsConfirmed ? 1 : 0);
                updateCmd.Parameters.AddWithValue("$updated_at", SqliteValueCodec.FormatUtc(updated.UpdatedAtUtc));
                updateCmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
                await updateCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return updated;
        }
    }

    private static PatientProfile MergeDemographicsPatch(PatientProfile existing, PatientDemographicsPatch patch)
    {
        DateOnly resolvedDob = existing.IsDemographicsConfirmed
            ? existing.DateOfBirth
            : (patch.DateOfBirth ?? existing.DateOfBirth);
        SexAtBirth resolvedSex = patch.SexAtBirth ?? existing.SexAtBirth;
        bool resolvedConfirmed = existing.IsDemographicsConfirmed
            || (patch.DateOfBirth.HasValue && patch.ConfirmDateOfBirth);
        IReadOnlyList<string> resolvedAllergies = patch.KnownAllergies is not null
            ? NormalizeDistinctStringList(patch.KnownAllergies)
            : existing.KnownAllergies;
        IReadOnlyList<string> resolvedConditions = patch.ChronicConditions is not null
            ? NormalizeDistinctStringList(patch.ChronicConditions)
            : existing.ChronicConditions;
        IReadOnlyList<string> resolvedAliases = MergeOptionalNameAlias(existing, patch.VerifiedNameAlias);

        return existing with
        {
            DateOfBirth = resolvedDob,
            SexAtBirth = resolvedSex,
            IsDemographicsConfirmed = resolvedConfirmed,
            VerifiedNameAliases = resolvedAliases,
            KnownAllergies = resolvedAllergies,
            ChronicConditions = resolvedConditions,
            UpdatedAtUtc = patch.UpdatedAtUtc,
        };
    }

    private static IReadOnlyList<string> MergeOptionalNameAlias(PatientProfile existing, string? aliasCandidate)
    {
        if (string.IsNullOrWhiteSpace(aliasCandidate))
        {
            return existing.VerifiedNameAliases;
        }

        string trimmed = aliasCandidate.Trim();
        if (trimmed.Length > 200
            || string.Equals(trimmed, existing.DisplayName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, existing.LegalFullName, StringComparison.OrdinalIgnoreCase)
            || existing.VerifiedNameAliases.Any(a => string.Equals(a, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return existing.VerifiedNameAliases;
        }

        return [.. existing.VerifiedNameAliases, trimmed];
    }

    private static string[] NormalizeDistinctStringList(IReadOnlyList<string> items) =>
        items
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .Select(static s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    internal static async Task<PatientProfile?> ReadPatientByIdInternalAsync(
        SqliteConnection connection,
        string canonicalPatientId,
        CancellationToken ct,
        SqliteTransaction? transaction = null)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = SelectPatientByIdSql;
        cmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapPatient(reader) : null;
        }
    }

    internal static PatientProfile MapPatient(SqliteDataReader reader) =>
        new(
            PatientId: SqliteValueCodec.ReadGuid(reader, 0),
            Relationship: SqliteValueCodec.ParseWireEnum<PatientRelationship>(reader.GetString(1)),
            DisplayName: reader.GetString(2),
            LegalFullName: reader.GetString(3),
            VerifiedNameAliases: SqliteValueCodec.DeserializeStringList(reader.GetString(4)),
            SexAtBirth: SqliteValueCodec.ParseWireEnum<SexAtBirth>(reader.GetString(5)),
            DateOfBirth: SqliteValueCodec.ParseDateOnly(reader.GetString(6)),
            GestationalAgeAtBirthWeeks: SqliteValueCodec.ReadNullableDecimalFromReal(reader, 7),
            KnownAllergies: SqliteValueCodec.DeserializeStringList(reader.GetString(8)),
            ChronicConditions: SqliteValueCodec.DeserializeStringList(reader.GetString(9)),
            IsArchived: reader.GetInt64(10) == 1L,
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(11)),
            UpdatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(12)),
            IsDemographicsConfirmed: reader.GetInt64(13) == 1L);

    internal static async Task<CopilotSessionBinding?> ReadActiveCopilotSessionInternalAsync(
        SqliteConnection connection,
        string canonicalPatientId,
        TopicPurpose purpose,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT session_binding_id, patient_id, session_purpose, copilot_session_id,
                   previous_copilot_session_id, session_state, clinical_mode_snapshot,
                   last_user_language_tag, created_at_utc, last_turn_at_utc, rotated_at_utc, closed_at_utc
            FROM copilot_sessions
            WHERE patient_id = $patient_id
              AND session_purpose = $purpose
              AND session_state = 'active';
            """;
        cmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        cmd.Parameters.AddWithValue("$purpose", SqliteValueCodec.ToWireEnum(purpose));

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapSessionBinding(reader) : null;
        }
    }

    internal static async Task<CopilotSessionBinding> UpsertCopilotSessionInternalAsync(
        SqliteConnection connection,
        string canonicalPatientId,
        TopicPurpose purpose,
        string copilotSessionId,
        ClinicalMode clinicalModeSnapshot,
        string lastUserLanguageTag,
        DateTimeOffset timestampUtc,
        CancellationToken ct)
    {
        System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
            string wirePurpose = SqliteValueCodec.ToWireEnum(purpose);
            await ExecuteSessionBindingUpsertSqlAsync(
                connection,
                sqliteTx,
                canonicalPatientId,
                wirePurpose,
                copilotSessionId,
                SqliteValueCodec.ToWireEnum(clinicalModeSnapshot),
                lastUserLanguageTag,
                timestampUtc,
                ct).ConfigureAwait(false);

            CopilotSessionBinding persisted = await ReloadSessionBindingAsync(connection, sqliteTx, canonicalPatientId, wirePurpose, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return persisted;
        }
    }

    private static async Task ExecuteSessionBindingUpsertSqlAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalPatientId,
        string wirePurpose,
        string copilotSessionId,
        string wireMode,
        string lastUserLanguageTag,
        DateTimeOffset timestampUtc,
        CancellationToken ct)
    {
        using SqliteCommand upsertCmd = connection.CreateCommand();
        upsertCmd.Transaction = transaction;
        upsertCmd.CommandText = """
            INSERT INTO copilot_sessions (
                session_binding_id, patient_id, session_purpose, copilot_session_id,
                previous_copilot_session_id, session_state, clinical_mode_snapshot,
                last_user_language_tag, created_at_utc, last_turn_at_utc, rotated_at_utc, closed_at_utc
            ) VALUES (
                $binding_id, $patient_id, $purpose, $session_id,
                NULL, 'active', $mode,
                $lang, $now, $now, NULL, NULL
            )
            ON CONFLICT(patient_id, session_purpose) DO UPDATE SET
                previous_copilot_session_id = CASE
                    WHEN copilot_sessions.copilot_session_id != excluded.copilot_session_id
                    THEN copilot_sessions.copilot_session_id
                    ELSE copilot_sessions.previous_copilot_session_id
                END,
                rotated_at_utc = CASE
                    WHEN copilot_sessions.copilot_session_id != excluded.copilot_session_id
                    THEN excluded.last_turn_at_utc
                    ELSE copilot_sessions.rotated_at_utc
                END,
                copilot_session_id = excluded.copilot_session_id,
                session_state = 'active',
                clinical_mode_snapshot = excluded.clinical_mode_snapshot,
                last_user_language_tag = excluded.last_user_language_tag,
                last_turn_at_utc = excluded.last_turn_at_utc,
                closed_at_utc = NULL;
            """;
        upsertCmd.Parameters.AddWithValue("$binding_id", UuidV7.FormatCanonical(UuidV7.NewUuidV7(timestampUtc)));
        upsertCmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        upsertCmd.Parameters.AddWithValue("$purpose", wirePurpose);
        upsertCmd.Parameters.AddWithValue("$session_id", copilotSessionId);
        upsertCmd.Parameters.AddWithValue("$mode", wireMode);
        upsertCmd.Parameters.AddWithValue("$lang", lastUserLanguageTag);
        upsertCmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(timestampUtc));
        await upsertCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<CopilotSessionBinding> ReloadSessionBindingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalPatientId,
        string wirePurpose,
        CancellationToken ct)
    {
        using SqliteCommand reloadCmd = connection.CreateCommand();
        reloadCmd.Transaction = transaction;
        reloadCmd.CommandText = """
            SELECT session_binding_id, patient_id, session_purpose, copilot_session_id,
                   previous_copilot_session_id, session_state, clinical_mode_snapshot,
                   last_user_language_tag, created_at_utc, last_turn_at_utc, rotated_at_utc, closed_at_utc
            FROM copilot_sessions
            WHERE patient_id = $patient_id AND session_purpose = $purpose;
            """;
        reloadCmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        reloadCmd.Parameters.AddWithValue("$purpose", wirePurpose);

        SqliteDataReader reader = await reloadCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false)
                ? MapSessionBinding(reader)
                : throw new InvalidOperationException("Persisted CopilotSessionBinding could not be reloaded.");
        }
    }

    private static CopilotSessionBinding MapSessionBinding(SqliteDataReader reader) =>
        new(
            SessionBindingId: SqliteValueCodec.ReadGuid(reader, 0),
            PatientId: SqliteValueCodec.ReadGuid(reader, 1),
            SessionPurpose: SqliteValueCodec.ParseWireEnum<TopicPurpose>(reader.GetString(2)),
            CopilotSessionId: reader.GetString(3),
            PreviousCopilotSessionId: SqliteValueCodec.ReadNullableString(reader, 4),
            SessionState: SqliteValueCodec.ParseWireEnum<CopilotSessionState>(reader.GetString(5)),
            ClinicalModeSnapshot: SqliteValueCodec.ParseWireEnum<ClinicalMode>(reader.GetString(6)),
            LastUserLanguageTag: reader.GetString(7),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(8)),
            LastTurnAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(9)),
            RotatedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 10),
            ClosedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 11));
}
