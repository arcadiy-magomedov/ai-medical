# 11 — `Steward 2.0` Clinical Passport, Flat Query Tools, `code_exec` Sandbox & Two-Loop Async Engine

- **Document ID:** `SPEC-11`
- **Status:** Target v2 Architecture Specification
- **Target Assemblies:** `AiMedical.Domain`, `AiMedical.Harness`, `AiMedical.Storage`, `AiMedical.Bot.Host`
- **Design Lineage:** *TRACE (arXiv:2602.12833, 2026)*, *MemBook (EMNLP 2026)*, *Google AMIE (Nature, 2026)*, `thetahealth/mirobody` (`docs/answers.md`, `agent/js_sandbox.py`)

---

## Part A. `Steward 2.0` — Recomputable Clinical Passport Without Memory Poisoning

### 1. Why Recursive Agent Summaries Fail in Medicine — and Our Primary-Source Law

In naive agent memory designs, a steward rewrites a free-text patient summary on top of its previous summary. In clinical settings, a single hallucination or inverted negation (*"no penicillin allergy"* -> *"penicillin allergy"*) calcifies permanently across future turns while older borderline baselines are discarded forever.

`ai-medical` v2 enforces the **Primary-Source Immutability Law**:
- The sole source of truth is the append-only primary tables (`observations`, `medication_plans`, `clinical_timeline_events`, `clinical_documents`) in `medical.db`.
- **`Steward 2.0` is not mutable memory — it is a versioned, disposable read projection (`<= 1,500` tokens)** recomputed strictly from primary records and deterministic longitudinal statistics, **never** from its own prior text.

### 2. Rebuild Triggers, Tuple-Level Verification & Clock-Boundary Expiry (`H3`, `H10`)

`Steward 2.0` rebuilds asynchronously in Loop 2 when underlying primary data changes (`source_revision` increments) **or** when a time-dependent validity boundary expires (`nowUtc >= valid_until_utc`, such as medication washout completion, pediatric age-stratum / 18th-birthday transition, or post-treatment stabilization completion; `H10`).

```mermaid
flowchart LR
    TRIG(["Primary vault revision bump OR valid_until_utc expired"]) --> DET_PACK["1. Deterministic Fact Pack (C#):<br/>- verified active tuples from v_active_observations<br/>- longitudinal stats/setpoints/RCV shifts<br/>- medication plans &amp; active washouts<br/>- timeline events &amp; follow-up items"]
    DET_PACK --> LLM_STEW["2. Steward 2.0 Compiler (closed JSON schema):<br/>groups typed clinical assertions by organ system<br/>WITHOUT seeing prior snapshot prose;<br/>causal claims forbidden unless verbatim in clinician doc"]
    LLM_STEW --> GATE["3. Tuple-Level StewardIntegrityGate (H3):<br/>verifies {source_rid, subject, value, unit, comparator,<br/>observed_date, status, polarity} jointly against DB row;<br/>rejects unverified causal predicates"]
    GATE -- "Verified" --> SAVE_SNAP[("CAS publish in SQLCipher:<br/>demote old is_current=0 &amp; insert new is_current=1<br/>ONLY IF source_revision == latest")]
    GATE -- "Tuple mismatch" --> STRIP_OR_RETRY["Strip unverified tuple / 1 bounded repair"] --> SAVE_SNAP
```

### 3. Snapshot Storage Schema, Single-Current Index & Typed Fact Tuples (`H3`, `H10`, `H17`)

