# 13 — Declarative `$0/month` Static Telegram Mini App Agent UI Canvas (`ADR-013`)

- **Document ID:** `SPEC-13`
- **Status:** Approved Target Specification (`$0/month` Pure Static DigitalOcean Architecture)
- **Target Assemblies & Components:**
  - `AiMedical.Domain` (`Ui/` contracts, closed `IntakeQuestionCatalog` templates, deterministic projection DTOs, `MiniAppFragmentPayloadDto`, `MiniAppWebAppDataEnvelopeDto`, `PatientIntakeSubmissionRecord`)
  - `AiMedical.Storage` (`ui_sessions` with per-session CSPRNG `session_nonce` and `patient_intake_submissions` SQLCipher `STRICT` tables)
  - `AiMedical.Harness` (`present_intake_form` `collect` stage + deterministic outbox UI projections for `display_and_track` surfaces; zero `Storage`/`Host` dependencies)
  - `AiMedical.Bot.Host` (`MiniAppFragmentCodec`, `BotWebAppKeyboardButton` / `KeyboardButton.WithWebApp` reply keyboard + `ReplyKeyboardRemove`, `Message.WebAppData` mapping, `MiniAppSessionReducer`, conversational fallback)
  - `web/miniapp/` (`$0/month` 100% static ES2022 SPA + pinned self-hosted Telegram WebApp shim + vector exercise/anatomy SVG bundle on DigitalOcean Static Sites — **zero** compute, **zero** relay server, **zero** Docker container, **zero** `fetch()` calls)
  - `deploy/digitalocean/app.yaml` (`static_sites` only — `$0/month` DigitalOcean Starter Static Site tier)
- **Companion Specifications:** [`SPEC-01`](./01-onboarding-auth-and-isolation.md), [`SPEC-04`](./04-telegram-bot-and-cli-contracts.md), [`SPEC-08`](./08-sota-v2-architecture-and-mirobody-port.md), [`SPEC-10`](./10-multimodal-ingestion-and-longitudinal-dynamics.md), [`SPEC-11`](./11-steward-v2-tools-sandbox-and-async-runtime.md)

---

## 1. Motivation, Architectural Problem & `ADR-013` Policy Amendment

Plain chat messages and 64-byte Telegram `callback_data` buttons excel at natural conversation, but degrade on structured multi-field intake and live multi-step tracking across **all** specialist personas:

1. **General Physician, Dermatology & Pediatrics (`collect`):** Collecting 5–8 structured symptom questions (onset date, `0–10` pain/itch scale, affected zones on an anatomical body map, fever/red-flag toggles, active topical/oral medications) in a single clean mobile form instead of tedious multi-turn ping-pong.
2. **Multimodal HITL Lab Verification (`display_and_track`):** Reviewing and editing Vision-LLM-extracted laboratory table cells side-by-side before committing to `observations`.
3. **Diabetologist & Nutritionist (`collect` / `display_and_track`):** Exploring longitudinal biomarker curves (`Setpoint`, `prRI`, medication timeline markers) with touch tooltips or checking off daily meal/hydration/regimen items.
4. **Personal Trainer (`display_and_track`):** Executing a safety-approved strength session (e.g., *3 sets × 10 reps @ 82.5 kg*, bundled vector exercise & muscle SVG illustrations, per-set completion checkboxes, editable actual reps/load, automatic rest countdown timer persisted in `DeviceStorage`, and offline-capable pain safety hold) and submitting the completed batch back to the bot.

### 1.1 `$0/month` Pure Static Transport & Architectural Constraints

1. **Zero Cloud Compute / Zero Relay Server:**
   - Hosting any cloud relay container incurs monthly compute charges and operational state reconciliation. Instead, `web/miniapp/` deploys exclusively to **DigitalOcean Static Sites (`$0/month`)** with **zero** backend services, **zero** workers, **zero** databases, and **zero** browser `fetch()`/`XMLHttpRequest` calls (`connect-src` omitted under `default-src 'none'`).
2. **Outbound via `#p=` URL Fragment + `KeyboardButton.WithWebApp`:**
   - `AiMedical.Bot.Host` packs `{ v: 1, sid: ui_session_id, nonce: session_nonce, env: UiSurfaceEnvelopeDto }` using `DeflateStream` (raw deflate) + `Base64Url` strictly inside `{PublicBaseUrl}/#p=<base64url>` (`url.Length <= 4,096` chars; clean conversational fallback when oversized). Browsers never transmit `#fragment` bytes to DigitalOcean CDN logs.
   - Delivered via Telegram's `ReplyKeyboardMarkup` (`KeyboardButton.WithWebApp(text, new WebAppInfo(url))`, `ResizeKeyboard = true`, `OneTimeKeyboard = true`), which natively enables `Telegram.WebApp.sendData(json)` inside Private Chats, Private-Chat Forum Topics (`message_thread_id`), and Managed Specialist Bots!
