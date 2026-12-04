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

### 2. Rebuild Triggers & Verification Pipeline

`Steward 2.0` rebuilds asynchronously in Loop 2 only when underlying primary data changes:
- a newly verified clinical document or lab report commits;
- a medication or supplement plan starts, changes dose, pauses, or stops;
- a new symptom, condition, allergy, or anthropometric reading is recorded.

When no primary table has changed since `source_watermark_sha256`, clinical turns read the verified snapshot in **0 ms with zero extra LLM calls**.

```mermaid
flowchart LR
    TRIG(["New verified primary data in medical.db"]) --> DET_PACK["1. Deterministic Fact Pack (C#):<br/>- all series with abnormal, prRI, or RCV drift<br/>- compact stats for stable series<br/>- active &amp; recently stopped medications<br/>- timeline events &amp; open follow-up items"]
    DET_PACK --> LLM_STEW["2. Steward 2.0 Compiler (closed JSON schema):<br/>organizes clinical picture by organ system<br/>WITHOUT seeing prior snapshot prose"]
    LLM_STEW --> GATE["3. Deterministic StewardIntegrityGate:<br/>- every item cites valid primary source_rids?<br/>- every numeric figure matches DB rows?<br/>- assertion polarity (present vs absent_negated) preserved?"]
    GATE -- "Verified" --> SAVE_SNAP[("Persist new version in<br/>patient_clinical_state_snapshots")]
    GATE -- "Defect detected" --> STRIP_OR_RETRY["Strip unverified item / 1 bounded repair"] --> SAVE_SNAP
```

### 3. Snapshot Storage Schema & Typed Contract

```sql
CREATE TABLE IF NOT EXISTS patient_clinical_state_snapshots (
    snapshot_id             TEXT    NOT NULL PRIMARY KEY CHECK (length(snapshot_id) = 36),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    version_number          INTEGER NOT NULL CHECK (version_number >= 1),
    source_watermark_sha256 TEXT    NOT NULL CHECK (length(source_watermark_sha256) = 64),
    snapshot_json           TEXT    NOT NULL CHECK (json_valid(snapshot_json)),
    is_current              INTEGER NOT NULL DEFAULT 1 CHECK (is_current IN (0, 1)),
    created_at_utc          TEXT    NOT NULL,
    UNIQUE (patient_id, version_number)
) STRICT;
```

`snapshot_json` deserializes to `StewardClinicalPassportDto`:
1. **Demographics, Clinical Mode & Verified Allergies / Contraindications** (each carrying `source_rids` and explicit polarity).
2. **Active Problems & Syndromes** (onset date, trajectory `improving | stable | worsening`, and `source_rids`).
3. **Priority Biomarker Trajectories** — every series flagged out-of-range, outside personal `prRI`, or exceeding `RCV` (latest value, personal `Setpoint`, `Theil-Sen` slope, specimen date, `rid`).
4. **Active Regimens, Recent Discontinuations & Biomarker Treatment Response** (including active assay-interference washout alerts such as Biotin).
5. **Open Follow-Up Checkpoints** (clinician-recommended repeat tests, target dates, or missing baseline demographics).
6. **Distilled Read-Only Trainer Safety Projection** (orthopedic, cardiovascular, and glycemic exercise constraints — **containing zero raw lab values or clinical prose**, preserving strict `ITrainerPatientScope` isolation).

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

### 2. In-Process Deterministic `code_exec` Calculation Sandbox (`.NET 10`)

Whenever a question requires custom arithmetic over queried records (for example: *"compare morning vs evening pulse pressure over 90 days"*, *"correlate weekly squat tonnage with CK levels"*, or *"compute mean fasting glucose 45 days before vs 45 days after dose titration"*):

1. The model calls `code_exec(code)` with standard ECMAScript/JavaScript.
2. **Automatic Grounded Data Injection:** `data` and `results` globals are populated directly from successful query tool calls in the current turn (keyed by `rid`), so the model never re-types numbers from display tables.
3. **Zero-Process, Zero-IO Managed Isolation:** Executed in-process via a hardened `Jint` engine instance created fresh per call:
   - `DisableClr()` — zero access to `.NET` types, reflection, filesystem, network sockets, environment variables, or ambient clocks;
   - **64 MiB** hard memory allocation ceiling;
   - **100,000** AST statement execution cap;
   - **5-second** wall-clock deadline;
   - automatic `(() => { ... })()` retry wrapper when a model emits top-level `return`.
4. Computed outputs inherit the input `source_rids` into the turn ledger so `ClinicalEntailmentGate` and `PersonalTrainerSafetyGate` verify provenance end-to-end. If no queried rows exist in the current turn, `code_exec` refuses execution rather than allowing fabricated constants.

---

## Part C. Two-Loop Asynchronous Durable Runtime & Production Incident Fixes

### 1. Root-Cause Remediation for `2026-12-04` Production Failures

Inspection of `journalctl -u aimed-bot.service` identified two production defects resolved permanently by this architecture:

