# 09 — Standardization Engine (`LOINC` / `UCUM` / `ICPC-3`), Unified Time Series & `medical.db` Schema v3

- **Document ID:** `SPEC-09`
- **Status:** Target v2 Architecture Specification
- **Target Assemblies:** `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Storage`
- **Design Lineage:** `thetahealth/mirobody` v1.5+ domain kernel (Apache-2.0) + *Mount Sinai, Nature Medicine (2026)* (computable temporal event graph)

---

## 1. Core Data-Layer Invariants: Keep Verbatim Print, Standardize at Write Time, Abstain Over Guessing

Three LDL cholesterol results from different laboratories and countries appear on paper in incompatible forms:
- `ЛПНП-холестерин: 2,48 ммоль/л` (reference `< 3,4`)
- `LDL Cholesterol: 96 mg/dL` (reference `< 130`)
- `Cholesterol LDL (přímé stanovení): 2.61 mmol/l`

To merge them into **one longitudinal curve across years** without corrupting clinical meaning, `ai-medical` v2 enforces four invariants:

1. **Preserve What Was Printed:** `name_text`, `value_text`, `unit_text`, `ref_range_text`, and `printed_flag_text` are stored verbatim and never overwritten.
2. **Deterministic Offline Coding (Zero LLM Code Guessing):** LLMs never choose `LOINC`, `ICPC-3`, or `RxNorm` codes — models copy printed text, and the deterministic C# standardization engine resolves codes and units offline.
3. **Explicit Abstention Over Nearest-Neighbor Collisions:** Category headers (`Lipid panel`), uncontextualized abbreviations (`KET` outside a urinalysis panel), or unknown spellings resolve to `needs_input` or `refused` with a structured `reason_kind` — never to an approximate neighbor. Uncoded rows remain queryable inside their own isolated `local:<name_key>|<unit>` series without polluting coded series.
4. **Append-Only Storage & Non-Destructive Amendments:** Stored observations are never mutated via `UPDATE`. User edits or alias confirmations append an amending row (`amends_observation_id`) or coding history entry so re-ingesting a source document never reverts human corrections.

---

## 2. Bundled Offline Vocabularies & Zero-GC Binary Representation in C#

### 2.1 Shipped Terminology Assets & Third-Party License Compliance

All runtime vocabularies ship inside the application distribution with strict `LICENSE-3RD-PARTY` and `.NOTICE` attribution (requiring zero UMLS or SNOMED CT affiliate licenses):