3. **Mid-Session State Persistence & Inbound `Message.WebAppData`:**
   - While inside the Mini App, checked workout sets, edited reps/loads, active rest countdowns, and intake form drafts persist locally in `Telegram.WebApp.DeviceStorage` keyed by `sid` so locking the phone or switching apps never loses progress.
   - Tapping **Finish Workout / Save Progress / Submit Form / Confirm Table** serializes compact JSON (`<= 4,096` UTF-8 bytes) and invokes `Telegram.WebApp.sendData(json)`, which delivers an authenticated private-chat `Message.WebAppData` update directly to `AiMedical.Bot.Host`'s existing outbound Telegram Bot API long-poller (`ADR-001` — **zero** inbound ports!). Upon completion, `Bot.Host` replies with `ReplyKeyboardRemove`.
4. **Safety-Gate Non-Bypassability (`F1`):**
   - Allowing an LLM to author freehand actionable prescriptions (exercises, loads, medication instructions, or chart numbers) inside a UI tool schema is forbidden; `collect` uses closed `IntakeQuestionCatalog` template IDs and `display_and_track` uses 100% deterministic C# projectors over safety-approved domain artifacts.

### 1.2 `ADR-013` — Scoped Static Mini App Amendment & Explicit Threat Model (`F3`)

- **Policy Amendment (`ADR-013`):** Amends the v1 "no hosted Mini Apps" constraint strictly to authorize a **`$0/month` 100% static CDN bundle (`web/miniapp/`)** with **zero** cloud compute, **zero** relay servers, and **zero** cloud storage of PHI.
- **Unchanged Core Laws:**
  1. `{DataRoot}` SQLCipher vaults on the home server remain the **sole** authoritative store of health records.
  2. `Telegram.WebApp.CloudStorage` remains **strictly forbidden** (`SPEC-08` Section 4); transient UI drafts use local `DeviceStorage` only and clear on final completion.
  3. `AiMedical.Bot.Host` opens **zero** inbound ports (`TCP 443` outbound Telegram Bot API long-polling only).
- **Explicit Trust & Anti-Forgery Model:**
  - **DigitalOcean Static CDN:** Receives **only** `GET /`, `/assets/*`, and `/svg/*` requests — **zero** `#p=` fragment bytes (`Referrer-Policy: no-referrer`, zero external asset URLs), **zero** secrets, and **zero** API calls.
  - **`Message.WebAppData` Forgery Defense:** Because a modified Telegram client could synthesize an arbitrary `Message.WebAppData` payload from the user's own account, `Bot.Host` verifies **both** Telegram's authenticated private-chat `senderUserId`/`chatId`/`activeRoute` **and** constant-time equality of the 128-bit CSPRNG `ui_sessions.session_nonce` + `patient_id` + `topic_purpose` + `status` + `expires_at_utc` inside an atomic SQLCipher `BEGIN IMMEDIATE` CAS transaction — preventing forged, cross-patient, cross-compartment, or replayed submissions!

---

## 2. Pure Static `#fragment` + `DeviceStorage` + `WebApp.sendData` Protocol

