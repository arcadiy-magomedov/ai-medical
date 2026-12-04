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
| **EFLM Biological Variation Reference** (`eflm_biological_variation.tsv`) | Curated within-subject ($CV_I$) and between-subject ($CV_G$) biological variation coefficients per LOINC analyte for `prRI` and `RCV` calculations | Public laboratory medicine reference data |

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

## 4. Per-User SQLCipher `medical.db` Schema v3 (`STRICT` DDL)

All tables enforce SQLite `STRICT` typing inside the per-account encrypted SQLCipher vault `users/{user_id}/medical.db`, partitioned by lowercase 36-char UUIDv7 `patient_id`.

### 4.1 Extractions, Append-Only Observations, Codings & Daily Source Election

```sql
-- 1. Frozen structured extraction provenance from a document, chat message, or device import
CREATE TABLE IF NOT EXISTS extractions (
    extraction_id       TEXT    NOT NULL PRIMARY KEY CHECK (length(extraction_id) = 36),
    patient_id          TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    source_kind         TEXT    NOT NULL CHECK (source_kind IN ('document', 'journal_message', 'device_import', 'manual_correction')),
    source_document_id  TEXT    REFERENCES clinical_documents(document_id) ON DELETE SET NULL,
    extractor_tag       TEXT    NOT NULL, -- e.g. 'rules:pdf-table@v2', 'vlm:gemini-4-carbon@v2', 'llm:journal@v2'
    review_state        TEXT    NOT NULL CHECK (review_state IN ('auto_verified', 'awaiting_user_confirmation', 'user_confirmed', 'rejected')),
    report_date_local   TEXT,             -- YYYY-MM-DD (never fabricated as 'today' when absent from the report)
    date_source         TEXT    NOT NULL CHECK (date_source IN ('specimen_drawn', 'report_printed', 'user_supplied', 'message_timestamp', 'missing')),
    raw_draft_json      TEXT    NOT NULL CHECK (json_valid(raw_draft_json)),
    payload_sha256      TEXT    NOT NULL CHECK (length(payload_sha256) = 64),
    created_at_utc      TEXT    NOT NULL,
    UNIQUE (patient_id, source_kind, payload_sha256)
) STRICT;

-- 2. Unified append-only observation store (measurements, symptoms, conditions, clinical findings, notes)
CREATE TABLE IF NOT EXISTS observations (
    observation_id          TEXT    NOT NULL PRIMARY KEY CHECK (length(observation_id) = 36),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    extraction_id           TEXT    REFERENCES extractions(extraction_id) ON DELETE SET NULL,
    source_document_id      TEXT    REFERENCES clinical_documents(document_id) ON DELETE SET NULL,
    source_page_number      INTEGER CHECK (source_page_number IS NULL OR source_page_number >= 1),
    kind                    TEXT    NOT NULL CHECK (kind IN ('measurement', 'symptom', 'condition', 'clinical_finding', 'note')),
    modality                TEXT    NOT NULL CHECK (modality IN ('lab_report', 'clinical_note_prose', 'device_sensed', 'self_reported', 'manual')),
    panel_heading_text      TEXT    NOT NULL DEFAULT '',
    observed_at_utc         TEXT    NOT NULL,
    observed_end_utc        TEXT    NOT NULL,
    local_date              TEXT    NOT NULL CHECK (length(local_date) = 10), -- YYYY-MM-DD, computed once at write time
    timezone_id             TEXT    NOT NULL DEFAULT 'UTC',
    grain                   TEXT    NOT NULL DEFAULT 'instant' CHECK (grain IN ('instant', 'window', 'day')),
    -- Verbatim printed fields (never overwritten):
    name_text               TEXT    NOT NULL,
    value_text              TEXT    NOT NULL DEFAULT '',
    unit_text               TEXT    NOT NULL DEFAULT '',
    ref_range_text          TEXT    NOT NULL DEFAULT '',
    printed_flag_text       TEXT    NOT NULL DEFAULT '',
    specimen_text           TEXT    NOT NULL DEFAULT '',
    source_facility_text    TEXT    NOT NULL DEFAULT '',
    -- Typed & standardized layer (exact decimal string + indexed REAL mirror):
    name_key                TEXT    NOT NULL,
    value_kind              TEXT    NOT NULL CHECK (value_kind IN ('quantity', 'ordinal', 'nominal', 'narrative', 'absent')),
    comparator              TEXT    NOT NULL DEFAULT '' CHECK (comparator IN ('', '<', '<=', '>', '>=')),
    value_decimal_text      TEXT,
    value_num               REAL,
    unit_ucum               TEXT    NOT NULL DEFAULT '',
    canonical_value_text    TEXT,
    canonical_value_num     REAL,
    canonical_unit_ucum     TEXT    NOT NULL DEFAULT '',
    canonical_ref_low_num   REAL,
    canonical_ref_high_num  REAL,
    computed_flag           TEXT    NOT NULL DEFAULT '' CHECK (computed_flag IN ('', 'N', 'L', 'LL', 'H', 'HH')),
    assertion_polarity      TEXT    NOT NULL DEFAULT 'present' CHECK (assertion_polarity IN ('present', 'absent_negated', 'resolved', 'historical')),
    source_priority_class   TEXT    NOT NULL DEFAULT 'lab_verified' CHECK (source_priority_class IN ('lab_verified', 'clinician_prose', 'device_measurer', 'manual_entry', 'profile_echo')),
    fingerprint_sha256      TEXT    NOT NULL CHECK (length(fingerprint_sha256) = 64),
    record_status           TEXT    NOT NULL DEFAULT 'final' CHECK (record_status IN ('final', 'amended', 'entered_in_error')),
    amends_observation_id   TEXT    REFERENCES observations(observation_id) ON DELETE RESTRICT,
    created_at_utc          TEXT    NOT NULL
) STRICT;

-- 3. Active coding & canonical series_id projection (1:1 with observations)
CREATE TABLE IF NOT EXISTS observation_codings (
    observation_id      TEXT    NOT NULL PRIMARY KEY REFERENCES observations(observation_id) ON DELETE CASCADE,
    patient_id          TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    coding_outcome      TEXT    NOT NULL CHECK (coding_outcome IN ('coded', 'needs_input', 'refused')),
    code_system         TEXT    NOT NULL DEFAULT '' CHECK (code_system IN ('', 'loinc', 'icpc3', 'local')),
    code_value          TEXT    NOT NULL DEFAULT '',
    display_name_en     TEXT    NOT NULL DEFAULT '',
    series_id           TEXT    NOT NULL, -- e.g. 'loinc:cholesterol.in ldl|Ser/Plas|Pt|Qn|QCnc'
    reason_kind         TEXT    NOT NULL DEFAULT '',
    reason_detail       TEXT    NOT NULL DEFAULT '',
    bundle_version      TEXT    NOT NULL,
    decided_by_rule     TEXT    NOT NULL, -- 'user_alias' | 'panel_term' | 'override' | 'lexical_exact' | 'variant_switch'
    updated_at_utc      TEXT    NOT NULL
) STRICT;

CREATE INDEX IF NOT EXISTS ix_observation_codings_series
    ON observation_codings(patient_id, series_id);

-- 4. User-confirmed terminology aliases (re-codes matching uncoded rows non-destructively)
CREATE TABLE IF NOT EXISTS user_coding_aliases (
    alias_id            TEXT    NOT NULL PRIMARY KEY CHECK (length(alias_id) = 36),
    patient_id          TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    name_key            TEXT    NOT NULL,
    unit_ucum           TEXT    NOT NULL DEFAULT '',
    target_code_system  TEXT    NOT NULL CHECK (target_code_system IN ('loinc', 'icpc3')),
    target_code_value   TEXT    NOT NULL,
    created_at_utc      TEXT    NOT NULL,
    UNIQUE (patient_id, name_key, unit_ucum)
) STRICT;

-- 5. Deterministic daily source authority when multiple devices/entries report on the same local_date
CREATE TABLE IF NOT EXISTS series_day_authorities (
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    series_id               TEXT    NOT NULL,
    local_date              TEXT    NOT NULL,
    elected_observation_id  TEXT    NOT NULL REFERENCES observations(observation_id) ON DELETE CASCADE,
    election_rule           TEXT    NOT NULL, -- lab_verified > device_measurer > manual_entry > profile_echo
    updated_at_utc          TEXT    NOT NULL,
    PRIMARY KEY (patient_id, series_id, local_date)
) STRICT;
```

