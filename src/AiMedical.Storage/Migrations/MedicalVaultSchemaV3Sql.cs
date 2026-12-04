namespace AiMedical.Storage.Migrations;

/// <summary>
/// Canonical <c>Schema v3</c> SQLite <c>STRICT</c> DDL and lossless backfill SQL for <c>{DataRoot}/users/{userId}/medical.db</c>
/// (<c>SPEC-09</c>, <c>SPEC-11</c>, and <c>SPEC-12</c> H8–H16, M2, M3).
/// </summary>
internal static class MedicalVaultSchemaV3Sql
{
    internal const string DdlSql = """
        CREATE UNIQUE INDEX IF NOT EXISTS ux_clinical_documents_patient_doc
            ON clinical_documents(patient_id, document_id);

        CREATE TABLE IF NOT EXISTS extractions (
            extraction_id       TEXT    NOT NULL PRIMARY KEY CHECK (length(extraction_id) = 36 AND extraction_id = lower(extraction_id)),
            patient_id          TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
            source_kind         TEXT    NOT NULL CHECK (source_kind IN ('document', 'journal_message', 'device_import', 'manual_correction')),
            source_ref          TEXT    NOT NULL CHECK (length(trim(source_ref)) > 0),
            source_document_id  TEXT,
            attempt_number      INTEGER NOT NULL DEFAULT 1 CHECK (attempt_number >= 1),
            extractor_tag       TEXT    NOT NULL CHECK (length(trim(extractor_tag)) > 0),
            review_state        TEXT    NOT NULL CHECK (review_state IN ('auto_verified', 'awaiting_user_confirmation', 'user_confirmed', 'rejected')),
            report_date_local   TEXT    CHECK (report_date_local IS NULL OR (length(report_date_local) = 10 AND glob('[0-9][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]', report_date_local))),
            date_source         TEXT    NOT NULL CHECK (date_source IN ('specimen_drawn', 'report_printed', 'user_supplied', 'message_timestamp', 'missing')),
            raw_draft_json      TEXT    NOT NULL CHECK (json_valid(raw_draft_json)),
            payload_sha256      TEXT    NOT NULL CHECK (length(payload_sha256) = 64),
            created_at_utc      TEXT    NOT NULL,
            UNIQUE (patient_id, extraction_id),
            UNIQUE (patient_id, source_kind, source_ref, extractor_tag, payload_sha256, attempt_number),
            FOREIGN KEY (patient_id, source_document_id)
                REFERENCES clinical_documents(patient_id, document_id) ON DELETE SET NULL
        ) STRICT;

        CREATE TABLE IF NOT EXISTS observations (
            observation_id            TEXT    NOT NULL PRIMARY KEY CHECK (length(observation_id) = 36 AND observation_id = lower(observation_id)),
            patient_id                TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
            lineage_root_id           TEXT    NOT NULL CHECK (length(lineage_root_id) = 36 AND lineage_root_id = lower(lineage_root_id)),
            revision_seq              INTEGER NOT NULL DEFAULT 1 CHECK (revision_seq >= 1),
            supersedes_observation_id TEXT,
            extraction_id             TEXT,
            source_document_id        TEXT,
            source_page_number        INTEGER CHECK (source_page_number IS NULL OR source_page_number >= 1),
            source_row_index          INTEGER NOT NULL DEFAULT 0 CHECK (source_row_index >= 0),
            kind                      TEXT    NOT NULL CHECK (kind IN ('measurement', 'symptom', 'condition', 'clinical_finding', 'note')),
            modality                  TEXT    NOT NULL CHECK (modality IN ('lab_report', 'clinical_note_prose', 'device_sensed', 'self_reported', 'manual')),
            panel_heading_text        TEXT    NOT NULL DEFAULT '',
            observed_at_utc           TEXT    NOT NULL,
            observed_end_utc          TEXT    NOT NULL,
            local_date                TEXT    NOT NULL CHECK (length(local_date) = 10 AND glob('[0-9][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]', local_date)),
            timezone_id               TEXT    NOT NULL DEFAULT 'UTC',
            grain                     TEXT    NOT NULL DEFAULT 'instant' CHECK (grain IN ('instant', 'window', 'day')),
            name_text                 TEXT    NOT NULL CHECK (length(trim(name_text)) > 0),
            value_text                TEXT    NOT NULL DEFAULT '',
            unit_text                 TEXT    NOT NULL DEFAULT '',
            ref_range_text            TEXT    NOT NULL DEFAULT '',
            printed_flag_text         TEXT    NOT NULL DEFAULT '',
            method_text               TEXT    NOT NULL DEFAULT '',
            specimen_text             TEXT    NOT NULL DEFAULT '',
            source_facility_text      TEXT    NOT NULL DEFAULT '',
            name_key                  TEXT    NOT NULL CHECK (length(name_key) > 0),
            value_kind                TEXT    NOT NULL CHECK (value_kind IN ('quantity', 'ordinal', 'nominal', 'narrative', 'absent')),
            comparator                TEXT    NOT NULL DEFAULT '' CHECK (comparator IN ('', '<', '<=', '>', '>=')),
            value_decimal_text        TEXT,
            value_num                 REAL,
            unit_ucum                 TEXT    NOT NULL DEFAULT '',
            canonical_value_text      TEXT,
            canonical_value_num       REAL,
            canonical_unit_ucum       TEXT    NOT NULL DEFAULT '',
            canonical_ref_low_num     REAL,
            canonical_ref_high_num    REAL,
            computed_flag             TEXT    NOT NULL DEFAULT '' CHECK (computed_flag IN ('', 'N', 'L', 'LL', 'H', 'HH')),
            assertion_polarity        TEXT    NOT NULL DEFAULT 'present' CHECK (assertion_polarity IN ('present', 'absent_negated', 'resolved', 'historical')),
            source_priority_class     TEXT    NOT NULL DEFAULT 'lab_verified' CHECK (source_priority_class IN ('lab_verified', 'clinician_prose', 'device_measurer', 'manual_entry', 'profile_echo')),
            fingerprint_sha256        TEXT    NOT NULL CHECK (length(fingerprint_sha256) = 64),
            record_status             TEXT    NOT NULL DEFAULT 'final' CHECK (record_status IN ('final', 'superseded', 'entered_in_error')),
            created_at_utc            TEXT    NOT NULL,
            UNIQUE (patient_id, observation_id),
            UNIQUE (patient_id, lineage_root_id, revision_seq),
            CHECK (
                (revision_seq = 1 AND lineage_root_id = observation_id AND supersedes_observation_id IS NULL)
                OR (revision_seq > 1 AND lineage_root_id <> observation_id AND supersedes_observation_id IS NOT NULL AND supersedes_observation_id <> observation_id)
            ),
            CHECK (observed_end_utc >= observed_at_utc),
            CHECK (grain <> 'instant' OR observed_end_utc = observed_at_utc),
            CHECK (value_kind <> 'quantity' OR (value_decimal_text IS NOT NULL AND value_num IS NOT NULL)),
            CHECK (canonical_ref_low_num IS NULL OR canonical_ref_high_num IS NULL OR canonical_ref_low_num <= canonical_ref_high_num),
            FOREIGN KEY (patient_id, lineage_root_id)
                REFERENCES observations(patient_id, observation_id) ON DELETE RESTRICT,
            FOREIGN KEY (patient_id, supersedes_observation_id)
                REFERENCES observations(patient_id, observation_id) ON DELETE RESTRICT,
            FOREIGN KEY (patient_id, extraction_id)
                REFERENCES extractions(patient_id, extraction_id) ON DELETE SET NULL,
            FOREIGN KEY (patient_id, source_document_id)
                REFERENCES clinical_documents(patient_id, document_id) ON DELETE SET NULL
        ) STRICT;

        CREATE UNIQUE INDEX IF NOT EXISTS ux_observations_single_active_head
            ON observations(patient_id, lineage_root_id)
            WHERE record_status = 'final';

        CREATE UNIQUE INDEX IF NOT EXISTS ux_observations_root_source_identity
            ON observations(patient_id, COALESCE(source_document_id, ''), source_row_index, name_key, observed_at_utc, fingerprint_sha256)
            WHERE revision_seq = 1;

        CREATE INDEX IF NOT EXISTS ix_observations_patient_date
            ON observations(patient_id, local_date DESC, observed_at_utc DESC);

        CREATE TABLE IF NOT EXISTS observation_codings (
            observation_id          TEXT    NOT NULL PRIMARY KEY,
            patient_id              TEXT    NOT NULL,
            coding_outcome          TEXT    NOT NULL CHECK (coding_outcome IN ('coded', 'needs_input', 'refused')),
            code_system             TEXT    NOT NULL DEFAULT '' CHECK (code_system IN ('', 'loinc', 'icpc3', 'local')),
            code_value              TEXT    NOT NULL DEFAULT '',
            display_name_en         TEXT    NOT NULL DEFAULT '',
            series_id               TEXT    NOT NULL CHECK (length(series_id) > 0),
            method_equivalence_key  TEXT    NOT NULL DEFAULT 'unspecified',
            reason_kind             TEXT    NOT NULL DEFAULT '',
            reason_detail           TEXT    NOT NULL DEFAULT '',
            bundle_version          TEXT    NOT NULL CHECK (length(bundle_version) > 0),
            decided_by_rule         TEXT    NOT NULL,
            updated_at_utc          TEXT    NOT NULL,
            CHECK (
                (coding_outcome = 'coded' AND code_system IN ('loinc', 'icpc3') AND length(code_value) > 0)
                OR (coding_outcome IN ('needs_input', 'refused') AND length(reason_kind) > 0)
            ),
            FOREIGN KEY (patient_id, observation_id)
                REFERENCES observations(patient_id, observation_id) ON DELETE CASCADE
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_observation_codings_series
            ON observation_codings(patient_id, series_id);

        CREATE VIEW IF NOT EXISTS v_active_observations AS
        SELECT
            o.*,
            c.coding_outcome,
            c.code_system,
            c.code_value,
            c.display_name_en,
            c.series_id,
            c.method_equivalence_key,
            c.bundle_version
        FROM observations o
        JOIN observation_codings c
            ON c.patient_id = o.patient_id AND c.observation_id = o.observation_id
        WHERE o.record_status = 'final';

        CREATE TABLE IF NOT EXISTS user_coding_aliases (
            alias_id            TEXT    NOT NULL PRIMARY KEY CHECK (length(alias_id) = 36 AND alias_id = lower(alias_id)),
            patient_id          TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
            name_key            TEXT    NOT NULL CHECK (length(name_key) > 0),
            unit_ucum           TEXT    NOT NULL DEFAULT '',
            target_code_system  TEXT    NOT NULL CHECK (target_code_system IN ('loinc', 'icpc3')),
            target_code_value   TEXT    NOT NULL CHECK (length(target_code_value) > 0),
            created_at_utc      TEXT    NOT NULL,
            UNIQUE (patient_id, name_key, unit_ucum)
        ) STRICT;

        CREATE TABLE IF NOT EXISTS series_day_authorities (
            patient_id              TEXT    NOT NULL,
            series_id               TEXT    NOT NULL,
            local_date              TEXT    NOT NULL CHECK (length(local_date) = 10 AND glob('[0-9][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]', local_date)),
            elected_observation_id  TEXT    NOT NULL,
            election_rule           TEXT    NOT NULL,
            updated_at_utc          TEXT    NOT NULL,
            PRIMARY KEY (patient_id, series_id, local_date),
            FOREIGN KEY (patient_id, elected_observation_id)
                REFERENCES observations(patient_id, observation_id) ON DELETE CASCADE
        ) STRICT;

        CREATE TRIGGER IF NOT EXISTS trg_series_day_authorities_validate
        BEFORE INSERT ON series_day_authorities
        BEGIN
            SELECT CASE
                WHEN NOT EXISTS (
                    SELECT 1
                    FROM v_active_observations v
                    WHERE v.patient_id = NEW.patient_id
                      AND v.observation_id = NEW.elected_observation_id
                      AND v.series_id = NEW.series_id
                      AND v.local_date = NEW.local_date
                )
                THEN RAISE(ABORT, 'elected_observation_id must match an active observation for (patient_id, series_id, local_date).')
            END;
        END;

        CREATE TABLE IF NOT EXISTS medication_plans (
            plan_id                 TEXT    NOT NULL PRIMARY KEY CHECK (length(plan_id) = 36 AND plan_id = lower(plan_id)),
            patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
            concept_key             TEXT    NOT NULL CHECK (length(concept_key) > 0),
            display_name            TEXT    NOT NULL CHECK (length(trim(display_name)) > 0),
            canonical_generic_en    TEXT,
            dose_amount_text        TEXT,
            dose_unit_ucum          TEXT,
            schedule_grammar_json   TEXT    NOT NULL CHECK (json_valid(schedule_grammar_json)),
            lifecycle_status        TEXT    NOT NULL CHECK (lifecycle_status IN ('active', 'paused', 'stopped', 'completed')),
            started_date            TEXT    NOT NULL CHECK (length(started_date) = 10 AND glob('[0-9][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]', started_date)),
            ended_date              TEXT    CHECK (ended_date IS NULL OR (length(ended_date) = 10 AND ended_date >= started_date)),
            stop_reason             TEXT,
            washout_window_hours    REAL    NOT NULL DEFAULT 0.0 CHECK (washout_window_hours >= 0.0),
            lab_interference_tags   TEXT    NOT NULL DEFAULT '[]' CHECK (json_valid(lab_interference_tags)),
            source_document_id      TEXT,
            created_at_utc          TEXT    NOT NULL,
            updated_at_utc          TEXT    NOT NULL,
            UNIQUE (patient_id, plan_id),
            FOREIGN KEY (patient_id, source_document_id)
                REFERENCES clinical_documents(patient_id, document_id) ON DELETE SET NULL
        ) STRICT;

        CREATE TABLE IF NOT EXISTS medication_dose_events (
            dose_event_id           TEXT    NOT NULL PRIMARY KEY CHECK (length(dose_event_id) = 36 AND dose_event_id = lower(dose_event_id)),
            plan_id                 TEXT    NOT NULL,
            patient_id              TEXT    NOT NULL,
            local_date              TEXT    NOT NULL CHECK (length(local_date) = 10 AND glob('[0-9][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]', local_date)),
            slot_index              INTEGER NOT NULL DEFAULT 0 CHECK (slot_index >= 0),
            event_outcome           TEXT    NOT NULL CHECK (event_outcome IN ('taken', 'skipped')),
            recorded_at_utc         TEXT    NOT NULL,
            UNIQUE (plan_id, local_date, slot_index),
            FOREIGN KEY (patient_id, plan_id)
                REFERENCES medication_plans(patient_id, plan_id) ON DELETE CASCADE
        ) STRICT;

        CREATE TABLE IF NOT EXISTS clinical_timeline_events (
            event_id                TEXT    NOT NULL PRIMARY KEY CHECK (length(event_id) = 36 AND event_id = lower(event_id)),
            patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
            event_date              TEXT    NOT NULL CHECK (length(event_date) = 10 AND glob('[0-9][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]', event_date)),
            event_kind              TEXT    NOT NULL CHECK (event_kind IN (
                                        'lab_abnormal_or_rcv_shift',
                                        'medication_started',
                                        'medication_dose_changed',
                                        'medication_stopped',
                                        'symptom_onset',
                                        'symptom_resolved',
                                        'diagnosis_recorded',
                                        'procedure_or_imaging',
                                        'clinician_followup_plan',
                                        'training_load_spike_or_pain'
                                    )),
            series_or_concept_key   TEXT    NOT NULL CHECK (length(series_or_concept_key) > 0),
            polarity                TEXT    NOT NULL DEFAULT 'present' CHECK (polarity IN ('present', 'absent_negated', 'resolved')),
            headline_scrubbed       TEXT    NOT NULL CHECK (length(trim(headline_scrubbed)) > 0),
            structured_payload_json TEXT    NOT NULL DEFAULT '{}' CHECK (json_valid(structured_payload_json)),
            source_rid              TEXT    NOT NULL CHECK (
                                        source_rid LIKE 'obs:%'
                                        OR source_rid LIKE 'med:%'
                                        OR source_rid LIKE 'doc:%'
                                        OR source_rid LIKE 'wset:%'
                                    ),
            created_at_utc          TEXT    NOT NULL
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_timeline_events_patient_date
            ON clinical_timeline_events(patient_id, event_date DESC, event_kind);

        CREATE TABLE IF NOT EXISTS patient_clinical_state_snapshots (
            snapshot_id             TEXT    NOT NULL PRIMARY KEY CHECK (length(snapshot_id) = 36 AND snapshot_id = lower(snapshot_id)),
            patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
            version_number          INTEGER NOT NULL CHECK (version_number >= 1),
            source_revision         INTEGER NOT NULL CHECK (source_revision >= 1),
            source_watermark_sha256 TEXT    NOT NULL CHECK (length(source_watermark_sha256) = 64),
            engine_bundle_version   TEXT    NOT NULL CHECK (length(engine_bundle_version) > 0),
            valid_until_utc         TEXT    NOT NULL,
            snapshot_json           TEXT    NOT NULL CHECK (json_valid(snapshot_json)),
            is_current              INTEGER NOT NULL DEFAULT 1 CHECK (is_current IN (0, 1)),
            created_at_utc          TEXT    NOT NULL,
            UNIQUE (patient_id, version_number)
        ) STRICT;

        CREATE UNIQUE INDEX IF NOT EXISTS ux_patient_clinical_state_single_current
            ON patient_clinical_state_snapshots(patient_id)
            WHERE is_current = 1;

        CREATE TABLE IF NOT EXISTS background_jobs (
            job_id                        TEXT    NOT NULL PRIMARY KEY CHECK (length(job_id) = 36 AND job_id = lower(job_id)),
            patient_id                    TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
            source_update_id              INTEGER NOT NULL,
            initiating_telegram_user_id   INTEGER NOT NULL,
            telegram_chat_id              INTEGER NOT NULL,
            message_thread_id             INTEGER NOT NULL,
            route_id                      TEXT,
            topic_purpose                 TEXT    NOT NULL CHECK (topic_purpose IN ('clinical', 'personal_trainer', 'nutritionist', 'diabetologist')),
            dedicated_bot_user_id         INTEGER,
            auth_allowlist_revision       INTEGER NOT NULL,
            vault_mutation_seq_at_start   INTEGER NOT NULL DEFAULT 0,
            job_kind                      TEXT    NOT NULL CHECK (job_kind IN (
                                              'clinical_consultation',
                                              'trainer_coaching',
                                              'document_multimodal_ingest',
                                              'steward_rebuild'
                                          )),
            job_status                    TEXT    NOT NULL CHECK (job_status IN (
                                              'queued',
                                              'running',
                                              'awaiting_user_input',
                                              'ready_to_deliver',
                                              'completed',
                                              'cancelled_by_user',
                                              'cancelled_auth_revoked',
                                              'failed'
                                          )),
            current_stage                 TEXT    NOT NULL DEFAULT 'queued',
            input_envelope_json           TEXT    NOT NULL CHECK (json_valid(input_envelope_json)),
            checkpoint_json               TEXT    NOT NULL DEFAULT '{}' CHECK (json_valid(checkpoint_json)),
            pending_elicitation_json      TEXT    CHECK (pending_elicitation_json IS NULL OR json_valid(pending_elicitation_json)),
            elicitation_expires_at_utc    TEXT,
            verified_response_outbox_json TEXT    CHECK (verified_response_outbox_json IS NULL OR json_valid(verified_response_outbox_json)),
            delivered_message_id          INTEGER,
            lease_owner_id                TEXT,
            lease_generation              INTEGER NOT NULL DEFAULT 0 CHECK (lease_generation >= 0),
            lease_expires_at_utc          TEXT,
            progress_message_id           INTEGER,
            attempt_count                 INTEGER NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
            created_at_utc                TEXT    NOT NULL,
            updated_at_utc                TEXT    NOT NULL,
            completed_at_utc              TEXT,
            UNIQUE (telegram_chat_id, source_update_id),
            CHECK (job_status <> 'ready_to_deliver' OR verified_response_outbox_json IS NOT NULL),
            CHECK (job_status <> 'awaiting_user_input' OR (pending_elicitation_json IS NOT NULL AND elicitation_expires_at_utc IS NOT NULL))
        ) STRICT;

        CREATE TABLE IF NOT EXISTS job_effect_receipts (
            job_id           TEXT NOT NULL REFERENCES background_jobs(job_id) ON DELETE CASCADE,
            step_key         TEXT NOT NULL CHECK (length(step_key) > 0),
            effect_entity_id TEXT NOT NULL,
            receipt_json     TEXT NOT NULL CHECK (json_valid(receipt_json)),
            created_at_utc   TEXT NOT NULL,
            PRIMARY KEY (job_id, step_key)
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_background_jobs_active
            ON background_jobs(job_status, created_at_utc)
            WHERE job_status IN ('queued', 'running', 'awaiting_user_input', 'ready_to_deliver');
        """;