```sql
CREATE TABLE IF NOT EXISTS patient_clinical_state_snapshots (
    snapshot_id             TEXT    NOT NULL PRIMARY KEY CHECK (length(snapshot_id) = 36 AND snapshot_id = lower(snapshot_id)),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    version_number          INTEGER NOT NULL CHECK (version_number >= 1),
    source_revision         INTEGER NOT NULL CHECK (source_revision >= 1), -- monotonic per-patient vault write counter
    source_watermark_sha256 TEXT    NOT NULL CHECK (length(source_watermark_sha256) = 64),
    engine_bundle_version   TEXT    NOT NULL CHECK (length(engine_bundle_version) > 0),
    valid_until_utc         TEXT    NOT NULL, -- earliest clock boundary (washout end, pediatric birthday, or +24h cap)
    snapshot_json           TEXT    NOT NULL CHECK (json_valid(snapshot_json)),
    is_current              INTEGER NOT NULL DEFAULT 1 CHECK (is_current IN (0, 1)),
    created_at_utc          TEXT    NOT NULL,
    UNIQUE (patient_id, version_number)
) STRICT;

-- Enforces at most ONE active snapshot per patient and prevents out-of-order dual heads (H10):
CREATE UNIQUE INDEX IF NOT EXISTS ux_patient_clinical_state_single_current
    ON patient_clinical_state_snapshots(patient_id)
    WHERE is_current = 1;
```

Every assertion inside `snapshot_json` (`StewardClinicalPassportDto`) is stored as a **machine-validated fact tuple (`H3`)**:
- **Tuple-Bound Verification:** Each entry carries `{ SourceRid, ConceptOrSeriesId, AssertedValueText, AssertedUnitUcum, Comparator, EventDateLocal, LifecycleStatus, Polarity }`. `StewardIntegrityGate` validates **all fields jointly** against the referenced primary SQLite record — attaching a real `rid` to the wrong date, wrong unit, or promoting a `historical`/`resolved` finding to `active` fails verification deterministically.
- **Fact vs Association vs Hypothesis Separation (`H3`):** `Steward 2.0` may record observed facts and verified temporal sequences (*"ALT rose 28 days after atorvastatin start"*, backed by both timestamps), but **never** mints causal diagnoses (*"drug-induced hepatotoxicity"*) unless backed by a verified clinician diagnosis `rid`.
- **Trainer Boundary Separation (`H17`):** `PersonalTrainer` **never** reads `patient_clinical_state_snapshots` directly; it continues to hydrate the dedicated allowlisted `ReadOnlyMedicalTrainingProfileDto` via `ITrainerPatientScope.GetReadOnlyMedicalTrainingProfileAsync` (preserving exercise-relevant biomarker flags and recording the provenance receipt in `TrainerTurnLedger`).

---

## Part B. Flat Closed-Schema Query Tools & Sandboxed `code_exec`