### 4.2 Dedicated Medication & Supplement Course Model

Medications have schedules, starts, titrations, pauses, and stop reasons rather than point measurement values:

```sql
CREATE TABLE IF NOT EXISTS medication_plans (
    plan_id                 TEXT    NOT NULL PRIMARY KEY CHECK (length(plan_id) = 36),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    concept_key             TEXT    NOT NULL, -- 'rxnorm:<cui>' or 'text:<hash>' (coded & text-only keys never silently auto-merge)
    display_name            TEXT    NOT NULL,
    canonical_generic_en    TEXT,
    dose_amount_text        TEXT,             -- exact decimal text, e.g. '500'
    dose_unit_ucum          TEXT,             -- 'mg', 'ug', '{tablet}', '{capsule}', '[IU]'
    schedule_grammar_json   TEXT    NOT NULL CHECK (json_valid(schedule_grammar_json)),
    lifecycle_status        TEXT    NOT NULL CHECK (lifecycle_status IN ('active', 'paused', 'stopped', 'completed')),
    started_date            TEXT    NOT NULL,
    ended_date              TEXT,
    stop_reason             TEXT,             -- e.g. 'adverse_effect: myalgia', 'course_completed'
    washout_window_hours    INTEGER NOT NULL DEFAULT 0,
    lab_interference_tags   TEXT    NOT NULL DEFAULT '[]' CHECK (json_valid(lab_interference_tags)),
    source_document_id      TEXT    REFERENCES clinical_documents(document_id) ON DELETE SET NULL,
    created_at_utc          TEXT    NOT NULL,
    updated_at_utc          TEXT    NOT NULL
) STRICT;

CREATE TABLE IF NOT EXISTS medication_dose_events (
    dose_event_id           TEXT    NOT NULL PRIMARY KEY CHECK (length(dose_event_id) = 36),
    plan_id                 TEXT    NOT NULL REFERENCES medication_plans(plan_id) ON DELETE CASCADE,
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    local_date              TEXT    NOT NULL,
    slot_index              INTEGER NOT NULL DEFAULT 0,
    event_outcome           TEXT    NOT NULL CHECK (event_outcome IN ('taken', 'skipped')),
    recorded_at_utc         TEXT    NOT NULL,
    UNIQUE (plan_id, local_date, slot_index)
) STRICT;
```