1. **Personal Trainer 2-Minute Timeout (`07:38:45` — `TimeoutException: SendAndWaitAsync timed out after 00:02:00`):**
   - *Root Cause:* `PersonalTrainerCoach` started with an empty prompt context (aside from the active goal) and had to chain sequential tool round-trips (medical constraints, diary analytics, sports-medicine search, optional 5-stage physician consultation) plus generate a full routine JSON inside one rigid 120-second `SendAndWaitAsync` window.
   - *Fix in v2:*
     (a) **Upfront Deterministic Trainer Hydration:** pre-inject `TrainingDiaryAnalysisDto`, active goal, and the distilled read-only safety profile from `Steward 2.0` into the initial coach prompt (`~5 ms`), eliminating 2–3 sequential LLM tool round-trips;
     (b) **Checkpointed Asynchronous Execution** (below), replacing the brittle single-call timeout with per-stage budgets and live progress updates.
2. **Service Shutdown Exception (`07:27:33` — `ObjectDisposedException: Linked1CancellationTokenSource` in `ManagedBotHostManager.DisposeAsync`):**
   - *Root Cause:* Host teardown invoked `DisposeAsync()` more than once across `Host.DisposeAsync()` and synchronous `Host.Dispose()` while `_shutdownCts` was linked to an already-disposed `BackgroundService` stopping token.
   - *Fix:* Atomic idempotency guard (`if (Interlocked.Exchange(ref _disposed, 1) != 0) return;`), an independent manager-owned worker `CancellationTokenSource`, and clean single `await using` disposal in `BotHostCommandLine`.

### 2. AMIE-Style Two-Loop Execution Topology (Dialogue Loop + Durable Management Loop)

```mermaid
sequenceDiagram
    actor User as Telegram User
    participant Fast as Loop 1: Fast Ingress (under 2s)
    participant DB as SQLCipher: background_jobs
    participant Worker as Loop 2: DurableJobProcessor
    participant LLM as Copilot / Model Backends

    User->>Fast: Incoming message (complex question / scan / training program request)
    Fast->>Fast: Allowlist check, dedup & patient scope binding
    Fast->>DB: INSERT background_jobs (status = 'queued', payload)
    Fast->>User: Streaming draft / live progress card + [Stop] button
    Note over Fast,User: Chat ingress gate is released immediately! [Stop] taps &amp; quick commands run with zero head-of-line blocking

    Worker->>DB: Claim job (status = 'running', stage = 'triage')
    Worker->>LLM: Execute Stage 1 &amp; persist checkpoint_json
    Worker->>User: Update live stage draft ("analyzing longitudinal biomarker trends...")
    Worker->>LLM: Execute Stages 2..N (pauses in 'awaiting_user_input' if clarification needed)
    Worker->>LLM: Cross-model Safety / Entailment Verification Gate
    Worker->>DB: Mark status = 'completed'
    Worker->>User: Deliver verified Rich Message + in-memory PNG trend charts
```

### 3. Durable Background Job Schema (`background_jobs`)

```sql
CREATE TABLE IF NOT EXISTS background_jobs (
    job_id                  TEXT    NOT NULL PRIMARY KEY CHECK (length(job_id) = 36),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    telegram_chat_id        INTEGER NOT NULL,
    message_thread_id       INTEGER NOT NULL,
    dedicated_bot_user_id   INTEGER,
    job_kind                TEXT    NOT NULL CHECK (job_kind IN (
                                'clinical_consultation',
                                'trainer_coaching',
                                'document_multimodal_ingest',
                                'steward_rebuild'
                            )),
    job_status              TEXT    NOT NULL CHECK (job_status IN (
                                'queued',
                                'running',
                                'awaiting_user_input',
                                'completed',
                                'cancelled_by_user',
                                'failed'
                            )),
    current_stage           TEXT    NOT NULL DEFAULT 'queued',
    checkpoint_json         TEXT    NOT NULL DEFAULT '{}' CHECK (json_valid(checkpoint_json)),
    progress_message_id     INTEGER,
    attempt_count           INTEGER NOT NULL DEFAULT 0,
    created_at_utc          TEXT    NOT NULL,
    updated_at_utc          TEXT    NOT NULL,
    completed_at_utc        TEXT
) STRICT;

CREATE INDEX IF NOT EXISTS ix_background_jobs_active
    ON background_jobs(job_status, created_at_utc)
    WHERE job_status IN ('queued', 'running', 'awaiting_user_input');
```

### Operational Guarantees:
1. **Crash & Restart Resume:** If `aimed-bot.service` restarts mid-ingestion or mid-consultation, `DurableJobProcessor` resumes incomplete jobs from their last persisted `checkpoint_json` stage rather than dropping the user's request.
2. **Zero Head-of-Line Blocking on `Stop` or Clarifications:** Because long-running reasoning runs outside the synchronous ingress lock, tapping `[Stop]` or answering a clarifying prompt resolves in milliseconds.
3. **Debounced `Steward 2.0` Coalescing:** Uploading 4 lab PDFs back-to-back coalesces pending `steward_rebuild` jobs for the same `patient_id` into one clean pass after the final commit.

