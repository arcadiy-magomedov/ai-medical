using System.Security.Cryptography;
using System.Text;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Migrations;

/// <summary>
/// Applies forward-only, idempotent SQLite <c>STRICT</c> schema migrations to per-user <c>{DataRoot}/users/{userId}/medical.db</c>
/// (clinical tables, purpose-isolated <c>copilot_sessions</c>, <c>grounding_evidence_cache</c>, and the 4 Personal Trainer tables)
/// as well as standalone <c>{DataRoot}/reference/grounding_cache.db</c> (ADR-002, ADR-003, ADR-007, ADR-009 &amp; ADR-010).
/// </summary>
public static class MedicalVaultSchemaMigrator
{
    /// <summary>
    /// Current medical vault schema migration version (<c>SPEC-09</c>, <c>SPEC-11</c>, <c>SPEC-12</c>, <c>SPEC-14</c>).
    /// </summary>
    public const int CurrentVersion = 4;

    private const int BaselineVersion = 1;
    private const int MigrationV2Version = 2;
    private const int MigrationV3Version = 3;
    private const int MigrationV4Version = 4;
    private const string MigrationNameV1 = "0001_medical_vault_and_trainer_strict_baseline";
    private const string MigrationNameV2 = "0002_conversational_demographics_and_doc_text";
    private const string MigrationNameV3 = "0003_sota_v2_series_steward_and_jobs";
    private const string MigrationNameV4 = "0004_specialist_session_purposes";
    private const string GroundingCacheMigrationNameV1 = "0001_grounding_cache_strict_baseline";

    private const string MigrationV4Sql = """
        DROP TABLE IF EXISTS copilot_sessions_v4;

        CREATE TABLE copilot_sessions_v4 (
            session_binding_id          TEXT NOT NULL PRIMARY KEY
                                        CHECK (length(session_binding_id) = 36 AND session_binding_id = lower(session_binding_id)),
            patient_id                  TEXT NOT NULL,
            session_purpose             TEXT NOT NULL DEFAULT 'clinical'
                                        CHECK (session_purpose IN ('clinical', 'personal_trainer', 'nutritionist', 'diabetologist')),
            copilot_session_id          TEXT NOT NULL UNIQUE
                                        CHECK (length(trim(copilot_session_id)) > 0),
            previous_copilot_session_id TEXT
                                        CHECK (previous_copilot_session_id IS NULL OR length(trim(previous_copilot_session_id)) > 0),
            session_state               TEXT NOT NULL DEFAULT 'active'
                                        CHECK (session_state IN ('active', 'closed')),
            clinical_mode_snapshot      TEXT NOT NULL
                                        CHECK (clinical_mode_snapshot IN ('pediatric', 'adult')),
            last_user_language_tag      TEXT NOT NULL DEFAULT 'en',
            created_at_utc              TEXT NOT NULL,
            last_turn_at_utc            TEXT NOT NULL,
            rotated_at_utc              TEXT,
            closed_at_utc               TEXT,
            UNIQUE (patient_id, session_purpose),
            CHECK (
                (session_state = 'active' AND closed_at_utc IS NULL)
                OR (session_state = 'closed' AND closed_at_utc IS NOT NULL)
            ),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE CASCADE
        ) STRICT;

        INSERT INTO copilot_sessions_v4 (
            session_binding_id, patient_id, session_purpose, copilot_session_id,
            previous_copilot_session_id, session_state, clinical_mode_snapshot,
            last_user_language_tag, created_at_utc, last_turn_at_utc, rotated_at_utc, closed_at_utc
        )
        SELECT
            session_binding_id, patient_id, session_purpose, copilot_session_id,
            previous_copilot_session_id, session_state, clinical_mode_snapshot,
            last_user_language_tag, created_at_utc, last_turn_at_utc, rotated_at_utc, closed_at_utc
        FROM copilot_sessions;

        DROP TABLE copilot_sessions;
        ALTER TABLE copilot_sessions_v4 RENAME TO copilot_sessions;
        """;

    private const string MigrationV2Sql = """
        ALTER TABLE clinical_documents ADD COLUMN extracted_redacted_text TEXT;
        ALTER TABLE patients ADD COLUMN demographics_confirmed INTEGER NOT NULL DEFAULT 1 CHECK (demographics_confirmed IN (0, 1));
        """;

    private const string BootstrapSchemaMigrationsSql = """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version         INTEGER NOT NULL PRIMARY KEY,
            name            TEXT    NOT NULL UNIQUE,
            checksum_sha256 TEXT    NOT NULL CHECK (length(checksum_sha256) = 64),
            applied_at_utc  TEXT    NOT NULL
        ) STRICT;
        """;

    internal const string GroundingCacheTablesSql = """
        CREATE TABLE IF NOT EXISTS grounding_evidence_cache (
            cache_key_sha256_hex   TEXT NOT NULL PRIMARY KEY
                                   CHECK (length(cache_key_sha256_hex) = 64 AND cache_key_sha256_hex NOT GLOB '*[^0-9a-f]*'),
            provider               TEXT NOT NULL
                                   CHECK (length(trim(provider)) > 0),
            raw_payload_sha256_hex TEXT NOT NULL
                                   CHECK (length(raw_payload_sha256_hex) = 64 AND raw_payload_sha256_hex NOT GLOB '*[^0-9a-f]*'),
            fetched_at_utc         TEXT NOT NULL,
            expires_at_utc         TEXT NOT NULL
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_grounding_evidence_cache_expires
            ON grounding_evidence_cache(expires_at_utc);

        CREATE TABLE IF NOT EXISTS grounding_evidence_chunks (
            chunk_id                          TEXT    NOT NULL PRIMARY KEY
                                              CHECK (length(chunk_id) = 36 AND chunk_id = lower(chunk_id)),
            cache_key_sha256_hex              TEXT    NOT NULL,
            chunk_order                       INTEGER NOT NULL CHECK (chunk_order >= 0),
            source_id                         TEXT    NOT NULL
                                              CHECK (length(source_id) = 36 AND source_id = lower(source_id)),
            tier                              TEXT    NOT NULL
                                              CHECK (tier IN (
                                                  'practice_guideline',
                                                  'systematic_review',
                                                  'consensus_monograph',
                                                  'regulatory_label',
                                                  'clinical_reference'
                                              )),
            provider                          TEXT    NOT NULL CHECK (length(trim(provider)) > 0),
            canonical_external_id             TEXT    NOT NULL CHECK (length(trim(canonical_external_id)) > 0),
            title                             TEXT    NOT NULL CHECK (length(trim(title)) > 0),
            publication_year                  INTEGER,
            section_heading                   TEXT,
            verbatim_excerpt                  TEXT    NOT NULL CHECK (length(trim(verbatim_excerpt)) > 0),
            chunk_sha256_hex                  TEXT    NOT NULL
                                              CHECK (length(chunk_sha256_hex) = 64 AND chunk_sha256_hex NOT GLOB '*[^0-9a-f]*'),
            fetched_at_utc                    TEXT    NOT NULL,
            spontaneous_reporting_signal_only INTEGER NOT NULL DEFAULT 0
                                              CHECK (spontaneous_reporting_signal_only IN (0, 1)),
            UNIQUE (cache_key_sha256_hex, chunk_order),
            FOREIGN KEY (cache_key_sha256_hex)
                REFERENCES grounding_evidence_cache(cache_key_sha256_hex) ON DELETE CASCADE
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_grounding_evidence_chunks_cache_key
            ON grounding_evidence_chunks(cache_key_sha256_hex, chunk_order ASC);
        """;