### 4.3 Unified Temporal Event Graph (`clinical_timeline_events`)

To support cross-modal temporal correlation (*Mount Sinai, Nature Medicine 2026*), every clinically meaningful state transition projects into an indexed patient timeline:

```sql
CREATE TABLE IF NOT EXISTS clinical_timeline_events (
    event_id                TEXT    NOT NULL PRIMARY KEY CHECK (length(event_id) = 36),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    event_date              TEXT    NOT NULL, -- YYYY-MM-DD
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
    series_or_concept_key   TEXT    NOT NULL,
    polarity                TEXT    NOT NULL DEFAULT 'present' CHECK (polarity IN ('present', 'absent_negated', 'resolved')),
    headline_scrubbed       TEXT    NOT NULL,
    structured_payload_json TEXT    NOT NULL DEFAULT '{}' CHECK (json_valid(structured_payload_json)),
    source_rid              TEXT    NOT NULL, -- exact citation handle: 'obs:<id>', 'med:<id>', 'doc:<id>#p2', 'wset:<id>'
    created_at_utc          TEXT    NOT NULL
) STRICT;

CREATE INDEX IF NOT EXISTS ix_timeline_events_patient_date
    ON clinical_timeline_events(patient_id, event_date DESC, event_kind);
```

This index resolves questions such as *"what changed in medications, supplements, symptoms, or training load within 90 days before this ALT elevation?"* in a single `< 2 ms` indexed SQL query without full-text scanning.