| Asset / Bundle | Scope & Purpose | License & Redistribution Terms |
| :--- | :--- | :--- |
| **`LOINC 2.83` Clinical Cut** (`loinc_bundle.bin`) | **63,416** active laboratory and clinical observation codes (excluding surveys/administrative documents) + **1.02M+** folded designations from LOINC's 21 official `LinguisticVariants`, 6 LOINC axes (`COMPONENT`, `PROPERTY`, `TIME_ASPCT`, `SYSTEM`, `SCALE_TYP`, `METHOD_TYP`), and `COMMON_TEST_RANK` | Regenstrief LOINC License (free redistribution with verbatim columns, version stamp, and copyright notice; third-party copyright rows excluded) |
| **Curated Overrides & Panel Terms** (`resolver_overrides.tsv`, `panel_terms.tsv`) | Hand-curated spellings for real **English, Russian, and Czech** lab slips, explicit refusal sentinels (`!category`, `!condition`, `!ambiguous`, `!uncoded`), and section-scoped abbreviations (`HR` under `ECG`, `pH` / `Specific Gravity` under `Urinalysis`) | Apache-2.0 |
| **`UCUM 2.2` Specification & Spelling Table** (`ucum-essence.xml` + `unit_tokens.tsv`) | Byte-for-byte unmodified `ucum-essence.xml` v2.2 (verified via SHA-256 at build & load time) + printed-unit repair lexicon (`mmol/1` -> `mmol/L`, `ммоль/л`, `мкмоль/л`, `mIU/mL`, `10^9/L`) covering **345** canonical units across **60** property families | UCUM License 1.1 + Apache-2.0 spelling table |
| **Molar-Mass Bridge** (`molar_analytes.tsv` + `molar_codes.tsv`) | **166** analytes and **4,156** LOINC codes with exact IUPAC/clinical molar masses (glucose `180.16`, cholesterol `386.65`, creatinine `113.12`, bilirubin `584.66`, urate `168.11`, triglyceride `885.40`, iron `55.845`, electrolytes) plus explicit refusals where mass-to-molar conversion is undefined | Apache-2.0 |
| **`ICPC-3` Symptoms & Conditions** (`icpc3.tsv` + `symptoms_{en,ru,cs}.tsv`, `conditions_{en,ru,cs}.tsv`) | **1,218** verbatim `ICPC-3` `S` (symptom) and `D` (diagnosis) codes + curated everyday patient-language phrase mappings in English, Russian (`е`/`ё` normalized), and Czech | CC BY-ND (`icpc3.tsv` verbatim) + Apache-2.0 phrase mappings |
| **Countable Medication Dose Forms** (`dose_forms.tsv`) | **16** UCUM dose-form annotations (`{tablet}`, `{capsule}`, `{drop}`, `{puff}`, `{spray}`, `{patch}`, `{sachet}`, `{ampule}`, `{pill}`, etc.) with EN / RU / CS surface aliases | Apache-2.0 |
| **Open Biological Variation Catalog** (`open_biological_variation.tsv`) | Curated within-subject ($CV_I$), between-subject ($CV_G$), conservative analytical imprecision range ($[CV_{A,\min}, CV_{A,\max}]$), and distribution family (`normal \| lognormal`) compiled strictly from openly licensed primary peer-reviewed studies (e.g., Foy et al. *Nature* 2024 open supplements, NHANES/published open-access tables) with per-row DOI & license tags (**never** scraping or redistributing the proprietary EFLM database without written permission; abstains with `analytical_precision_unknown` for uncovered analytes) | CC BY 4.0 / Apache-2.0 per-row audited provenance (`H24`) |

### 2.2 Zero-Heap-Allocation `BinaryStringTable` & `FieldTable`

Materializing >1,000,000 strings as `.NET` `string` instances at startup would waste hundreds of megabytes of managed heap. Instead, a build-time tool compiles the vocabulary into a stamped binary bundle (`BundleVersion = "loinc-2.83+ucum-2.2+<sha256>"`):

- All UTF-8 strings sit contiguously inside a single `ReadOnlyMemory<byte>` buffer indexed by `int[]` byte offsets and CSR postings arrays.
- Binary search operates directly on `ReadOnlySpan<byte>.SequenceCompareTo(needleUtf8)` (UTF-8 byte order preserves Unicode code-point order).
- `Encoding.UTF8.GetString(...)` is invoked **only for the winning match**, yielding sub-millisecond lookups and near-zero GC heap pressure.

---

## 3. Eight-Stage Deterministic Standardization Pipeline

Every candidate observation (whether extracted from a digital PDF table, a Vision-LLM scan draft, or a chat journal sentence) passes through one pure C# pipeline in `AiMedical.ClinicalEngine`:

```mermaid
flowchart LR
    RAW["1. Verbatim Input<br/>name_text, value_text,<br/>unit_text, ref_range_text"] --> FOLD["2. NameKey Folding<br/>NFKC, casefold, strip row numbers,<br/>asterisks & trailing assay words"]
    FOLD --> PARSE_VAL["3. Value & Unit Typing<br/>quantity + comparator (&lt;, &gt;) / ordinal /<br/>nominal; repair & validate UCUM unit"]
    PARSE_VAL --> GATE["4. Quality Gate<br/>reject missing/future dates,<br/>percentages outside 0..100, NaN"]
    GATE --> RESOLVE["5. Lexical Code Lookup<br/>1) confirmed patient alias<br/>2) section panel_terms<br/>3) curated overrides &amp; blocks<br/>4) LOINC / ICPC-3 index + timing + specimen"]
    RESOLVE --> VARIANT["6. Unit-Axis Reconciliation<br/>switch mass vs molar LOINC sibling<br/>or abstain on specimen conflict"]
    VARIANT --> SERIES["7. Canonical series_id<br/>&amp; exact decimal molar conversion"]
    SERIES --> STORE["8. Append-Only Commit<br/>verbatim + coding + series row"]
```

### Disambiguation Rules Validated Against Real-World Lab Reports

1. **`Name (Abbreviation)` Seam Agreement (`Fasting Glucose (GLU)` vs `Glucose (HbA1c)`):**
   Both halves resolve independently. If both identify the same analyte, the stem wins; if they name two distinct tests (`Glucose` vs `HbA1c`), the engine abstains with `needs_input` (`name:ambiguous`) and surfaces both candidate codes rather than guessing.
2. **Draw-Timing Separation (`fasting`, `2h post-load`, `120 min`, `trough`):**
   Timing modifiers split cleanly from the analyte stem and select the exact LOINC challenge/timing sibling. If no matching timed code exists, the resolver abstains (`reason_kind = timing`) rather than collapsing a 2-hour post-OGTT insulin onto a random/fasting insulin curve.
3. **Specimen Guard (`serum`, `urine`, `whole blood`, `CSF`):**
   A printed unit may switch the **property** axis (`mg/dL` mass concentration <-> `mmol/L` molar concentration), but **never** silently switches the specimen (`Albumin 30 mg/24h` without a urine qualifier abstains as `axis_conflict` instead of merging 24h urine albumin into serum albumin).
4. **Canonical Series Key (`series_id`) Construction:**
   - Coded lab & clinical measurements:
     `loinc:<COMPONENT>|<SYSTEM>|<TIME>|<SCALE>|dim(<PROPERTY>)`
     where `METHOD` rolls up and `MCnc` / `SCnc` fold to `QCnc`, unified numerically through `MolarMassBridge` (`decimal`) into the active locale's unit profile (`SI` for `ru` / `cs`, `US` for `en-US` when requested, `reference` default).
   - Coded symptoms & conditions: `icpc3:<CODE>`.
   - Uncoded measurements: `local:<name_key>|<unit_ucum>`.

---

## 4. Per-User SQLCipher `medical.db` Schema v3 (`STRICT` DDL with Composite Patient Ownership)

All tables enforce SQLite `STRICT` typing, cross-column semantic `CHECK` invariants (`M2`), and **composite `(patient_id, entity_id)` foreign keys (`H8`)** so cross-patient contamination inside a household vault is structurally impossible at the database engine layer. Fresh schema initialization creates `clinical_documents` with `UNIQUE (patient_id, document_id)`. Per `SPEC-12`, this release starts with empty vaults and does not migrate legacy data.

### 4.1 Extractions, Acyclic Single-Head Observations, Codings & Daily Source Election