    internal const string BackfillLegacyV2RowsSql = """
        INSERT OR IGNORE INTO observations (
            observation_id, patient_id, lineage_root_id, revision_seq, supersedes_observation_id,
            extraction_id, source_document_id, source_page_number, source_row_index,
            kind, modality, panel_heading_text, observed_at_utc, observed_end_utc,
            local_date, timezone_id, grain,
            name_text, value_text, unit_text, ref_range_text, printed_flag_text,
            method_text, specimen_text, source_facility_text,
            name_key, value_kind, comparator, value_decimal_text, value_num,
            unit_ucum, canonical_value_text, canonical_value_num, canonical_unit_ucum,
            canonical_ref_low_num, canonical_ref_high_num, computed_flag,
            assertion_polarity, source_priority_class, fingerprint_sha256, record_status, created_at_utc
        )
        SELECT
            lo.observation_id,
            lo.patient_id,
            lo.observation_id,
            1,
            NULL,
            NULL,
            lo.document_id,
            NULL,
            0,
            'measurement',
            'lab_report',
            '',
            lo.specimen_collected_at_utc,
            lo.specimen_collected_at_utc,
            substr(lo.specimen_collected_at_utc, 1, 10),
            'UTC',
            'instant',
            lo.raw_analyte_name,
            COALESCE(CAST(COALESCE(lo.numeric_value_raw, lo.numeric_value_canonical) AS TEXT), lo.qualitative_value, ''),
            COALESCE(lo.raw_unit, lo.canonical_ucum_unit, ''),
            COALESCE(lo.lab_ref_range_raw_text, ''),
            COALESCE(lo.lab_printed_abnormal_flag, ''),
            COALESCE(lo.assay_methodology, ''),
            lo.specimen_matrix,
            '',
            lower(trim(lo.raw_analyte_name)),
            CASE WHEN lo.numeric_value_canonical IS NOT NULL THEN 'quantity' ELSE 'nominal' END,
            CASE WHEN lo.value_comparator = '=' THEN '' ELSE lo.value_comparator END,
            CASE WHEN lo.numeric_value_canonical IS NOT NULL THEN CAST(COALESCE(lo.numeric_value_raw, lo.numeric_value_canonical) AS TEXT) ELSE NULL END,
            COALESCE(lo.numeric_value_raw, lo.numeric_value_canonical),
            COALESCE(lo.canonical_ucum_unit, ''),
            CASE WHEN lo.numeric_value_canonical IS NOT NULL THEN CAST(lo.numeric_value_canonical AS TEXT) ELSE NULL END,
            lo.numeric_value_canonical,
            COALESCE(lo.canonical_ucum_unit, ''),
            lo.effective_ref_range_low,
            lo.effective_ref_range_high,
            CASE WHEN lo.evaluated_abnormal_flag IN ('N', 'L', 'LL', 'H', 'HH') THEN lo.evaluated_abnormal_flag ELSE '' END,
            'present',
            'lab_verified',
            replace(lo.observation_id, '-', '') || replace(lo.observation_id, '-', ''),
            'final',
            lo.created_at_utc
        FROM lab_observations lo;

        INSERT OR IGNORE INTO observation_codings (
            observation_id, patient_id, coding_outcome, code_system, code_value,
            display_name_en, series_id, method_equivalence_key, reason_kind, reason_detail,
            bundle_version, decided_by_rule, updated_at_utc
        )
        SELECT
            lo.observation_id,
            lo.patient_id,
            CASE WHEN lo.loinc_code IS NOT NULL THEN 'coded' ELSE 'needs_input' END,
            CASE WHEN lo.loinc_code IS NOT NULL THEN 'loinc' ELSE 'local' END,
            COALESCE(lo.loinc_code, ''),
            COALESCE(lo.canonical_analyte_name_en, ''),
            CASE
                WHEN lo.loinc_code IS NOT NULL THEN 'loinc:' || lower(COALESCE(lo.canonical_analyte_name_en, lo.loinc_code)) || '|' || lo.specimen_matrix || '|Pt|Qn|QCnc'
                ELSE 'local:' || lower(trim(lo.raw_analyte_name)) || '|' || COALESCE(lo.canonical_ucum_unit, '')
            END,
            COALESCE(lo.assay_methodology, 'unspecified'),
            CASE WHEN lo.loinc_code IS NOT NULL THEN '' ELSE 'engine:no-match' END,
            '',
            'v2-migrated',
            'v2_backfill',
            lo.created_at_utc
        FROM lab_observations lo;

        INSERT OR IGNORE INTO medication_plans (
            plan_id, patient_id, concept_key, display_name, canonical_generic_en,
            dose_amount_text, dose_unit_ucum, schedule_grammar_json, lifecycle_status,
            started_date, ended_date, stop_reason, washout_window_hours, lab_interference_tags,
            source_document_id, created_at_utc, updated_at_utc
        )
        SELECT
            m.regimen_id,
            m.patient_id,
            CASE
                WHEN m.rxnorm_rxcui IS NOT NULL THEN 'rxnorm:' || m.rxnorm_rxcui
                ELSE 'text:' || lower(trim(m.canonical_name_en))
            END,
            m.raw_display_name,
            m.canonical_name_en,
            CASE WHEN m.single_dose_amount IS NOT NULL THEN CAST(m.single_dose_amount AS TEXT) ELSE NULL END,
            m.dose_ucum_unit,
            json_object('scheduleCode', m.schedule_code, 'route', m.administration_route),
            CASE WHEN m.active_until_utc IS NULL THEN 'active' ELSE 'stopped' END,
            substr(m.active_from_utc, 1, 10),
            CASE WHEN m.active_until_utc IS NOT NULL THEN substr(m.active_until_utc, 1, 10) ELSE NULL END,
            NULL,
            m.washout_window_hours,
            m.lab_interference_tags_json,
            m.source_document_id,
            m.created_at_utc,
            m.updated_at_utc
        FROM medications_and_supplements m;
        """;
}