```mermaid
sequenceDiagram
    autonumber
    participant Agent as Specialist / Outbox
    participant Host as AiMedical.Bot.Host<br/>(Home Server, SQLCipher)
    participant DO as DigitalOcean Static Site<br/>($0/mo CDN — Zero Compute)
    participant Client as Patient Telegram WebView<br/>(KeyboardButton.WithWebApp)
    participant TG as Telegram Bot API

    Agent->>Host: Verified Intake Request OR Entailment-Approved Outbox Artifact
    Host->>Host: Mint UUIDv7 ui_session_id & 128-bit CSPRNG session_nonce;<br/>Deflate+Base64Url pack { v: 1, sid, nonce, env } (<= 4096 chars);<br/>persist ui_sessions in SQLCipher
    Host->>TG: Send Message + ReplyKeyboardMarkup(KeyboardButton.WithWebApp)<br/>URL: https://miniapp.example/#p={base64url(deflate(json))}

    Client->>DO: GET / (browser strips #p=...; 0 PHI bytes sent to DigitalOcean)
    DO-->>Client: Static HTML/CSS/JS + vector SVGs (CSP: default-src 'none'; script-src 'self')
    Client->>Client: Synchronous /assets/boot.js extracts & scrubs ONLY p from location.hash<br/>preserving tgWebApp* params before /assets/telegram-web-app.js runs
    Client->>Client: DecompressionStream('deflate-raw') unpacks env -> restores DeviceStorage[sid] draft -> renders DOM via textContent

    loop Offline-Capable Local Interaction
        Client->>Client: Persist set checkboxes / reps / rest timer / form answers in DeviceStorage[sid];<br/>enforce immediate offline Safety Hold modal if pain >= 4/10
    end

    Client->>TG: Submit / Finish -> Telegram.WebApp.sendData(json <= 4096 B)
    TG-->>Host: Outbound getUpdates -> Message.WebAppData (authenticated senderUserId + chatId + threadId)
    Host->>Host: Verify <= 4096 B + constant-time session_nonce + patient_id + topic_purpose + TTL;<br/>execute BEGIN IMMEDIATE SQLCipher CAS reducer / intake provenance
    Host->>TG: Send localized confirmation + ReplyKeyboardRemove
```

### 2.1 Fragment Compression, Selective `#p=` Scrubbing & `session_nonce` Verification (`F4`, `F11`)

1. **`MiniAppFragmentCodec` (`Deflate` + `Base64Url`, `<= 4,096` chars):**
   - Packs `MiniAppFragmentPayloadDto { v: 1, sid: Guid, nonce: string, env: UiSurfaceEnvelopeDto }` with raw RFC 1951 deflate (`DeflateStream`) + URL-safe Base64 (`#p=<token>`).
   - Enforces `candidateUrl.Length <= 4,096`; if an unusually large table or routine exceeds `4,096` characters, `TryBuildLaunchUrl` deterministically returns `false` and `Bot.Host` falls back cleanly to standard Telegram inline buttons / conversational chat.
   - `BotSecretRedactor` automatically scrubs `#p=[A-Za-z0-9_-]+` from any diagnostic string before logging.
2. **External Same-Origin `/assets/boot.js` Selective `#fragment` Scrubbing (`F4`):**
   - To comply strictly with `script-src 'self'` (**zero** inline `<script>` blocks!), `<script src="/assets/boot.js"></script>` is the **first synchronous blocking script** in `<head>`, loaded **before** `/assets/telegram-web-app.js`.
   - `/assets/boot.js` parses `location.hash.slice(1)`, extracts and deletes **only** `p` into a one-time closure (`window.__aimedConsumeFragmentPayload()`), and writes the remaining `tgWebApp*` parameters back via `history.replaceState(...)` so `#p=` is **never** copied into `sessionStorage.__telegram__initParams` or leaked via browser history.
3. **Draft Persistence in `DeviceStorage` (`F11`):**
   - Mid-session progress (`sets`, `restEndEpochMs`, `answers`, `zones`, `tableRows`, `completedItemIds`) is stored locally in `Telegram.WebApp.DeviceStorage` under `aimed_draft_v1:<sid>` and cleared automatically on final submission (`workout_session_completed`, `form_submitted`, `editable_table_confirmed`, `checklist_completed`). Reopening the `KeyboardButton.WithWebApp` button seamlessly restores any unsent draft!
4. **Inbound `Message.WebAppData` Anti-Forgery Gate:**
   - Inbound `MiniAppWebAppDataEnvelopeDto { v: 1, sid, nonce, kind, payload }` must be `<= 4,096` UTF-8 bytes.
   - Inside SQLCipher, `SqliteUiSessionRepository` verifies `(ui_session_id == sid, CryptographicOperations.FixedTimeEquals(session_nonce, nonce), patient_id == activeRoute.PatientId, telegram_chat_id == update.ChatId, topic_purpose == activeRoute.TopicPurpose, status IN ('awaiting_submission', 'active'), nowUtc <= expires_at_utc)` under `BEGIN IMMEDIATE` CAS. Any mismatch appends a structured `miniapp_webapp_data_rejected` event to `security_audit_events` and drops the payload with zero state mutation.

---

## 3. Strict Separation: Model-Authored `collect` Intake vs Safety-Gated `display_and_track` Projections (`F1`)

To make **safety-gate bypass impossible (`F1`)**, LLMs are **never** allowed to author freehand prescriptions, dosages, exercise loads, or lab values inside UI blocks:

| Capability | Mode | How Surface Is Constructed | Safety & Entailment Gate |
| :--- | :--- | :--- | :--- |
| **`present_intake_form` Tool** (Available to GP, Dermatology, Pediatrics, Diabetologist, Nutritionist, Trainer) | `collect` | Model selects **only** server-owned question template IDs and catalog option IDs from `IntakeQuestionCatalog` (`symptom_onset`, `severity_scale`, `body_map`, `fever_check`, `pruritus_pain`, `recent_exposures_topicals`, `current_medications`, `training_schedule_equipment`) — **zero** freehand model-authored prose, labels, options, or callouts! | `100%` of rendered titles, question labels, option chips, units, and help text come from audited EN/RU/CS C# resource templates (`IntakeQuestionCatalog`), making pre-gate prescription/dosage injection impossible (`F1`). |
| **Workout Session Companion** (`workout_session_tracker`) | `display_and_track` | **100% Deterministic C# Projection** (`WorkoutUiSurfaceProjector`) built **exclusively** from `PersonalTrainerTurnResultDto.Draft.ProposedRoutine` **after** `PersonalTrainerSafetyGate` approves (`VerdictDecision.Allow`) and staged atomically inside `DurableOutboxPayload`! | Exercises, sets, reps, `TargetLoadKg`, `TargetRpe`, `RestSeconds`, pediatric guardrails, and `MultilingualExerciseLexicon` SVG `illustration_code`s are copied verbatim from the safety-approved `ProposedRoutine` (`routine_id` + `based_on_diary_through_utc`). Rejected/revised drafts never publish a UI surface. |
| **HITL Extraction Review Grid** (`editable_table`) | `display_and_track` | **100% Deterministic C# Projection** from `StagedExtractionDraftRecord` (`extractions` row in `awaiting_user_confirmation` after local PDF/header quarantine check). | Bound by composite FK `(patient_id, bound_extraction_id)` + `expected_revision`; commit runs full `PdfPatientIdentityEvaluator` + `StandardizationEngine` (`F14`). |
| **Interactive Biomarker / Training Explorer** (`timeseries_chart`) | `display_and_track` | **100% Deterministic C# Projection** from `ClinicalBiomarkerChartSpecDto` or `TrainingProgressionChartSpecDto` computed in C# `decimal` over `v_active_observations` / `workout_sets`. | Zero model-authored numbers; exact `decimal` strings + verified `Setpoint` / `prRI` / `RCV` / `clinical_timeline_events` markers. |
| **Regimen / Action Checklist** (`checklist_tracker`) | `display_and_track` | **100% Deterministic C# Projection** from active `medication_plans` or `ClinicalEntailmentGate`-approved `ActionPlan` claims. | Published only after `EntailmentVerdictDto.IsApproved == true` inside `DurableOutboxPayload`. |

> **Server-Injected Patient & Persona Header (`ADR-003`):** Because `LlmPromptPiiScrubber` strips civil names before LLM calls, `AiMedical.Bot.Host` deterministically injects `PatientHeaderBadge { PatientDisplayName, ExactAgeLabel, ClinicalMode, PersonaTitle, Locale }` into every `SurfaceEnvelope`. Every Mini App view pins this banner at the top (e.g., `Praktický lékař — Eva Nováková (6y, Pediatric)`).

---

## 4. Closed Component Schemas & Domain Validation (`F13`)

All strings render strictly via DOM `textContent` (zero `innerHTML`, zero Markdown-HTML, zero external URLs).

### 4.1 `collect` Intake Blocks (`present_intake_form`)

To guarantee that pre-verification `collect` forms **never** display unverified medical advice or imperative prescriptions (`F1`), models select fields by `template_id` from the C# `IntakeQuestionCatalog` (localized server-side into `en`, `ru`, `cs`):