```sql
-- Prerequisite composite parent key on existing clinical_documents:
CREATE UNIQUE INDEX IF NOT EXISTS ux_clinical_documents_patient_doc
    ON clinical_documents(patient_id, document_id);

-- 1. Frozen structured extraction attempts (separating source identity, content hash & retry attempt; M3)
CREATE TABLE IF NOT EXISTS extractions (
    extraction_id       TEXT    NOT NULL PRIMARY KEY CHECK (length(extraction_id) = 36 AND extraction_id = lower(extraction_id)),
    patient_id          TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    source_kind         TEXT    NOT NULL CHECK (source_kind IN ('document', 'journal_message', 'device_import', 'manual_correction')),
    source_ref          TEXT    NOT NULL CHECK (length(trim(source_ref)) > 0), -- document_id, message_key, or batch_id
    source_document_id  TEXT,
    attempt_number      INTEGER NOT NULL DEFAULT 1 CHECK (attempt_number >= 1),
    extractor_tag       TEXT    NOT NULL CHECK (length(trim(extractor_tag)) > 0),
    review_state        TEXT    NOT NULL CHECK (review_state IN ('auto_verified', 'awaiting_user_confirmation', 'user_confirmed', 'rejected')),
    report_date_local   TEXT    CHECK (report_date_local IS NULL OR (length(report_date_local) = 10 AND glob('[0-9][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]', report_date_local))),
    date_source         TEXT    NOT NULL CHECK (date_source IN ('specimen_drawn', 'report_printed', 'user_supplied', 'message_timestamp', 'missing')),
    raw_draft_json      TEXT    NOT NULL CHECK (json_valid(raw_draft_json)), -- always PII-scrubbed prior to insert
    payload_sha256      TEXT    NOT NULL CHECK (length(payload_sha256) = 64),
    created_at_utc      TEXT    NOT NULL,
    UNIQUE (patient_id, extraction_id),
    UNIQUE (patient_id, source_kind, source_ref, extractor_tag, payload_sha256, attempt_number),
    FOREIGN KEY (patient_id, source_document_id)
        REFERENCES clinical_documents(patient_id, document_id) ON DELETE SET NULL
) STRICT;

-- 2. Unified append-only observation store with root-anchored acyclic linear revisions (H8, H9, M2)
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
    -- Verbatim printed fields (never overwritten):
    name_text                 TEXT    NOT NULL CHECK (length(trim(name_text)) > 0),
    value_text                TEXT    NOT NULL DEFAULT '',
    unit_text                 TEXT    NOT NULL DEFAULT '',
    ref_range_text            TEXT    NOT NULL DEFAULT '',
    printed_flag_text         TEXT    NOT NULL DEFAULT '',
    method_text               TEXT    NOT NULL DEFAULT '',
    specimen_text             TEXT    NOT NULL DEFAULT '',
    source_facility_text      TEXT    NOT NULL DEFAULT '',
    -- Typed & standardized layer:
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
    -- Linear, cycle-free revision chain: revision 1 is its own root; revisions > 1 must supersede a distinct prior row:
    UNIQUE (patient_id, lineage_root_id, revision_seq),
    CHECK (
        (revision_seq = 1 AND lineage_root_id = observation_id AND supersedes_observation_id IS NULL)
        OR (revision_seq > 1 AND lineage_root_id <> observation_id AND supersedes_observation_id IS NOT NULL AND supersedes_observation_id <> observation_id)
    ),
    -- Cross-field semantic checks (M2):
    CHECK (observed_end_utc >= observed_at_utc),
    CHECK (grain <> 'instant' OR observed_end_utc = observed_at_utc),
    CHECK (value_kind <> 'quantity' OR (value_decimal_text IS NOT NULL AND value_num IS NOT NULL)),
    CHECK (canonical_ref_low_num IS NULL OR canonical_ref_high_num IS NULL OR canonical_ref_low_num <= canonical_ref_high_num),
    -- Composite patient-pinned FKs prevent cross-patient contamination (H8):
    FOREIGN KEY (patient_id, lineage_root_id)
        REFERENCES observations(patient_id, observation_id) ON DELETE RESTRICT,
    FOREIGN KEY (patient_id, supersedes_observation_id)
        REFERENCES observations(patient_id, observation_id) ON DELETE RESTRICT,
    FOREIGN KEY (patient_id, extraction_id)
        REFERENCES extractions(patient_id, extraction_id) ON DELETE SET NULL,
    FOREIGN KEY (patient_id, source_document_id)
        REFERENCES clinical_documents(patient_id, document_id) ON DELETE SET NULL
) STRICT;

-- Guarantees at most ONE active ('final') head per observation lineage (prevents competing forks; H9):
CREATE UNIQUE INDEX IF NOT EXISTS ux_observations_single_active_head
    ON observations(patient_id, lineage_root_id)
    WHERE record_status = 'final';

-- Stable initial-ingest identity prevents re-upload resurrection of corrected/retracted rows (H9):
CREATE UNIQUE INDEX IF NOT EXISTS ux_observations_root_source_identity
    ON observations(patient_id, COALESCE(source_document_id, ''), source_row_index, name_key, observed_at_utc, fingerprint_sha256)
    WHERE revision_seq = 1;

-- 3. Active coding, comparability group & canonical series_id projection (1:1 composite patient FK; H8, H19, M2)
CREATE TABLE IF NOT EXISTS observation_codings (
    observation_id          TEXT    NOT NULL PRIMARY KEY,
    patient_id              TEXT    NOT NULL,
    coding_outcome          TEXT    NOT NULL CHECK (coding_outcome IN ('coded', 'needs_input', 'refused')),
    code_system             TEXT    NOT NULL DEFAULT '' CHECK (code_system IN ('', 'loinc', 'icpc3', 'local')),
    code_value              TEXT    NOT NULL DEFAULT '',
    display_name_en         TEXT    NOT NULL DEFAULT '',
    series_id               TEXT    NOT NULL CHECK (length(series_id) > 0), -- discovery/chart series
    method_equivalence_key  TEXT    NOT NULL DEFAULT 'unspecified',         -- statistical assay comparability key (H19)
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

-- Canonical active read surface: every query, chart, and calculator reads exclusively through v_active_observations (H9):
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

-- 4. User-confirmed terminology aliases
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

-- 5. Deterministic daily source authority with composite patient FK + membership trigger (H8)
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
```