Instead of dumping raw rows into every prompt, clinical specialists receive the compact `Steward 2.0` passport plus **four flat closed-schema record tools** and the **`code_exec` deterministic sandbox** (adopting `Mirobody`'s proven design that merges discovery and retrieval into one grammar to prevent empty-query model loops).

### 1. Four Patient-Pinned Record Query Tools

Every tool is closure-pinned to the active `patient_id` in C# (zero `userId` or `patientId` parameters exist on the schema). Data-gated registration hides any tool whose underlying domain currently holds zero rows for that patient.

| Tool | Closed Schema Parameters (`additionalProperties: false`) | Behavior & Return Envelope |
| :--- | :--- | :--- |
| **`query_health_indicators`** | `keywords` (`string[]`), `indicators` (exact `series_id[]`), `start` (`YYYY-MM-DD`), `end` (`YYYY-MM-DD`), `view` (`catalogue \| latest \| raw \| day \| week \| month \| stats \| trend \| longitudinal`) | **Single entry point for all labs, vitals, and symptoms.** Calling with empty `keywords` and `indicators` never errors — it returns the patient's **series catalogue** (display label, point count, first/last date) with `next_steps = use_indicators`. `stats` returns `count / min / max / avg / median / first / last / change`; `longitudinal` returns personal `Setpoint`, `prRI`, `RCV` shifts, and `Theil-Sen` slope; `raw` and bucket views cap rows (`50` / `92` per series) with a **top-of-output `cut` banner** so models never mistake truncation for missing history. Every row carries a citation `rid` and document/page provenance. |
| **`query_medications`** | `view` (`plan \| log \| history`), `keywords`, `start`, `end` | `plan` returns regimens active during the window; `history` returns full start, titration, and stop-reason chronology; `log` returns recorded dose events. |
| **`query_temporal_events`** | `anchor_series_or_event`, `start`, `end`, `window_days` (default `90`), `event_kinds` | Queries `clinical_timeline_events` to surface all medication changes, symptoms, diagnoses, and training load spikes surrounding an anchor event or biomarker shift. |
| **`query_clinical_documents`** | `keywords`, `document_ids`, `start`, `end` | Returns PII-scrubbed narrative report excerpts (imaging, pathology, specialist consultations) cited to `doc:<id>#p<page>`. |

### 2. Trusted Cohort Calculator (`compute_series_comparison`) vs Exploratory `code_exec` Sandbox (`H2`, `H4`)

Arbitrary JavaScript cannot be trusted to prove its own arithmetic (`return { mean_glucose: 4.8 }` would launder a fabricated constant if it automatically inherited trusted `source_rids`; `H2`). Therefore, v2 separates **trusted deterministic calculations** from **untrusted exploratory scratchpad scripts**:

1. **Trusted Entailment-Backed Cohort Tool (`compute_series_comparison` in `AiMedical.ClinicalEngine`):**
   - Closed declarative schema: `(series_id, window_a_start, window_a_end, window_b_start, window_b_end, metrics: ['count','mean','median','min','max','delta','pct_change'])`.
   - Executed 100% in C# `decimal` over `v_active_observations` (excluding censored `<`/`>` rows and reporting `ranges_differ` / method comparability).
   - Mints a cryptographic `CalculationProvenanceId` bound to `(operation, exact_input_rids, canonical_unit, exact_decimal_outputs)` accepted by `ClinicalEntailmentGate`.
2. **Exploratory `code_exec` Scratchpad (`DeterministicJsSandbox` on Pinned `Jint 4.x`; `H2`, `H4`):**
   - Useful for multi-step hypothesis exploration, sorting, and filtering over `data` and `results` injected as deeply frozen (`Object.freeze`) detached JSON snapshots.
   - **Zero Provenance Laundering (`H2`):** Outputs from `code_exec` are tagged `exploratory_untrusted` and **never** mint `CalculationProvenanceId`s. Any quantitative claim in the final synthesis must cite primary `obs:` rows or verified `ClinicalEngine` `calc:` receipts.
   - **Deterministic Cooperative Guardrails (`H4`):** Configured per call with `DisableClr()`, `Culture(CultureInfo.InvariantCulture)`, `TimeZone(TimeZoneInfo.Utc)`, ambient `Date` and `Math.random` deleted/replaced with deterministic refusal stubs, script length `<= 8,192` chars, `LimitRecursion(64)`, `RegexTimeoutInterval(250 ms)`, `LimitMemory(64 MiB)`, `MaxStatements(100_000)`, `TimeoutInterval(5 s)`, output buffer `<= 16 KiB`, and a process-wide `SemaphoreSlim` concurrency cap. (Documented accurately as cooperative managed-engine resource bounds rather than OS process isolation.)

---

## Part C. Two-Loop Crash-Safe Durable Runtime & Production Incident Fixes (`H5`, `H13`–`H17`)

### 1. Root-Cause Remediation for `2026-12-04` Production Failures

1. **Personal Trainer 2-Minute Timeout (`07:38:45` — `TimeoutException: SendAndWaitAsync timed out after 00:02:00`):**
   - *Fix (`H17`):* Server-side pre-hydration invokes `ITrainerPatientScope.GetTrainingDiaryAnalysisAsync` and `GetReadOnlyMedicalTrainingProfileAsync` **through the authorized scoped adapter and records both typed results + provenance receipts into `TrainerTurnLedger`** before `PersonalTrainerCoach` starts (satisfying `PersonalTrainerSafetyGate` without weakening prerequisite checks while saving 2–3 sequential LLM tool round-trips), paired with checkpointed async execution below.
2. **Service Shutdown Exception (`07:27:33` — `ObjectDisposedException: Linked1CancellationTokenSource` in `ManagedBotHostManager.DisposeAsync`):**
   - *Fix:* Atomic idempotency guard (`if (Interlocked.Exchange(ref _disposed, 1) != 0) return;`), an independent manager-owned worker `CancellationTokenSource`, and clean single `await using` disposal in `BotHostCommandLine`.

### 2. Crash-Safe Two-Loop Protocol: Inbox Relay, Lease Fencing, Auth Revalidation & Transactional Outbox (`H5`, `H13`–`H16`)

```mermaid
sequenceDiagram
    actor User as Telegram User
    participant Fast as Loop 1: Fast Ingress
    participant Ctrl as control.db (Inbox + Auth)
    participant Vault as medical.db (Jobs + Outbox)
    participant Worker as Loop 2: DurableJobProcessor
    participant LLM as Copilot / Model Backends

    User->>Fast: Incoming message
    Fast->>Ctrl: Atomic TX: processed_updates + inbound_update_inbox ('accepted_pending_dispatch')
    Fast->>Vault: Relay idempotent INSERT background_jobs (immutable input_envelope_json)
    Fast->>Ctrl: Mark inbox 'dispatched'
    Fast->>User: Live progress draft + [Stop] button (chat ingress lock released!)

    Worker->>Ctrl: Revalidate account active, binding, route &amp; allowlist_revision (H5)
    Worker->>Vault: Atomic claim with lease_owner_id + lease_generation++ (H14)
    Worker->>LLM: Execute stage; commit vault effects + job_effect_receipts + checkpoint atomically
    Note over Worker,Vault: If clarification needed: persist pending_elicitation_json + expiry ('awaiting_user_input')
    Worker->>LLM: Cross-model Safety / Entailment Gate
    Worker->>Vault: Persist verified_response_outbox_json &amp; set job_status = 'ready_to_deliver' (H15)
    Worker->>Ctrl: Final pre-send authorization revalidation (H5)
    Worker->>User: Deliver Rich Message + PNG charts
    Worker->>Vault: Guarded update (WHERE lease_generation = @gen) -> job_status = 'completed'
```

### 3. Durable Inbox, Lease-Fenced Jobs, Effect Receipts & Transactional Outbox DDL (`H5`, `H13`–`H16`)

In `control.db` (`H13` — eliminates lost updates if a crash occurs between dedup and vault job creation):
```sql
CREATE TABLE IF NOT EXISTS inbound_update_inbox (
    inbox_id           INTEGER NOT NULL PRIMARY KEY, -- matches processed_updates.update_id
    user_id            TEXT    NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
    patient_id         TEXT    NOT NULL,
    route_id           TEXT,
    topic_purpose      TEXT    NOT NULL,
    allowlist_revision INTEGER NOT NULL,
    envelope_json      TEXT    NOT NULL CHECK (json_valid(envelope_json)),
    relay_status       TEXT    NOT NULL CHECK (relay_status IN ('accepted_pending_dispatch', 'dispatched', 'aborted_revoked')),
    created_at_utc     TEXT    NOT NULL,
    updated_at_utc     TEXT    NOT NULL
) STRICT;
```

In per-user `medical.db` (`H5`, `H13`–`H16`):
```sql
CREATE TABLE IF NOT EXISTS background_jobs (
    job_id                       TEXT    NOT NULL PRIMARY KEY CHECK (length(job_id) = 36 AND job_id = lower(job_id)),
    patient_id                   TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    source_update_id             INTEGER NOT NULL,
    initiating_telegram_user_id  INTEGER NOT NULL,
    telegram_chat_id             INTEGER NOT NULL,
    message_thread_id            INTEGER NOT NULL,
    route_id                     TEXT,
    topic_purpose                TEXT    NOT NULL CHECK (topic_purpose IN ('clinical', 'personal_trainer')),
    dedicated_bot_user_id        INTEGER,
    auth_allowlist_revision      INTEGER NOT NULL,
    vault_mutation_seq_at_start  INTEGER NOT NULL DEFAULT 0,
    job_kind                     TEXT    NOT NULL CHECK (job_kind IN (
                                     'clinical_consultation',
                                     'trainer_coaching',
                                     'document_multimodal_ingest',
                                     'steward_rebuild'
                                 )),
    job_status                   TEXT    NOT NULL CHECK (job_status IN (
                                     'queued',
                                     'running',
                                     'awaiting_user_input',
                                     'ready_to_deliver',
                                     'completed',
                                     'cancelled_by_user',
                                     'cancelled_auth_revoked',
                                     'cancelled_on_restore',
                                     'failed'
                                 )),
    current_stage                TEXT    NOT NULL DEFAULT 'queued',
    input_envelope_json          TEXT    NOT NULL CHECK (json_valid(input_envelope_json)), -- immutable input (H13)
    checkpoint_json              TEXT    NOT NULL DEFAULT '{}' CHECK (json_valid(checkpoint_json)),
    pending_elicitation_json     TEXT    CHECK (pending_elicitation_json IS NULL OR json_valid(pending_elicitation_json)),
    elicitation_expires_at_utc   TEXT,
    verified_response_outbox_json TEXT   CHECK (verified_response_outbox_json IS NULL OR json_valid(verified_response_outbox_json)),
    delivered_message_id         INTEGER,
    lease_owner_id               TEXT,
    lease_generation             INTEGER NOT NULL DEFAULT 0 CHECK (lease_generation >= 0), -- fencing token (H14)
    lease_expires_at_utc         TEXT,
    progress_message_id          INTEGER,
    attempt_count                INTEGER NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    created_at_utc               TEXT    NOT NULL,
    updated_at_utc               TEXT    NOT NULL,
    completed_at_utc             TEXT,
    UNIQUE (telegram_chat_id, source_update_id),
    CHECK (job_status <> 'ready_to_deliver' OR verified_response_outbox_json IS NOT NULL),
    CHECK (job_status <> 'awaiting_user_input' OR (pending_elicitation_json IS NOT NULL AND elicitation_expires_at_utc IS NOT NULL))
) STRICT;

-- Idempotent side-effect ledger committed atomically with vault mutations & stage checkpoints (H14):
CREATE TABLE IF NOT EXISTS job_effect_receipts (
    job_id          TEXT NOT NULL REFERENCES background_jobs(job_id) ON DELETE CASCADE,
    step_key        TEXT NOT NULL CHECK (length(step_key) > 0),
    effect_entity_id TEXT NOT NULL,
    receipt_json    TEXT NOT NULL CHECK (json_valid(receipt_json)),
    created_at_utc  TEXT NOT NULL,
    PRIMARY KEY (job_id, step_key)
) STRICT;

CREATE INDEX IF NOT EXISTS ix_background_jobs_active
    ON background_jobs(job_status, created_at_utc)
    WHERE job_status IN ('queued', 'running', 'awaiting_user_input', 'ready_to_deliver');
```

### Operational Guarantees:
1. **Zero Lost Acceptance or Lost Delivery (`H13`, `H15`):** Startup recovery replays `inbound_update_inbox` (`accepted_pending_dispatch`) into `background_jobs` idempotently via `UNIQUE (telegram_chat_id, source_update_id)`, and retries `ready_to_deliver` outbox messages without re-running LLM inference.
2. **Fenced Leases & Idempotent Vault Side Effects (`H14`):** Workers claim jobs via atomic compare-and-swap incrementing `lease_generation` with a heartbeat TTL; every checkpoint/completion `UPDATE` asserts `WHERE job_id = @id AND lease_generation = @gen AND job_status NOT IN ('cancelled_by_user', 'cancelled_auth_revoked')`. Replayed steps return stored `job_effect_receipts` instead of duplicating workouts or routines.
3. **Revocation & Session Ordering Safety (`H5`, `H16`):** Authorization against `control.db` is re-verified at claim, resume, elicitation answer, and pre-delivery; active reasoning jobs for the same `(patient_id, topic_purpose)` execute strictly FIFO, refreshing baseline state if `vault_mutation_seq` advanced during a Loop 1 fast-path edit.