1. **`form_group` (`maxItems: 15` catalog-backed fields):**
   Each field binds to a catalog `template_id` with typed validation rules:
   - `short_text` (`maxLength <= 200`) / `long_text` (`maxLength <= 800`)
   - `decimal_quantity`: `{ canonical_ucum_unit: 'Cel' | 'kg' | 'cm' | 'mm[Hg]' | '/min' | 'mg/dL' | 'mmol/L' | 'd' | 'h', min_dec, max_dec, step_dec }` — serialized as exact base-10 `decimal` strings (`"38.4"`), never IEEE-754 floats, and validated against hard physiological sanity bounds in C# (`F13`)!
   - `scale_0_10`: `{ min_label, max_label }` (integer `0..10` slider; defaults to `unanswered` until touched!).
   - `tri_state_boolean`: `{ yes_label, no_label, unsure_label }` — **never defaults to `false`** (`F13`)! Unanswered optional symptom questions serialize as `"unanswered"` so an untouched toggle is never recorded as `absent_negated` (`"denies fever"`).
   - `single_select` / `multi_select`: Catalog option IDs (`maxItems: 12`).
   - `local_date`: `{ min_date_iso, max_date_iso }` (`YYYY-MM-DD`, validated `<= today + 1d`).
2. **`body_map_selector`:**
   - Self-hosted anterior/posterior neutral human silhouette SVG (`adult` vs `pediatric` selected by `Bot.Host` from verified `PatientProfile.GetCurrentAge`, never model-guessed; `F13`).
   - Closed anatomical zone enum: `scalp`, `face_perioral`, `face_cheeks_forehead`, `eyes_periorbital`, `ears`, `neck_anterior`, `chest`, `abdomen_ruq`, `abdomen_luq`, `abdomen_rlq`, `abdomen_llq`, `upper_back`, `lower_back`, `shoulder_l`, `shoulder_r`, `arm_forearm_l`, `arm_forearm_r`, `hand_l`, `hand_r`, `hip_glute_l`, `hip_glute_r`, `thigh_knee_l`, `thigh_knee_r`, `calf_ankle_l`, `calf_ankle_r`, `foot_l`, `foot_r`.

### 4.2 `display_and_track` Projected Blocks

1. **`workout_session_tracker`:**
   - Projected from approved `TrainingRoutineProposalDto` (`WorkoutDay`): `{ routine_id, day_number, exercises: [{ exercise_code, display_name, movement_pattern, illustration_svg_id, coaching_cue, rest_seconds, sets: [...] }] }`.
   - **Bundled Exercise Illustrations:** `illustration_svg_id` maps deterministically from `exercise_code` / `movement_pattern` to static SVGs in `web/miniapp/public/svg/exercises/*.svg` (zero external network fetches).
   - **Client-Side Offline-First Pain & Red-Flag Safety Hold (`F12`):**
     - If the user logs pain `severity >= 4/10` OR checks an exertional warning symptom (`chest_pain_pressure`, `dizziness_near_syncope`, `severe_dyspnea`, `acute_joint_pop_instability`) in the inline `[Flag Pain / Symptom]` sheet, the **Mini App immediately transitions locally into a Safety Hold state** — pausing rest timers, locking remaining uncompleted sets on that movement/session, and displaying localized stop/medical-escalation instructions **even if the phone has zero network connectivity**!
     - Once delivered to `Bot.Host`, `ExertionalRedFlagDetector` / pain reducer persists the pain-flagged set, marks remaining session prescription held, and posts the localized safety notice in the Trainer topic.
2. **`editable_table` (HITL Lab/Document Review):**
   - Bound to `(patient_id, extraction_id, draft_revision)`. Supports editing `[included, name_text, value_text, unit_text, ref_range_text, printed_flag_text]` and confirming/discarding.
3. **`timeseries_chart` & `checklist_tracker`:**
   - Interactive high-DPI `<canvas>`/SVG explorer and regimen/habit checklist.

---

## 5. Durable Lifecycle, Atomic Single-Winner CAS & Clinical Entailment Provenance (`F5`, `F6`, `F7`, `F12`, `F14`)

### 5.1 Stage-Checkpointed `collect` Resumption Across Host Restarts (`F5`)

Because an in-memory `CopilotSession` tool continuation cannot survive a daemon restart (`F5`), `collect` executes as a **checkpointed Loop 2 job stage** (`SPEC-11`):

1. During Stage 1 (`ClinicalTriageRouter` or `TrainerIntake`), if structured form collection is requested, the stage returns a declarative `IntakeFormRequestDto` (or calls `present_intake_form`, which captures the validated spec).
2. `AiMedical.Bot.Host` atomically writes `ui_sessions` (`status = 'awaiting_submission'`) and transitions `background_jobs` to `job_status = 'awaiting_user_input'`, persisting `{ triagePlan, uiSessionId, stage: "post_intake_resume" }` in `checkpoint_json` fenced by `lease_generation`, then releases the turn gate in `< 2s`.
3. Whether `Bot.Host` stays running or restarts hours later, resolving the intake transitions `background_jobs` back to `queued`/`running` under a fresh lease and **resumes deterministically from Stage 2/3/4** — zero reliance on in-memory `TaskCompletionSource`!