    private const string MigrationV1Sql = """
        CREATE TABLE IF NOT EXISTS patients (
            patient_id                     TEXT    NOT NULL PRIMARY KEY
                                           CHECK (length(patient_id) = 36 AND patient_id = lower(patient_id)),
            relationship                   TEXT    NOT NULL
                                           CHECK (relationship IN ('self', 'child', 'dependant')),
            display_name                   TEXT    NOT NULL
                                           CHECK (length(trim(display_name)) BETWEEN 1 AND 120),
            legal_full_name                TEXT    NOT NULL
                                           CHECK (length(trim(legal_full_name)) BETWEEN 1 AND 200),
            verified_name_aliases_json     TEXT    NOT NULL DEFAULT '[]'
                                           CHECK (json_valid(verified_name_aliases_json) AND json_type(verified_name_aliases_json) = 'array'),
            sex_at_birth                   TEXT    NOT NULL
                                           CHECK (sex_at_birth IN ('female', 'male', 'intersex')),
            date_of_birth                  TEXT    NOT NULL
                                           CHECK (
                                               length(date_of_birth) = 10
                                               AND date_of_birth GLOB '[1-2][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]'
                                               AND date(date_of_birth) IS date_of_birth
                                           ),
            gestational_age_at_birth_weeks REAL
                                           CHECK (
                                               gestational_age_at_birth_weeks IS NULL
                                               OR (gestational_age_at_birth_weeks >= 22.0 AND gestational_age_at_birth_weeks <= 44.0)
                                           ),
            known_allergies_json           TEXT    NOT NULL DEFAULT '[]'
                                           CHECK (json_valid(known_allergies_json) AND json_type(known_allergies_json) = 'array'),
            chronic_conditions_json        TEXT    NOT NULL DEFAULT '[]'
                                           CHECK (json_valid(chronic_conditions_json) AND json_type(chronic_conditions_json) = 'array'),
            is_archived                    INTEGER NOT NULL DEFAULT 0
                                           CHECK (is_archived IN (0, 1)),
            created_at_utc                 TEXT    NOT NULL,
            updated_at_utc                 TEXT    NOT NULL
        ) STRICT;

        CREATE UNIQUE INDEX IF NOT EXISTS ux_patients_single_active_self
            ON patients(relationship)
            WHERE relationship = 'self' AND is_archived = 0;

        CREATE TABLE IF NOT EXISTS document_intake_staging (
            staging_id             TEXT    NOT NULL PRIMARY KEY
                                   CHECK (length(staging_id) = 36 AND staging_id = lower(staging_id)),
            uploaded_in_patient_id TEXT    NOT NULL,
            suggested_patient_id   TEXT,
            blob_id                TEXT    NOT NULL UNIQUE
                                   CHECK (length(blob_id) = 36 AND blob_id = lower(blob_id)),
            blob_relative_path     TEXT    NOT NULL UNIQUE
                                   CHECK (blob_relative_path = 'blobs/' || blob_id || '.enc' AND blob_relative_path NOT LIKE '%..%'),
            blob_encryption_alg    TEXT    NOT NULL DEFAULT 'AES-256-GCM'
                                   CHECK (blob_encryption_alg = 'AES-256-GCM'),
            blob_sha256_hex        TEXT    NOT NULL
                                   CHECK (length(blob_sha256_hex) = 64 AND blob_sha256_hex NOT GLOB '*[^0-9a-f]*'),
            blob_size_bytes        INTEGER NOT NULL CHECK (blob_size_bytes > 0),
            original_filename      TEXT    NOT NULL,
            detected_language_tag  TEXT    NOT NULL,
            extracted_header_name  TEXT,
            extracted_header_dob   TEXT,
            mismatch_reason_code   TEXT    NOT NULL
                                   CHECK (mismatch_reason_code IN (
                                       'sibling_or_self_match',
                                       'dob_mismatch_unknown_person',
                                       'name_variant_same_dob',
                                       'missing_header_identity'
                                   )),
            staged_extraction_json TEXT    NOT NULL
                                   CHECK (json_valid(staged_extraction_json) AND json_type(staged_extraction_json) = 'object'),
            resolution_state       TEXT    NOT NULL DEFAULT 'awaiting_user'
                                   CHECK (resolution_state IN ('awaiting_user', 'committed', 'rerouted', 'discarded', 'expired')),
            created_at_utc         TEXT    NOT NULL,
            expires_at_utc         TEXT    NOT NULL,
            resolved_at_utc        TEXT,
            CHECK (expires_at_utc > created_at_utc),
            FOREIGN KEY (uploaded_in_patient_id) REFERENCES patients(patient_id) ON DELETE CASCADE,
            FOREIGN KEY (suggested_patient_id)   REFERENCES patients(patient_id) ON DELETE SET NULL
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_document_intake_staging_pending
            ON document_intake_staging(resolution_state, expires_at_utc)
            WHERE resolution_state = 'awaiting_user';

        CREATE TABLE IF NOT EXISTS clinical_documents (
            document_id             TEXT    NOT NULL PRIMARY KEY
                                    CHECK (length(document_id) = 36 AND document_id = lower(document_id)),
            patient_id              TEXT    NOT NULL,
            blob_id                 TEXT    NOT NULL UNIQUE
                                    CHECK (length(blob_id) = 36 AND blob_id = lower(blob_id)),
            blob_sha256_hex         TEXT    NOT NULL
                                    CHECK (
                                        length(blob_sha256_hex) = 64
                                        AND blob_sha256_hex = lower(blob_sha256_hex)
                                        AND blob_sha256_hex NOT GLOB '*[^0-9a-f]*'
                                    ),
            blob_relative_path      TEXT    NOT NULL UNIQUE
                                    CHECK (blob_relative_path = 'blobs/' || blob_id || '.enc' AND blob_relative_path NOT LIKE '%..%'),
            blob_encryption_alg     TEXT    NOT NULL DEFAULT 'AES-256-GCM'
                                    CHECK (blob_encryption_alg = 'AES-256-GCM'),
            blob_size_bytes         INTEGER NOT NULL CHECK (blob_size_bytes > 0),
            mime_type               TEXT    NOT NULL DEFAULT 'application/pdf'
                                    CHECK (mime_type IN ('application/pdf', 'image/png', 'image/jpeg', 'image/webp', 'image/tiff')),
            original_filename       TEXT    NOT NULL,
            document_kind           TEXT    NOT NULL
                                    CHECK (document_kind IN (
                                        'lab_report',
                                        'imaging_report',
                                        'discharge_summary',
                                        'specialist_consult',
                                        'prescription_record',
                                        'vaccination_record',
                                        'other'
                                    )),
            verification_state      TEXT    NOT NULL DEFAULT 'verified'
                                    CHECK (verification_state IN ('quarantine', 'verified', 'rejected')),
            language_tag            TEXT    NOT NULL
                                    CHECK (length(language_tag) BETWEEN 2 AND 16),
            source_facility_name    TEXT,
            specimen_or_exam_at_utc TEXT,
            reported_at_utc         TEXT,
            extraction_model_id     TEXT    NOT NULL,
            extraction_confidence   REAL    NOT NULL
                                    CHECK (extraction_confidence >= 0.0 AND extraction_confidence <= 1.0),
            identity_match_mode     TEXT
                                    CHECK (identity_match_mode IS NULL OR identity_match_mode IN (
                                        'exact_match',
                                        'normalized_script_match',
                                        'rerouted_exact_match',
                                        'user_confirmed_name_alias',
                                        'user_confirmed_missing_header'
                                    )),
            extracted_header_name   TEXT,
            extracted_header_dob    TEXT,
            ingested_at_utc         TEXT    NOT NULL,
            CHECK (verification_state != 'verified' OR identity_match_mode IS NOT NULL),
            UNIQUE (patient_id, blob_sha256_hex),
            UNIQUE (patient_id, document_id),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_clinical_documents_patient_time
            ON clinical_documents(patient_id, specimen_or_exam_at_utc DESC, ingested_at_utc DESC);

        CREATE TABLE IF NOT EXISTS anthropometrics_timeseries (
            measurement_id        TEXT    NOT NULL PRIMARY KEY
                                  CHECK (length(measurement_id) = 36 AND measurement_id = lower(measurement_id)),
            patient_id            TEXT    NOT NULL,
            measured_at_utc       TEXT    NOT NULL,
            weight_kg             REAL    CHECK (weight_kg IS NULL OR (weight_kg >= 0.3 AND weight_kg <= 450.0)),
            height_cm             REAL    CHECK (height_cm IS NULL OR (height_cm >= 20.0 AND height_cm <= 260.0)),
            height_method         TEXT    CHECK (height_method IS NULL OR height_method IN ('standing_stature', 'recumbent_length')),
            bmi_kg_m2             REAL    CHECK (bmi_kg_m2 IS NULL OR (bmi_kg_m2 >= 5.0 AND bmi_kg_m2 <= 150.0)),
            head_circumference_cm REAL    CHECK (head_circumference_cm IS NULL OR (head_circumference_cm >= 15.0 AND head_circumference_cm <= 75.0)),
            waist_cm              REAL    CHECK (waist_cm IS NULL OR (waist_cm >= 20.0 AND waist_cm <= 250.0)),
            systolic_bp_mmhg      INTEGER CHECK (systolic_bp_mmhg IS NULL OR (systolic_bp_mmhg >= 35 AND systolic_bp_mmhg <= 300)),
            diastolic_bp_mmhg     INTEGER CHECK (diastolic_bp_mmhg IS NULL OR (diastolic_bp_mmhg >= 15 AND diastolic_bp_mmhg <= 200)),
            heart_rate_bpm        INTEGER CHECK (heart_rate_bpm IS NULL OR (heart_rate_bpm >= 20 AND heart_rate_bpm <= 300)),
            source_kind           TEXT    NOT NULL DEFAULT 'user_reported'
                                  CHECK (source_kind IN ('user_reported', 'clinical_document')),
            source_document_id    TEXT,
            notes                 TEXT,
            recorded_at_utc       TEXT    NOT NULL,
            CHECK (
                weight_kg IS NOT NULL
                OR height_cm IS NOT NULL
                OR head_circumference_cm IS NOT NULL
                OR waist_cm IS NOT NULL
                OR systolic_bp_mmhg IS NOT NULL
                OR heart_rate_bpm IS NOT NULL
            ),
            CHECK (
                (systolic_bp_mmhg IS NULL AND diastolic_bp_mmhg IS NULL)
                OR (systolic_bp_mmhg IS NOT NULL AND diastolic_bp_mmhg IS NOT NULL AND systolic_bp_mmhg > diastolic_bp_mmhg)
            ),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
            FOREIGN KEY (patient_id, source_document_id)
                REFERENCES clinical_documents(patient_id, document_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_anthro_patient_measured
            ON anthropometrics_timeseries(patient_id, measured_at_utc DESC);

        CREATE INDEX IF NOT EXISTS ix_anthro_patient_height_lookup
            ON anthropometrics_timeseries(patient_id, measured_at_utc DESC)
            WHERE height_cm IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_anthro_patient_weight_lookup
            ON anthropometrics_timeseries(patient_id, measured_at_utc DESC)
            WHERE weight_kg IS NOT NULL;

        CREATE TABLE IF NOT EXISTS lab_observations (
            observation_id            TEXT    NOT NULL PRIMARY KEY
                                      CHECK (length(observation_id) = 36 AND observation_id = lower(observation_id)),
            patient_id                TEXT    NOT NULL,
            document_id               TEXT,
            specimen_collected_at_utc TEXT    NOT NULL,
            specimen_time_precision   TEXT    NOT NULL DEFAULT 'exact_timestamp'
                                      CHECK (specimen_time_precision IN ('exact_timestamp', 'date_only')),
            loinc_code                TEXT
                                      CHECK (loinc_code IS NULL OR loinc_code GLOB '[0-9]*-[0-9]'),
            loinc_mapping_status      TEXT    NOT NULL
                                      CHECK (loinc_mapping_status IN ('canonical', 'provisional', 'unmapped_local')),
            canonical_analyte_name_en TEXT,
            raw_analyte_name          TEXT    NOT NULL CHECK (length(trim(raw_analyte_name)) > 0),
            specimen_matrix           TEXT    NOT NULL DEFAULT 'serum_or_plasma'
                                      CHECK (specimen_matrix IN (
                                          'serum_or_plasma',
                                          'whole_blood',
                                          'venous_blood',
                                          'capillary_blood',
                                          'urine_spot',
                                          'urine_24h',
                                          'stool',
                                          'saliva',
                                          'csf',
                                          'swab',
                                          'other'
                                      )),
            fasting_status            TEXT    NOT NULL DEFAULT 'unknown'
                                      CHECK (fasting_status IN ('fasting', 'non_fasting', 'unknown')),
            assay_methodology         TEXT
                                      CHECK (assay_methodology IS NULL OR assay_methodology IN (
                                          'immunoassay',
                                          'lc_ms_ms',
                                          'enzymatic',
                                          'jaffe_creatinine',
                                          'ion_selective_electrode',
                                          'flow_cytometry',
                                          'pcr_naat',
                                          'other'
                                      )),
            value_comparator          TEXT    NOT NULL DEFAULT '='
                                      CHECK (value_comparator IN ('=', '<', '<=', '>', '>=')),
            numeric_value_raw         REAL,
            raw_unit                  TEXT,
            numeric_value_canonical   REAL,
            canonical_ucum_unit       TEXT,
            qualitative_value         TEXT,
            lab_ref_range_low         REAL,
            lab_ref_range_high        REAL,
            lab_ref_range_raw_text    TEXT,
            lab_printed_abnormal_flag TEXT
                                      CHECK (lab_printed_abnormal_flag IS NULL OR lab_printed_abnormal_flag IN ('N', 'L', 'LL', 'H', 'HH', 'A', 'INDETERMINATE')),
            evaluated_abnormal_flag   TEXT    NOT NULL
                                      CHECK (evaluated_abnormal_flag IN ('N', 'L', 'LL', 'H', 'HH', 'A', 'INDETERMINATE')),
            effective_ref_range_low   REAL,
            effective_ref_range_high  REAL,
            ref_range_source          TEXT    NOT NULL
                                      CHECK (ref_range_source IN (
                                          'lab_printed',
                                          'pediatric_age_sex_fallback',
                                          'adult_sex_fallback',
                                          'qualitative_or_unbounded'
                                      )),
            age_days_at_observation   INTEGER NOT NULL CHECK (age_days_at_observation >= 0),
            clinical_mode_at_obs      TEXT    NOT NULL CHECK (clinical_mode_at_obs IN ('pediatric', 'adult')),
            extraction_confidence     REAL    NOT NULL CHECK (extraction_confidence >= 0.0 AND extraction_confidence <= 1.0),
            created_at_utc            TEXT    NOT NULL,
            CHECK (
                (numeric_value_canonical IS NOT NULL AND canonical_ucum_unit IS NOT NULL)
                OR qualitative_value IS NOT NULL
            ),
            CHECK (
                lab_ref_range_low IS NULL
                OR lab_ref_range_high IS NULL
                OR lab_ref_range_low <= lab_ref_range_high
            ),
            CHECK (
                effective_ref_range_low IS NULL
                OR effective_ref_range_high IS NULL
                OR effective_ref_range_low <= effective_ref_range_high
            ),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
            FOREIGN KEY (patient_id, document_id)
                REFERENCES clinical_documents(patient_id, document_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_lab_obs_patient_loinc_time
            ON lab_observations(patient_id, loinc_code, canonical_ucum_unit, specimen_collected_at_utc ASC)
            WHERE loinc_code IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_lab_obs_patient_specimen_time
            ON lab_observations(patient_id, specimen_collected_at_utc DESC);

        CREATE INDEX IF NOT EXISTS ix_lab_obs_document
            ON lab_observations(patient_id, document_id)
            WHERE document_id IS NOT NULL;

        CREATE TABLE IF NOT EXISTS medications_and_supplements (
            regimen_id                 TEXT NOT NULL PRIMARY KEY
                                       CHECK (length(regimen_id) = 36 AND regimen_id = lower(regimen_id)),
            patient_id                 TEXT NOT NULL,
            item_category              TEXT NOT NULL
                                       CHECK (item_category IN (
                                           'prescription_medication',
                                           'otc_medication',
                                           'supplement',
                                           'herbal',
                                           'biologic_or_vaccine'
                                       )),
            rxnorm_rxcui               TEXT
                                       CHECK (rxnorm_rxcui IS NULL OR (length(rxnorm_rxcui) >= 1 AND rxnorm_rxcui NOT GLOB '*[^0-9]*')),
            unii_or_atc_code           TEXT,
            canonical_name_en          TEXT NOT NULL CHECK (length(trim(canonical_name_en)) > 0),
            raw_display_name           TEXT NOT NULL CHECK (length(trim(raw_display_name)) > 0),
            single_dose_amount         REAL CHECK (single_dose_amount IS NULL OR single_dose_amount > 0.0),
            dose_ucum_unit             TEXT,
            concentration_mg_per_ml    REAL CHECK (concentration_mg_per_ml IS NULL OR concentration_mg_per_ml > 0.0),
            administration_route       TEXT NOT NULL DEFAULT 'oral'
                                       CHECK (administration_route IN (
                                           'oral', 'sublingual', 'topical', 'inhaled', 'nasal',
                                           'ophthalmic', 'otic', 'rectal', 'subcutaneous',
                                           'intramuscular', 'intravenous', 'transdermal', 'other'
                                       )),
            schedule_code              TEXT NOT NULL CHECK (length(trim(schedule_code)) > 0),
            doses_per_day_typical      REAL CHECK (doses_per_day_typical IS NULL OR (doses_per_day_typical >= 0.0 AND doses_per_day_typical <= 24.0)),
            schedule_notes_raw         TEXT,
            active_from_utc            TEXT NOT NULL,
            active_until_utc           TEXT,
            last_dose_at_utc           TEXT,
            washout_half_life_hours    REAL CHECK (washout_half_life_hours IS NULL OR washout_half_life_hours > 0.0),
            washout_window_hours       REAL NOT NULL DEFAULT 0.0
                                       CHECK (washout_window_hours >= 0.0),
            washout_until_utc          TEXT,
            lab_interference_tags_json TEXT NOT NULL DEFAULT '[]'
                                       CHECK (json_valid(lab_interference_tags_json) AND json_type(lab_interference_tags_json) = 'array'),
            source_document_id         TEXT,
            created_at_utc             TEXT NOT NULL,
            updated_at_utc             TEXT NOT NULL,
            UNIQUE (patient_id, regimen_id),
            CHECK (active_until_utc IS NULL OR active_until_utc >= active_from_utc),
            CHECK (washout_until_utc IS NULL OR active_until_utc IS NULL OR washout_until_utc >= active_until_utc),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
            FOREIGN KEY (patient_id, source_document_id)
                REFERENCES clinical_documents(patient_id, document_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_meds_patient_timeline
            ON medications_and_supplements(patient_id, active_from_utc, washout_until_utc);

        CREATE TABLE IF NOT EXISTS dietary_and_trigger_exposures (
            exposure_id         TEXT NOT NULL PRIMARY KEY
                                CHECK (length(exposure_id) = 36 AND exposure_id = lower(exposure_id)),
            patient_id          TEXT NOT NULL,
            occurred_at_utc     TEXT NOT NULL,
            exposure_category   TEXT NOT NULL
                                CHECK (exposure_category IN ('meal_or_food', 'allergen_suspect', 'hydration', 'exercise', 'illness_fever', 'other')),
            canonical_tags_json TEXT NOT NULL DEFAULT '[]'
                                CHECK (json_valid(canonical_tags_json) AND json_type(canonical_tags_json) = 'array'),
            raw_description     TEXT NOT NULL CHECK (length(trim(raw_description)) > 0),
            recorded_at_utc     TEXT NOT NULL,
            UNIQUE (patient_id, exposure_id),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_exposures_patient_time
            ON dietary_and_trigger_exposures(patient_id, occurred_at_utc DESC);

        CREATE TABLE IF NOT EXISTS symptom_episodes (
            episode_id           TEXT    NOT NULL PRIMARY KEY
                                 CHECK (length(episode_id) = 36 AND episode_id = lower(episode_id)),
            patient_id           TEXT    NOT NULL,
            symptom_canonical_en TEXT    NOT NULL CHECK (length(trim(symptom_canonical_en)) > 0),
            symptom_raw_text     TEXT    NOT NULL CHECK (length(trim(symptom_raw_text)) > 0),
            body_system          TEXT    NOT NULL
                                 CHECK (body_system IN (
                                     'gastrointestinal', 'dermatologic', 'neurologic', 'respiratory',
                                     'cardiovascular', 'musculoskeletal', 'constitutional',
                                     'endocrine_metabolic', 'genitourinary', 'ent_ophthalmic',
                                     'behavioral_sleep', 'other'
                                 )),
            severity_1_to_10     INTEGER CHECK (severity_1_to_10 IS NULL OR (severity_1_to_10 BETWEEN 1 AND 10)),
            onset_at_utc         TEXT    NOT NULL,
            resolved_at_utc      TEXT,
            red_flag_screened    INTEGER NOT NULL DEFAULT 0 CHECK (red_flag_screened IN (0, 1)),
            context_tags_json    TEXT    NOT NULL DEFAULT '[]'
                                 CHECK (json_valid(context_tags_json) AND json_type(context_tags_json) = 'array'),
            linked_regimen_id    TEXT,
            linked_exposure_id   TEXT,
            notes                TEXT,
            recorded_at_utc      TEXT    NOT NULL,
            CHECK (resolved_at_utc IS NULL OR resolved_at_utc >= onset_at_utc),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
            FOREIGN KEY (patient_id, linked_regimen_id)
                REFERENCES medications_and_supplements(patient_id, regimen_id) ON DELETE SET NULL,
            FOREIGN KEY (patient_id, linked_exposure_id)
                REFERENCES dietary_and_trigger_exposures(patient_id, exposure_id) ON DELETE SET NULL
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_symptom_episodes_patient_onset
            ON symptom_episodes(patient_id, onset_at_utc DESC);

        CREATE INDEX IF NOT EXISTS ix_symptom_episodes_patient_system
            ON symptom_episodes(patient_id, body_system, onset_at_utc DESC);

        CREATE TABLE IF NOT EXISTS copilot_sessions (
            session_binding_id          TEXT NOT NULL PRIMARY KEY
                                        CHECK (length(session_binding_id) = 36 AND session_binding_id = lower(session_binding_id)),
            patient_id                  TEXT NOT NULL,
            session_purpose             TEXT NOT NULL DEFAULT 'clinical'
                                        CHECK (session_purpose IN ('clinical', 'personal_trainer')),
            copilot_session_id          TEXT NOT NULL UNIQUE
                                        CHECK (length(trim(copilot_session_id)) > 0),
            previous_copilot_session_id TEXT
                                        CHECK (previous_copilot_session_id IS NULL OR length(trim(previous_copilot_session_id)) > 0),
            session_state               TEXT NOT NULL DEFAULT 'active'
                                        CHECK (session_state IN ('active', 'closed')),
            clinical_mode_snapshot      TEXT NOT NULL
                                        CHECK (clinical_mode_snapshot IN ('pediatric', 'adult')),
            last_user_language_tag      TEXT NOT NULL DEFAULT 'en',
            created_at_utc              TEXT NOT NULL,
            last_turn_at_utc            TEXT NOT NULL,
            rotated_at_utc              TEXT,
            closed_at_utc               TEXT,
            UNIQUE (patient_id, session_purpose),
            CHECK (
                (session_state = 'active' AND closed_at_utc IS NULL)
                OR (session_state = 'closed' AND closed_at_utc IS NOT NULL)
            ),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE CASCADE
        ) STRICT;

        CREATE TABLE IF NOT EXISTS training_goals (
            goal_id                  TEXT    NOT NULL PRIMARY KEY
                                     CHECK (length(goal_id) = 36 AND goal_id = lower(goal_id)),
            patient_id               TEXT    NOT NULL,
            goal_type                TEXT    NOT NULL
                                     CHECK (goal_type IN (
                                         'hypertrophy',
                                         'weight_gain_hypertrophy',
                                         'strength',
                                         'fat_loss',
                                         'body_recomposition',
                                         'endurance',
                                         'rehab_mobility',
                                         'general_fitness'
                                     )),
            target_summary           TEXT    NOT NULL
                                     CHECK (length(trim(target_summary)) BETWEEN 1 AND 500),
            target_weight_kg         REAL    CHECK (target_weight_kg IS NULL OR (target_weight_kg > 0.0 AND target_weight_kg <= 450.0)),
            days_per_week            INTEGER NOT NULL CHECK (days_per_week BETWEEN 1 AND 7),
            session_minutes          INTEGER NOT NULL CHECK (session_minutes BETWEEN 15 AND 240),
            available_equipment_json TEXT    NOT NULL DEFAULT '[]'
                                     CHECK (json_valid(available_equipment_json) AND json_type(available_equipment_json) = 'array'),
            status                   TEXT    NOT NULL DEFAULT 'active'
                                     CHECK (status IN ('active', 'achieved', 'archived')),
            created_at_utc           TEXT    NOT NULL,
            updated_at_utc           TEXT    NOT NULL,
            UNIQUE (patient_id, goal_id),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_training_goals_patient_status
            ON training_goals(patient_id, status, updated_at_utc DESC);

        CREATE TABLE IF NOT EXISTS training_routines (
            routine_id                        TEXT    NOT NULL PRIMARY KEY
                                              CHECK (length(routine_id) = 36 AND routine_id = lower(routine_id)),
            patient_id                        TEXT    NOT NULL,
            goal_id                           TEXT    NOT NULL,
            title                             TEXT    NOT NULL
                                              CHECK (length(trim(title)) BETWEEN 1 AND 200),
            based_on_diary_through_utc        TEXT    NOT NULL,
            analyzed_session_count            INTEGER NOT NULL CHECK (analyzed_session_count >= 0),
            medical_constraints_snapshot_json TEXT    NOT NULL
                                              CHECK (
                                                  json_valid(medical_constraints_snapshot_json)
                                                  AND json_type(medical_constraints_snapshot_json) = 'object'
                                              ),
            prescribed_plan_json              TEXT    NOT NULL
                                              CHECK (
                                                  json_valid(prescribed_plan_json)
                                                  AND json_type(prescribed_plan_json) = 'object'
                                              ),
            status                            TEXT    NOT NULL DEFAULT 'active'
                                              CHECK (status IN ('active', 'superseded', 'archived')),
            created_at_utc                    TEXT    NOT NULL,
            UNIQUE (patient_id, routine_id),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
            FOREIGN KEY (patient_id, goal_id)
                REFERENCES training_goals(patient_id, goal_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE UNIQUE INDEX IF NOT EXISTS ux_training_routines_single_active
            ON training_routines(patient_id)
            WHERE status = 'active';

        CREATE INDEX IF NOT EXISTS ix_training_routines_patient_created
            ON training_routines(patient_id, created_at_utc DESC);

        CREATE TABLE IF NOT EXISTS workout_sessions (
            workout_session_id  TEXT    NOT NULL PRIMARY KEY
                                CHECK (length(workout_session_id) = 36 AND workout_session_id = lower(workout_session_id)),
            patient_id          TEXT    NOT NULL,
            routine_id          TEXT,
            performed_at_utc    TEXT    NOT NULL,
            duration_minutes    INTEGER CHECK (duration_minutes IS NULL OR (duration_minutes BETWEEN 1 AND 720)),
            perceived_readiness INTEGER CHECK (perceived_readiness IS NULL OR (perceived_readiness BETWEEN 1 AND 10)),
            session_rpe         INTEGER CHECK (session_rpe IS NULL OR (session_rpe BETWEEN 1 AND 10)),
            bodyweight_kg       REAL    CHECK (bodyweight_kg IS NULL OR (bodyweight_kg >= 0.3 AND bodyweight_kg <= 450.0)),
            raw_user_feedback   TEXT    NOT NULL
                                CHECK (length(trim(raw_user_feedback)) > 0),
            notes               TEXT,
            created_at_utc      TEXT    NOT NULL,
            UNIQUE (patient_id, workout_session_id),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
            FOREIGN KEY (patient_id, routine_id)
                REFERENCES training_routines(patient_id, routine_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_workout_sessions_patient_performed
            ON workout_sessions(patient_id, performed_at_utc DESC);

        CREATE INDEX IF NOT EXISTS ix_workout_sessions_patient_routine
            ON workout_sessions(patient_id, routine_id, performed_at_utc DESC)
            WHERE routine_id IS NOT NULL;

        CREATE TABLE IF NOT EXISTS workout_sets (
            workout_set_id        TEXT    NOT NULL PRIMARY KEY
                                  CHECK (length(workout_set_id) = 36 AND workout_set_id = lower(workout_set_id)),
            workout_session_id    TEXT    NOT NULL,
            patient_id            TEXT    NOT NULL,
            set_order             INTEGER NOT NULL CHECK (set_order >= 1),
            exercise_code         TEXT    NOT NULL
                                  CHECK (
                                      length(exercise_code) BETWEEN 2 AND 80
                                      AND exercise_code GLOB '[a-z0-9_]*'
                                      AND exercise_code NOT GLOB '_*'
                                      AND exercise_code NOT GLOB '*_'
                                  ),
            exercise_display_name TEXT    NOT NULL
                                  CHECK (length(trim(exercise_display_name)) > 0),
            movement_pattern      TEXT    NOT NULL
                                  CHECK (movement_pattern IN (
                                      'hinge',
                                      'squat',
                                      'horizontal_push',
                                      'horizontal_pull',
                                      'vertical_push',
                                      'vertical_pull',
                                      'lunge_single_leg',
                                      'carry',
                                      'core',
                                      'isolation',
                                      'cardio',
                                      'mobility'
                                  )),
            is_unilateral         INTEGER NOT NULL DEFAULT 0
                                  CHECK (is_unilateral IN (0, 1)),
            reps                  INTEGER NOT NULL CHECK (reps >= 0 AND reps <= 1000),
            load_kg               REAL    CHECK (load_kg IS NULL OR (load_kg >= 0.0 AND load_kg <= 1000.0)),
            duration_seconds      INTEGER CHECK (duration_seconds IS NULL OR (duration_seconds > 0 AND duration_seconds <= 86400)),
            distance_meters       REAL    CHECK (distance_meters IS NULL OR (distance_meters > 0.0 AND distance_meters <= 250000.0)),
            rir                   INTEGER CHECK (rir IS NULL OR (rir BETWEEN 0 AND 10)),
            rpe                   REAL    CHECK (rpe IS NULL OR (rpe >= 1.0 AND rpe <= 10.0)),
            pain_flag             INTEGER NOT NULL DEFAULT 0
                                  CHECK (pain_flag IN (0, 1)),
            pain_location         TEXT NULL,
            pain_severity         INTEGER NULL
                                  CHECK (pain_severity IS NULL OR pain_severity BETWEEN 1 AND 10),
            pain_notes            TEXT NULL,
            UNIQUE (workout_session_id, set_order),
            CHECK (reps > 0 OR duration_seconds IS NOT NULL OR distance_meters IS NOT NULL),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
            FOREIGN KEY (patient_id, workout_session_id)
                REFERENCES workout_sessions(patient_id, workout_session_id) ON DELETE CASCADE
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_workout_sets_patient_exercise_session
            ON workout_sets(patient_id, exercise_code, is_unilateral, workout_session_id, set_order);

        CREATE INDEX IF NOT EXISTS ix_workout_sets_patient_session_order
            ON workout_sets(patient_id, workout_session_id, set_order);

        CREATE INDEX IF NOT EXISTS ix_workout_sets_patient_pattern_session
            ON workout_sets(patient_id, movement_pattern, workout_session_id);

        CREATE INDEX IF NOT EXISTS ix_workout_sets_patient_pain
            ON workout_sets(patient_id, exercise_code, movement_pattern, workout_session_id)
            WHERE pain_flag = 1;

        CREATE VIEW IF NOT EXISTS v_patient_clinical_timeline AS
        SELECT
            patient_id,
            specimen_collected_at_utc AS event_at_utc,
            specimen_collected_at_utc AS window_end_utc,
            'lab_observation'         AS event_kind,
            observation_id            AS entity_id,
            coalesce(canonical_analyte_name_en, raw_analyte_name) AS summary_en,
            evaluated_abnormal_flag   AS qualifier
        FROM lab_observations
        UNION ALL
        SELECT
            patient_id,
            active_from_utc           AS event_at_utc,
            washout_until_utc         AS window_end_utc,
            item_category             AS event_kind,
            regimen_id                AS entity_id,
            canonical_name_en         AS summary_en,
            schedule_code             AS qualifier
        FROM medications_and_supplements
        UNION ALL
        SELECT
            patient_id,
            occurred_at_utc           AS event_at_utc,
            occurred_at_utc           AS window_end_utc,
            'diet_or_trigger'         AS event_kind,
            exposure_id               AS entity_id,
            raw_description           AS summary_en,
            exposure_category         AS qualifier
        FROM dietary_and_trigger_exposures
        UNION ALL
        SELECT
            patient_id,
            onset_at_utc              AS event_at_utc,
            resolved_at_utc           AS window_end_utc,
            'symptom_episode'         AS event_kind,
            episode_id                AS entity_id,
            symptom_canonical_en      AS summary_en,
            body_system               AS qualifier
        FROM symptom_episodes
        UNION ALL
        SELECT
            patient_id,
            performed_at_utc          AS event_at_utc,
            performed_at_utc          AS window_end_utc,
            'workout_session'         AS event_kind,
            workout_session_id        AS entity_id,
            raw_user_feedback         AS summary_en,
            CASE
                WHEN session_rpe IS NOT NULL THEN 'rpe_' || CAST(session_rpe AS TEXT)
                ELSE 'logged'
            END                       AS qualifier
        FROM workout_sessions;
        """;