### 4.2 Dedicated Medication & Supplement Course Model (Composite Patient FKs & Fractional Washout)

```sql
CREATE TABLE IF NOT EXISTS medication_plans (
    plan_id                 TEXT    NOT NULL PRIMARY KEY CHECK (length(plan_id) = 36 AND plan_id = lower(plan_id)),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    concept_key             TEXT    NOT NULL CHECK (length(concept_key) > 0), -- 'rxnorm:<cui>' or 'text:<hash>'
    display_name            TEXT    NOT NULL CHECK (length(trim(display_name)) > 0),
    canonical_generic_en    TEXT,
    dose_amount_text        TEXT,
    dose_unit_ucum          TEXT,
    schedule_grammar_json   TEXT    NOT NULL CHECK (json_valid(schedule_grammar_json)),
    lifecycle_status        TEXT    NOT NULL CHECK (lifecycle_status IN ('active', 'paused', 'stopped', 'completed')),
    started_date            TEXT    NOT NULL CHECK (length(started_date) = 10 AND glob('[0-9][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]', started_date)),
    ended_date              TEXT    CHECK (ended_date IS NULL OR (length(ended_date) = 10 AND ended_date >= started_date)),
    stop_reason             TEXT,
    -- REAL preserves fractional washout durations (e.g. 0.5 hours) from Schema v2 without truncation/error (H12-B):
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
    -- Composite FK prevents logging a dose for Patient B against Patient A's plan (H8):
    FOREIGN KEY (patient_id, plan_id)
        REFERENCES medication_plans(patient_id, plan_id) ON DELETE CASCADE
) STRICT;
```

### 4.3 Unified Temporal Event Graph (`clinical_timeline_events`)

Every timeline event validates `patient_id` ownership of its `source_rid` (`obs:<id>`, `med:<id>`, `doc:<id>#pN`, `wset:<id>`) inside the repository write transaction (`H8`):

```sql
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
```

This index resolves questions such as *"what changed in medications, supplements, symptoms, or training load within 90 days before this ALT elevation?"* in a single `< 2 ms` indexed SQL query without full-text scanning.