### 5.2 Single-Winner Transactional Compare-and-Swap (`F6`)

Mini App submission (`form_submitted`), natural chat reply, user `Stop` cancellation, and TTL expiry all contend through **one** `BEGIN IMMEDIATE` SQLCipher transaction (`TryResolveIntakeSessionAtomicallyAsync`):

```sql
UPDATE ui_sessions
SET status = $terminal_status, -- 'completed' | 'superseded_by_chat' | 'cancelled' | 'expired'
    current_state_json = $winning_payload_json,
    updated_at_utc = $now_utc
WHERE ui_session_id = $ui_session_id
  AND patient_id = $patient_id
  AND status = 'awaiting_submission';
```

- Only the caller observing `changes() == 1` persists `patient_intake_submissions` and advances `background_jobs` (`WHERE job_id = $job_id AND job_status = 'awaiting_user_input'`). Losing concurrent arrivals return `already_resolved` with **zero** side effects.
- **Disambiguating Chat Replies (`F6`):** While `awaiting_submission` is active in a topic, cancellation phrases (`Stop` / `Отмени`) cancel the pending intake; unrelated chart/document uploads route normally without consuming the form; relevant text answers supersede and resolve the pending intake.

### 5.3 Admissible Patient-Reported Provenance (`intake-<uuid>`) & Post-Intake Red-Flag Re-Evaluation (`F7`, `F12`)

1. **Immutable `patient_intake_submissions` Record (`F7`):**
   - Winning `collect` submissions are validated in C# against `surface_spec_json` (`F13`), scrubbed for civil PII on free-text notes, and persisted to `medical.db.patient_intake_submissions` with canonical provenance ID `intake-<uuid>`.
   - `ClinicalTurnLedger.RecordIntakeSubmission` registers `intake-<uuid>` (distinct from clinician-verified `doc-<uuid>`, lab `obs:<uuid>`, and `EvidenceChunkId`).
   - `ClinicalEntailmentGate` explicitly accepts `intake-<uuid>` in `CalculationProvenanceIds` (or `PatientIntakeIds`) **strictly** for `ClinicalClaimKind.PatientObservation` claims (*"You reported a 3-day facial rash with 6/10 itching and no fever"*), while still forbidding `intake-<uuid>` from masquerading as laboratory results or practice-guideline evidence!
2. **Mandatory Post-Intake Red-Flag Re-Check (`F12`):**
   - Before running Stage 2/3/4 synthesis on a resolved intake submission, `ClinicalHarnessOrchestrator` **re-runs `ClinicalRedFlagDetector.Detect`** over the combined original message + structured intake answers (e.g., if the user checked `tri_state_boolean = yes` on `shortness_of_breath` or `lip_tongue_swelling`, or entered `39.2 Cel` in a `< 90d` infant!). If triggered, the turn immediately short-circuits to the deterministic emergency escalation banner!

### 5.4 Full Import Safety on `editable_table` Confirmation (`F14`)

 Confirming an `editable_table` Mini App surface **never** bypasses document identity or quarantine rules:
- `ui_sessions` enforces a composite ownership check to `extractions(patient_id, extraction_id)` and verifies `extractions.status == 'awaiting_user_confirmation'` and `draft_revision == expected_revision`.
- If the underlying document is still in `document_intake_staging` with a hard DOB conflict (`ADR-003` / `SPEC-04`), Mini App table confirmation is **blocked** (`hard_dob_quarantine_unoverridable`).
- Applying edited cells re-runs `ClinicalProseFactGate.ScrubVisionTableReadings` + `StandardizationEngine`, commits atomically to `observations`, increments `patients.vault_mutation_seq`, and schedules `Steward 2.0` rebuild!

---

## 6. SQLCipher Persistence Schema (`medical.db`)