    /// <summary>
    /// Provisions <c>{DataRoot}/users/{userId}/</c> + <c>blobs/</c> and applies all <c>STRICT</c> migrations to <c>medical.db</c> without inserting placeholder patients.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous provisioning and migration operation.</returns>
    public static async Task ProvisionAndMigrateUserVaultAsync(
        Guid userId,
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        connectionFactory.KeyManager.ProvisionUserVaultDirectories(userId);
        SqliteConnection connection = await connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            await MigrateAsync(connection, timeProvider, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Provisions <c>{DataRoot}/users/{userId}/</c> + <c>blobs/</c> and applies all <c>STRICT</c> migrations to <c>medical.db</c>
    /// bound to the specified per-account <paramref name="accountKdfSalt"/> without inserting placeholder patients.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <param name="accountKdfSalt">Per-account 32-byte KDF salt stored in <c>control.db.accounts.vault_kdf_salt</c>.</param>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous provisioning and migration operation.</returns>
    public static async Task ProvisionAndMigrateUserVaultAsync(
        Guid userId,
        ReadOnlyMemory<byte> accountKdfSalt,
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        connectionFactory.KeyManager.ProvisionUserVaultDirectories(userId);
        SqliteConnection connection = await connectionFactory.OpenMedicalVaultConnectionAsync(userId, accountKdfSalt, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            await MigrateAsync(connection, timeProvider, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Applies all pending medical vault <c>STRICT</c> schema migrations (including <c>grounding_evidence_cache</c>, Personal Trainer tables,
    /// conversational demographics confirmation, and redacted clinical document text) idempotently.
    /// </summary>
    /// <param name="connection">Open SQLCipher connection to <c>medical.db</c>.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous migration operation.</returns>
    public static async Task MigrateAsync(
        SqliteConnection connection,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(timeProvider);

        await ApplyBaselineMigrationInternalAsync(
            connection,
            includeMedicalTables: true,
            MigrationNameV1,
            timeProvider,
            ct).ConfigureAwait(false);

        await ApplyMigrationV2InternalAsync(connection, timeProvider, ct).ConfigureAwait(false);
        await ApplyMigrationV3InternalAsync(connection, timeProvider, ct).ConfigureAwait(false);
        await ApplyMigrationV4InternalAsync(connection, timeProvider, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the <c>STRICT</c> <c>grounding_evidence_cache</c> schema to a dedicated <c>{DataRoot}/reference/grounding_cache.db</c> connection idempotently.
    /// </summary>
    /// <param name="connection">Open SQLCipher connection to <c>grounding_cache.db</c>.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous migration operation.</returns>
    public static Task MigrateGroundingCacheAsync(
        SqliteConnection connection,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(timeProvider);

        return ApplyBaselineMigrationInternalAsync(
            connection,
            includeMedicalTables: false,
            GroundingCacheMigrationNameV1,
            timeProvider,
            ct);
    }

    private static async Task ApplyBaselineMigrationInternalAsync(
        SqliteConnection connection,
        bool includeMedicalTables,
        string migrationName,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        using (SqliteCommand bootstrap = connection.CreateCommand())
        {
            bootstrap.CommandText = BootstrapSchemaMigrationsSql;
            await bootstrap.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        string checksumPayload = includeMedicalTables
            ? string.Concat(MigrationV1Sql, "\n", GroundingCacheTablesSql)
            : GroundingCacheTablesSql;
        string expectedChecksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(checksumPayload)));

        if (await IsMigrationVersionAlreadyAppliedAsync(connection, BaselineVersion, migrationName, expectedChecksum, ct).ConfigureAwait(false))
        {
            return;
        }

        await ExecuteBaselineMigrationTransactionAsync(connection, includeMedicalTables, migrationName, expectedChecksum, timeProvider, ct).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV2InternalAsync(
        SqliteConnection connection,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        string expectedChecksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(MigrationV2Sql)));
        if (await IsMigrationVersionAlreadyAppliedAsync(connection, MigrationV2Version, MigrationNameV2, expectedChecksum, ct).ConfigureAwait(false))
        {
            return;
        }

        System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
            if (!await TableHasColumnAsync(connection, sqliteTx, "clinical_documents", "extracted_redacted_text", ct).ConfigureAwait(false))
            {
                using SqliteCommand alterDocs = connection.CreateCommand();
                alterDocs.Transaction = sqliteTx;
                alterDocs.CommandText = "ALTER TABLE clinical_documents ADD COLUMN extracted_redacted_text TEXT;";
                await alterDocs.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            if (!await TableHasColumnAsync(connection, sqliteTx, "patients", "demographics_confirmed", ct).ConfigureAwait(false))
            {
                using SqliteCommand alterPatients = connection.CreateCommand();
                alterPatients.Transaction = sqliteTx;
                alterPatients.CommandText = "ALTER TABLE patients ADD COLUMN demographics_confirmed INTEGER NOT NULL DEFAULT 1 CHECK (demographics_confirmed IN (0, 1));";
                await alterPatients.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using (SqliteCommand recordCmd = connection.CreateCommand())
            {
                recordCmd.Transaction = sqliteTx;
                recordCmd.CommandText = """
                    INSERT INTO schema_migrations (version, name, checksum_sha256, applied_at_utc)
                    VALUES ($version, $name, $checksum, $applied_at);
                    """;
                recordCmd.Parameters.AddWithValue("$version", MigrationV2Version);
                recordCmd.Parameters.AddWithValue("$name", MigrationNameV2);
                recordCmd.Parameters.AddWithValue("$checksum", expectedChecksum);
                recordCmd.Parameters.AddWithValue("$applied_at", SqliteValueCodec.FormatUtc(timeProvider.GetUtcNow()));
                await recordCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task ApplyMigrationV3InternalAsync(
        SqliteConnection connection,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        string expectedChecksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(MedicalVaultSchemaV3Sql.DdlSql)));
        if (await IsMigrationVersionAlreadyAppliedAsync(connection, MigrationV3Version, MigrationNameV3, expectedChecksum, ct).ConfigureAwait(false))
        {
            return;
        }

        System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
            if (!await TableHasColumnAsync(connection, sqliteTx, "patients", "vault_mutation_seq", ct).ConfigureAwait(false))
            {
                using SqliteCommand alterPatients = connection.CreateCommand();
                alterPatients.Transaction = sqliteTx;
                alterPatients.CommandText = "ALTER TABLE patients ADD COLUMN vault_mutation_seq INTEGER NOT NULL DEFAULT 1 CHECK (vault_mutation_seq >= 1);";
                await alterPatients.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using (SqliteCommand ddlCmd = connection.CreateCommand())
            {
                ddlCmd.Transaction = sqliteTx;
                ddlCmd.CommandText = MedicalVaultSchemaV3Sql.DdlSql;
                await ddlCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using (SqliteCommand recordCmd = connection.CreateCommand())
            {
                recordCmd.Transaction = sqliteTx;
                recordCmd.CommandText = """
                    INSERT INTO schema_migrations (version, name, checksum_sha256, applied_at_utc)
                    VALUES ($version, $name, $checksum, $applied_at);
                    """;
                recordCmd.Parameters.AddWithValue("$version", MigrationV3Version);
                recordCmd.Parameters.AddWithValue("$name", MigrationNameV3);
                recordCmd.Parameters.AddWithValue("$checksum", expectedChecksum);
                recordCmd.Parameters.AddWithValue("$applied_at", SqliteValueCodec.FormatUtc(timeProvider.GetUtcNow()));
                await recordCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task ApplyMigrationV4InternalAsync(
        SqliteConnection connection,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        string expectedChecksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(MigrationV4Sql)));
        if (await IsMigrationVersionAlreadyAppliedAsync(connection, MigrationV4Version, MigrationNameV4, expectedChecksum, ct).ConfigureAwait(false))
        {
            return;
        }

        System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
            using (SqliteCommand ddlCmd = connection.CreateCommand())
            {
                ddlCmd.Transaction = sqliteTx;
                ddlCmd.CommandText = MigrationV4Sql;
                await ddlCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using (SqliteCommand recordCmd = connection.CreateCommand())
            {
                recordCmd.Transaction = sqliteTx;
                recordCmd.CommandText = """
                    INSERT INTO schema_migrations (version, name, checksum_sha256, applied_at_utc)
                    VALUES ($version, $name, $checksum, $applied_at);
                    """;
                recordCmd.Parameters.AddWithValue("$version", MigrationV4Version);
                recordCmd.Parameters.AddWithValue("$name", MigrationNameV4);
                recordCmd.Parameters.AddWithValue("$checksum", expectedChecksum);
                recordCmd.Parameters.AddWithValue("$applied_at", SqliteValueCodec.FormatUtc(timeProvider.GetUtcNow()));
                await recordCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<bool> TableHasColumnAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string tableName,
        string columnName,
        CancellationToken ct)
    {
        using SqliteCommand pragmaCmd = connection.CreateCommand();
        pragmaCmd.Transaction = transaction;
        pragmaCmd.CommandText = "SELECT 1 FROM pragma_table_info($table_name) WHERE lower(name) = lower($column_name) LIMIT 1;";
        pragmaCmd.Parameters.AddWithValue("$table_name", tableName);
        pragmaCmd.Parameters.AddWithValue("$column_name", columnName);

        object? exists = await pragmaCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return exists is not null and not DBNull;
    }

    private static async Task<bool> IsMigrationVersionAlreadyAppliedAsync(
        SqliteConnection connection,
        int version,
        string migrationName,
        string expectedChecksum,
        CancellationToken ct)
    {
        using SqliteCommand checkCmd = connection.CreateCommand();
        checkCmd.CommandText = "SELECT checksum_sha256 FROM schema_migrations WHERE version = $version;";
        checkCmd.Parameters.AddWithValue("$version", version);
        object? existing = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (existing is not string recordedChecksum)
        {
            return false;
        }

        if (!string.Equals(recordedChecksum, expectedChecksum, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Schema migration '{migrationName}' checksum mismatch detected.");
        }

        return true;
    }

    private static async Task ExecuteBaselineMigrationTransactionAsync(
        SqliteConnection connection,
        bool includeMedicalTables,
        string migrationName,
        string expectedChecksum,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            if (includeMedicalTables)
            {
                using SqliteCommand medicalCmd = connection.CreateCommand();
                medicalCmd.Transaction = (SqliteTransaction)transaction;
                medicalCmd.CommandText = MigrationV1Sql;
                await medicalCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using (SqliteCommand groundingCmd = connection.CreateCommand())
            {
                groundingCmd.Transaction = (SqliteTransaction)transaction;
                groundingCmd.CommandText = GroundingCacheTablesSql;
                await groundingCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using (SqliteCommand recordCmd = connection.CreateCommand())
            {
                recordCmd.Transaction = (SqliteTransaction)transaction;
                recordCmd.CommandText = """
                    INSERT INTO schema_migrations (version, name, checksum_sha256, applied_at_utc)
                    VALUES ($version, $name, $checksum, $applied_at);
                    """;
                recordCmd.Parameters.AddWithValue("$version", BaselineVersion);
                recordCmd.Parameters.AddWithValue("$name", migrationName);
                recordCmd.Parameters.AddWithValue("$checksum", expectedChecksum);
                recordCmd.Parameters.AddWithValue("$applied_at", SqliteValueCodec.FormatUtc(timeProvider.GetUtcNow()));
                await recordCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }
}