```sql
CREATE TABLE IF NOT EXISTS ui_sessions (
    ui_session_id       TEXT    NOT NULL PRIMARY KEY
                        CHECK (length(ui_session_id) = 36 AND ui_session_id = lower(ui_session_id)),
    patient_id          TEXT    NOT NULL,
    parent_job_id       TEXT,
    bound_extraction_id TEXT,
    bound_routine_id    TEXT,
    telegram_chat_id    INTEGER NOT NULL,
    message_thread_id   INTEGER NOT NULL,
    topic_purpose       TEXT    NOT NULL
                        CHECK (topic_purpose IN ('clinical', 'personal_trainer', 'nutritionist', 'diabetologist', 'general')),
    mode                TEXT    NOT NULL
                        CHECK (mode IN ('collect', 'display_and_track')),
    primary_kind        TEXT    NOT NULL,
    session_nonce       TEXT    NOT NULL
                        CHECK (length(session_nonce) BETWEEN 20 AND 64),
    surface_spec_json   TEXT    NOT NULL CHECK (json_valid(surface_spec_json)),
    current_state_json  TEXT    NOT NULL DEFAULT '{}' CHECK (json_valid(current_state_json)),
    telegram_message_id INTEGER,
    status              TEXT    NOT NULL DEFAULT 'active'
                        CHECK (status IN ('awaiting_submission', 'active', 'safety_held', 'completed', 'superseded_by_chat', 'cancelled', 'expired', 'revoked')),
    created_at_utc      TEXT    NOT NULL,
    expires_at_utc      TEXT    NOT NULL,
    updated_at_utc      TEXT    NOT NULL,
    UNIQUE (patient_id, ui_session_id),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE CASCADE,
    FOREIGN KEY (patient_id, bound_extraction_id) REFERENCES extractions(patient_id, extraction_id) ON DELETE CASCADE,
    FOREIGN KEY (patient_id, bound_routine_id) REFERENCES training_routines(patient_id, routine_id) ON DELETE CASCADE
) STRICT;

CREATE TABLE IF NOT EXISTS patient_intake_submissions (
    submission_id          TEXT    NOT NULL PRIMARY KEY
                           CHECK (length(submission_id) = 36 AND submission_id = lower(submission_id)),
    patient_id             TEXT    NOT NULL,
    ui_session_id          TEXT,
    source_channel         TEXT    NOT NULL CHECK (source_channel IN ('mini_app_form', 'chat_fallback')),
    validated_answers_json TEXT    NOT NULL CHECK (json_valid(validated_answers_json)),
    submitted_at_utc       TEXT    NOT NULL,
    UNIQUE (patient_id, submission_id),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE CASCADE,
    FOREIGN KEY (patient_id, ui_session_id) REFERENCES ui_sessions(patient_id, ui_session_id) ON DELETE RESTRICT
) STRICT;
```

---

## 7. `$0/month` DigitalOcean Static Site Deployment, CSP & Configuration

### 7.1 Zero-Compute DigitalOcean App Spec (`deploy/digitalocean/app.yaml`)

`deploy/digitalocean/app.yaml` defines **only** a `static_sites` entry (`source_dir: web/miniapp`, `deploy_on_push: true` on `main`, `$0/month` Starter Static tier — **zero** `services`, **zero** `workers`, **zero** `databases`):
- **`Content-Security-Policy`:** `default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors https://web.telegram.org https://*.telegram.org;` (**zero `connect-src`** because the SPA makes zero network calls!).
- **`Referrer-Policy`:** `no-referrer` + `X-Content-Type-Options: nosniff`.
- **`MiniAppOptions` (`AIMED__MINIAPP__*`):**
  - `AIMED__MINIAPP__ENABLED` (`bool`, default `false`)
  - `AIMED__MINIAPP__PUBLICBASEURL` (`https://...` static CDN origin, required when `Enabled = true`)
  - `AIMED__MINIAPP__SESSIONTTLMINUTES` (`int`, `5..10080`, default `1440`)

### 7.2 Clean Architecture Layer Placement

- **`AiMedical.Domain`:** Pure records/enums (`IntakeQuestionCatalog`, `IntakeSubmissionValidator`, `UiSurfaceSpecDto`, `MiniAppFragmentPayloadDto`, `MiniAppWebAppDataEnvelopeDto`, `PatientIntakeSubmissionRecord`, `WebAppSessionClaimOutcome`) — zero SDK/HTTP/SQLite references.
- **`AiMedical.Harness`:** Exposes `present_intake_form` tool (`<= 1` call/turn); `ClinicalEntailmentGate` validates `intake-<uuid>` provenance strictly for `PatientObservation` claims; `ClinicalRedFlagDetector` re-evaluates structured intake answers — zero `Storage` or `Bot.Host` references.
- **`AiMedical.Storage`:** SQLCipher `STRICT` repositories (`SqliteUiSessionRepository` enforcing `session_nonce` constant-time equality, compartment binding, and `BEGIN IMMEDIATE` CAS).
- **`AiMedical.Bot.Host`:** `MiniAppFragmentCodec`, `BotWebAppKeyboardButton` (`KeyboardButton.WithWebApp` + `ReplyKeyboardRemove`), `TelegramBotClientAdapter.MapUpdate` (`Message.WebAppData`), deterministic projectors (`WorkoutUiSurfaceProjector`, `HitlTableUiSurfaceProjector`, `ChartUiSurfaceProjector`, `ChecklistUiSurfaceProjector`), and `MiniAppSessionReducer`.

---

## 8. Quantitative Acceptance & Security Gates

| Gate | Requirement |
| :--- | :--- |
| **`$0/month` Zero-Compute Static Origin** | `deploy/digitalocean/app.yaml` declares `static_sites` only (`0` containers/services/databases); `web/miniapp` contains `0` `fetch()`/`XMLHttpRequest` calls and `0` `connect-src` directives; `#p=` fragment is never transmitted to CDN |
| **Anti-Forgery & Compartment Isolation** | Forged `session_nonce`, wrong `patient_id`, wrong `TopicPurpose` compartment, expired TTL, or replayed `Message.WebAppData` (`> 4,096` bytes rejected upfront) are blocked atomically under `BEGIN IMMEDIATE` CAS and recorded in `security_audit_events` |
| **Zero Safety-Gate Bypass (`F1`, `F14`)** | `100%` of `workout_session_tracker`, `editable_table`, and `timeseries_chart` surfaces are projected deterministically in C# from safety-approved/quarantine-checked domain records; blocked `ProposedRoutine`s and hard-DOB-conflicted documents cannot publish or commit via Mini App |
| **Self-Hosted CSP & Hash Isolation (`F3`, `F4`)** | `0` third-party script/asset origins in CSP (`script-src 'self'`); synchronous `/assets/boot.js` strips `#p=` before `/assets/telegram-web-app.js` runs |
| **Clinical Grounding & Offline Safety Hold (`F7`, `F12`, `F13`)** | Submitted `collect` answers mint `intake-<uuid>` accepted by `ClinicalEntailmentGate` strictly for `PatientObservation`, re-run `ClinicalRedFlagDetector` before synthesis, preserve `"unanswered"` tri-state booleans, clear reply keyboards via `ReplyKeyboardRemove`, and trigger an immediate offline Safety Hold modal when workout pain `>= 4/10` is flagged |

---

## Appendix A — Design Audit Trail (`AR-13` + Pure Static Pivot)

| ID | Area | Resolution in `SPEC-13` |
| :--- | :--- | :--- |
| `F1` | **Safety-Gate Non-Bypassability** | Split into closed `present_intake_form` (`IntakeQuestionCatalog` template IDs only) + 100% deterministic C# projections from safety-approved outbox/staging records (Section 3) |
| `F3`/`F4` | **CSP & Fragment Isolation** | Self-hosted WebApp shim + vector SVGs under `script-src 'self'` (zero `connect-src`); synchronous `/assets/boot.js` strips `#p=` before `telegram-web-app.js` runs (Sections 2.1, 7.1) |
| `F5`/`F6` | **Restart-Safe Checkpoints & CAS** | Checkpointed `background_jobs` stage (`json_patch`) + single-winner `BEGIN IMMEDIATE` SQLCipher CAS across `Message.WebAppData`, chat fallback, `Stop`, and expiry (Sections 5.1, 5.2) |
| `F7`/`F12` | **Clinical Grounding & Safety Hold** | `patient_intake_submissions` (`intake-<uuid>`) for `PatientObservation` claims + post-intake `ClinicalRedFlagDetector` re-run + immediate offline workout Safety Hold modal at pain `>= 4/10` (Sections 4.2, 5.3) |
| `F13`/`F14` | **Domain Bounds & HITL Quarantine** | Exact `decimal` UCUM validation, `"unanswered"` tri-state booleans, server-derived pediatric silhouette, and non-overridable hard-DOB quarantine check on `editable_table` commit (Sections 4.1, 5.4) |
| `STATIC` | **`$0/month` Zero-Compute Transport** | Eliminated cloud relay server & Docker container completely in favor of DigitalOcean Static Sites + `#p=` Deflate/Base64Url fragment (`<= 4,096` chars) + `KeyboardButton.WithWebApp` + `DeviceStorage` + `WebApp.sendData()` -> `Message.WebAppData` verified against CSPRNG `session_nonce` (Sections 1.1, 2, 7.1) |
