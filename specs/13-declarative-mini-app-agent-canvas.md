# 13 — Declarative Telegram Mini App Agent UI Canvas & Two-Phase E2EE Relay (`ADR-013`)

- **Document ID:** `SPEC-13`
- **Status:** Approved Target Specification (Hardened After Adversarial Review `AR-13`, `F1`–`F18`)
- **Target Assemblies & Components:**
  - `AiMedical.Domain` (`Ui/` contracts, closed intake form schemas, deterministic projection DTOs, `PatientIntakeSubmissionRecord`)
  - `AiMedical.Storage` (`ui_sessions`, `ui_session_events`, and `patient_intake_submissions` SQLCipher `STRICT` tables)
  - `AiMedical.Harness` (`present_intake_form` `collect` stage + deterministic outbox UI projections for `display_and_track` surfaces; zero `Storage`/`Host` dependencies)
  - `AiMedical.Bot.Host` (`WebAppInfo` inline button transport, Two-Phase E2EE key release, outbound relay long-poller, atomic CAS reducer, conversational fallback)
  - `web/miniapp/` (Self-contained static TypeScript SPA + pinned self-hosted Telegram WebApp shim + vector exercise/anatomy SVG bundle on DigitalOcean)
  - `web/relay/` (Same-origin stateless ephemeral ciphertext mailbox on DigitalOcean App Platform — zero database, zero keys, zero bot tokens)
- **Companion Specifications:** [`SPEC-01`](./01-onboarding-auth-and-isolation.md), [`SPEC-04`](./04-telegram-bot-and-cli-contracts.md), [`SPEC-08`](./08-sota-v2-architecture-and-mirobody-port.md), [`SPEC-10`](./10-multimodal-ingestion-and-longitudinal-dynamics.md), [`SPEC-11`](./11-steward-v2-tools-sandbox-and-async-runtime.md)

---

## 1. Motivation, Architectural Problem & `ADR-013` Policy Amendment

Plain chat messages and 64-byte Telegram `callback_data` buttons excel at natural conversation, but degrade on structured multi-field intake and live multi-step tracking across **all** specialist personas:

1. **General Physician, Dermatology & Pediatrics (`collect`):** Collecting 5–8 structured symptom questions (onset date, `0–10` pain/itch scale, affected zones on an anatomical body map, fever/red-flag toggles, active topical/oral medications) in a single clean mobile form instead of tedious multi-turn ping-pong.
2. **Multimodal HITL Lab Verification (`display_and_track`):** Reviewing and editing 15–40 Vision-LLM-extracted laboratory table cells side-by-side before committing to `observations`.
3. **Diabetologist & Nutritionist (`collect` / `display_and_track`):** Exploring longitudinal biomarker curves (`Setpoint`, `prRI`, medication timeline markers) with touch tooltips or checking off daily meal/hydration/regimen items.
4. **Personal Trainer (`display_and_track`):** Executing a safety-approved strength session (e.g., *3 sets × 10 reps @ 82.5 kg*, bundled vector exercise & muscle SVG illustrations, per-set completion checkboxes, editable actual reps/load, automatic rest countdown timer, and offline-capable pain safety hold) where **each checked set streams back to the bot** without closing the view.

### 1.1 Why Naive Telegram `WebApp` Approaches Fail `ai-medical` Invariants

1. **`KeyboardButton.web_app` (`Telegram.WebApp.sendData`) Breaks Forum Topics & Live Sessions:**
   - Telegram only enables `WebApp.sendData()` when launched from a reply `KeyboardButton`. Reply keyboards cannot attach to individual specialist cards in Private-Chat Forum Topics (`message_thread_id > 0`) and **immediately close the Mini App upon calling `sendData()`**, making live set-by-set tracking impossible.
   - Launching via `InlineKeyboardButton.WithWebApp` works inside every Forum Topic and Managed Specialist Bot and keeps the Mini App open across interactions, **but** requires an HTTPS transport path.
2. **Home-Server Zero-Inbound-Port Invariant (`ADR-001`):**
   - `AiMedical.Bot.Host` runs behind NAT with **zero** inbound ports, reverse proxies, or public webhooks.
3. **Safety-Gate Bypass Risk (`F1`):**
   - Allowing an LLM to author freehand actionable prescriptions (exercises, loads, medication instructions, or chart numbers) inside a UI tool schema would bypass `PersonalTrainerSafetyGate` and `ClinicalEntailmentGate`.

### 1.2 `ADR-013` — Scoped Mini App Amendment & Explicit Threat Model (`F3`)

- **Policy Amendment (`ADR-013`):** Amends the v1 "no hosted Mini Apps" constraint strictly to authorize a **stateless static SPA (`web/miniapp/`) + memory-bounded ephemeral ciphertext relay (`web/relay/`)** under a single HTTPS origin (e.g., DigitalOcean App Platform).
- **Unchanged Core Laws:**
  1. `{DataRoot}` SQLCipher vaults on the home server remain the **sole** authoritative store of health records.
  2. `Telegram.WebApp.CloudStorage` remains **strictly forbidden** for storing plaintext or persistent PHI (`SPEC-08` Section 4).
  3. `AiMedical.Bot.Host` opens **zero** inbound ports (`TCP 443` outbound long-polling only).
- **Explicit Trust & Threat Model (`F3`):**
  - **`web/relay/` Compromise (Passive / Snapshot / Subpoena):** Yields **zero** plaintext PHI, **zero** `patient_id`/`user_id`, **zero** `TELEGRAM__BOTTOKEN`, and **zero** decryption keys. Even unredeemed mailboxes hold **zero** PHI ciphertext prior to Phase 2 host identity verification (`F2`).
  - **Trusted Code-Delivery Components:** Because `InlineKeyboardButton.WithWebApp` URLs pass through Telegram's Bot API and the WebView executes JavaScript served by `web/miniapp/`, **Telegram** and the **operator-deployed `web/miniapp/` static origin** are explicitly inside the active code-execution trust boundary. To minimize supply-chain exposure:
    - `web/miniapp/` is built deterministically in CI with published SHA-256 artifact digests and **self-hosts an audited, version-pinned Telegram WebApp bridge** (`script-src 'self'` — **zero** runtime `<script src="https://telegram.org/...">` third-party code execution).

---

## 2. Two-Phase Authenticated E2EE Rendezvous Protocol (`E2EE-UI-v2`)

To guarantee that **possessing or forwarding a Mini App URL never authorizes reading PHI** and that **`aimed user revoke` takes effect immediately before any unopened surface is disclosed (`F2`)**, `E2EE-UI-v2` separates **URL rendezvous bootstrap** from **host-verified PHI disclosure**:

```mermaid
sequenceDiagram
    autonumber
    participant Agent as Specialist / Outbox
    participant Host as AiMedical.Bot.Host<br/>(Home Server, SQLCipher)
    participant DO as DigitalOcean Same-Origin<br/>(/ Static SPA + /v1/* Relay)
    participant Client as Patient Telegram WebView<br/>(Forum Topic Inline Button)

    Agent->>Host: Verified Intake Request OR Entailment-Approved Outbox Artifact
    Host->>Host: Mint UUIDv7 ui_session_id, 128-bit mailbox_id & 256-bit K_boot;<br/>persist ui_sessions in SQLCipher (NO PHI sent to Relay yet!)
    Host->>DO: PUT /v1/mailboxes/{mailbox_id} (Auth: HostPublishToken)<br/>Body: { relayEpoch, clientCapSha256, ttlSeconds } (0 bytes of PHI!)
    Host->>Client: Send Rich Card + InlineKeyboardButton.WithWebApp<br/>URL: https://app.example/#m={mailbox_id}&k={base64url(K_boot)}

    Client->>DO: GET / (browser strips #fragment; 0 keys/PHI in HTTP logs)
    DO-->>Client: Self-contained SPA (/assets/boot.js first external script + WebApp shim + SVGs)
    Client->>Client: Synchronous external /assets/boot.js extracts & removes ONLY m, k from location.hash<br/>while preserving tgWebApp* params -> initializes WebApp shim

    Note over Client,Host: Phase 1 — Authenticated Control Handshake (Proves Telegram Identity)
    Client->>Client: Generate 128-bit launchNonceB64; frame { launchNonceB64, nonceB64, ciphertextB64 }<br/>encrypting { rawTelegramInitData } under K_c2s (AAD: "aimed-ui-v2|open|" + m + "|" + launchNonceB64)
    Client->>DO: POST /v1/mailboxes/{mailbox_id}/open (X-Client-Cap: T_client)
    Host->>DO: Outbound Long-Poll GET /v1/host/events?ackRelaySeq={contiguousAck}&epoch={epochId}
    DO-->>Host: Control open frame

    Note over Host,DO: Phase 2 — Host Identity, Revocation & Allowlist Gate -> PHI Release
    Host->>Host: Decrypt open frame -> Verify Telegram initData HMAC-SHA256<br/>with pinned bot_id token -> Verify user.id, Active status, allowlist_rev & TTL
    Host->>Host: Derive per-launch K_s2c(K_boot, launchNonceB64); frame { surfaceRev, nonceB64, ciphertextB64 }<br/>encrypting { PatientHeaderBadge, SurfaceSpec, currentState, lastSeq }
    Host->>DO: PUT /v1/mailboxes/{mailbox_id}/surface/{launchNonceB64} (max 4 slots, TTL 120s)
    Client->>DO: Poll/Wait GET /v1/mailboxes/{mailbox_id}/surface/{launchNonceB64}
    DO-->>Client: Authenticated SurfaceFrame
    Client->>Client: WebCrypto AES-GCM decrypt -> Render UI

    loop Contiguous Ordered Client Events (seq = lastSeq + 1)
        Client->>Client: Frame { seq, nonceB64, ciphertextB64 } encrypting { eventKind, delta, rawInitData } under K_c2s
        Client->>DO: POST /v1/mailboxes/{mailbox_id}/events (X-Client-Cap: T_client)
        Host->>DO: Outbound Long-Poll -> Decrypt -> Verify initData + contiguous seq
        Host->>Host: Atomic SQLCipher transaction: apply domain reducer / intake CAS<br/>+ advance last_processed_seq -> publish per-mailbox durableAckSeq
        Host->>DO: POST /v1/mailboxes/{mailbox_id}/ack { durableAckSeq, status }
        DO-->>Client: Signed host receipt (client clears queued seq <= durableAckSeq)
    end
```

### 2.1 Key Derivation (`HKDF-SHA256`), Explicit Wire Headers, Hash Scrubbing & Reload Semantics (`F4`, `F11`, `F15`, `F18`)

1. **Domain-Separated `HKDF-SHA256` Keys (`IKM = K_boot` [32 B], `Salt = mailbox_id` [16 B]) & Explicit Non-Circular Wire Headers:**
   - `T_client` (`info = "aimed-ui-v2:relay-cap"`, `32 B`): Capability token sent in `X-Client-Cap`; relay stores only `SHA256(T_client)` and compares in constant time.
   - `K_c2s` (`info = "aimed-ui-v2:c2s-aead"`, `32 B`): Encrypts **both** Phase 1 `open` control frames and Phase 3 interaction frames (`AES-256-GCM`, 96-bit CSPRNG `nonceB64`):
     - **Control `OpenFrame` Wire JSON:** `{ "launchNonceB64": "<22-char base64url 128-bit>", "nonceB64": "<16-char base64url 96-bit>", "ciphertextB64": "..." }` with `AAD = UTF8("aimed-ui-v2|open|" + mailbox_id + "|" + launchNonceB64)` and plaintext `{ "rawTelegramInitData": "..." }`.
     - **Interaction `EventFrame` Wire JSON:** `{ "seq": <int >= 1>, "nonceB64": "<16-char base64url>", "ciphertextB64": "..." }` with `AAD = UTF8("aimed-ui-v2|c2s|" + mailbox_id + "|" + seq)` and plaintext `{ "eventKind": "...", "delta": {...}, "rawTelegramInitData": "..." }`.
   - `K_s2c` (`info = "aimed-ui-v2:s2c-aead|" + launchNonceB64`, `32 B`): Per-launch server-to-client key:
     - **`SurfaceFrame` Wire JSON:** `{ "surfaceRev": <int >= 1>, "nonceB64": "<16-char base64url>", "ciphertextB64": "..." }` with `AAD = UTF8("aimed-ui-v2|s2c|" + mailbox_id + "|" + launchNonceB64 + "|" + surfaceRev)`. All metadata needed to construct `AAD` (`launchNonceB64`, `surfaceRev`, `seq`) rides in the cleartext JSON frame header and is cryptographically authenticated by `AES-256-GCM` `AAD` — eliminating circular metadata dependencies and preventing stale `surfaceRev` rollback (`F15`).
2. **External Same-Origin `/assets/boot.js` Selective `#fragment` Scrubbing (`F4`):**
   - Telegram clients pass launch parameters (`tgWebAppData`, `tgWebAppVersion`, `tgWebAppPlatform`, `tgWebAppThemeParams`) in the URL fragment, and Telegram's `telegram-web-app.js` copies parsed hash parameters into `sessionStorage.__telegram__initParams`.
   - To comply strictly with `script-src 'self'` (**zero** inline `<script>` blocks!), `<script src="/assets/boot.js"></script>` is the **first synchronous blocking script** in `<head>`, loaded **before** `/assets/telegram-web-app.js`. `/assets/boot.js` parses `location.hash.slice(1)`, extracts and deletes **only** `m` and `k` into module-scoped private memory, writes the remaining `tgWebApp*` fragment back via `history.replaceState(null, "", location.pathname + location.search + (remainingHash ? "#" + remainingHash : ""))`, and then `/assets/telegram-web-app.js` initializes cleanly. `K_boot` is **never** copied into `__telegram__initParams`, `localStorage`, or `DeviceStorage`.
   - **Cross-Client Verification Gate (`F4`):** Release QA must verify custom `#m=...&k=...` coexistence with `tgWebAppData` across all five official Telegram clients (`iOS`, `Android`, `Desktop`, `Web A`, `Web K`); if any client strips custom hash keys, `m` (non-secret opaque ID) rides in path `/s/{mailbox_id}` while `k` rides in `#k=...`.
3. **Zero-Stored-Key Reload & Reopen Contract (`F11`):**
   - **Zero Key Persistence in Browser Storage:** Raw `K_boot`, `K_c2s`, and `T_client` are held **strictly in JavaScript heap memory** for the lifetime of the page load (never written to `sessionStorage`, `localStorage`, `IndexedDB`, or `DeviceStorage`). Pending unsent deltas may be encrypted in `DeviceStorage` under `K_local = HKDF(K_boot, mailbox_id, "aimed-ui-v2:local-queue")` (`AAD = mailbox_id + "|" + seq`).
   - **Reopen from Telegram Button (Primary Recovery Path):** If the user closes, refreshes, or kills the WebView, tapping the `[Open ...]` button on the Telegram card launches a fresh URL carrying `#m=&k=`. The SPA executes a fresh Phase 1/2 handshake (receiving `Bot.Host`'s latest `currentState` + `lastProcessedSeq`), re-derives `K_local` from `K_boot` in memory, decrypts any locally queued `DeviceStorage` deltas with `seq > lastProcessedSeq`, and flushes them in contiguous order! If a user triggers an in-place browser `reload()` after `#k=` was scrubbed, the SPA displays a localized `"Tap the button in Telegram to reconnect — your progress is saved"` prompt.
4. **Pinned Bot Credential & Explicit `initData` Lifetime Predicate (`F18`):**
   - `ui_sessions` records `authenticating_bot_user_id` (`0` for coordinator bot, or the exact `ManagedSpecialistBotRecord.ManagedBotUserId` when created inside a dedicated specialist bot). `Bot.Host` resolves the HMAC key strictly from that pinned bot's stored credential — **never** from client-supplied fields or cross-bot fallback. If a managed bot token is rotated, active `ui_sessions` for that bot are invalidated and re-issued on next turn.
   - **Timestamp Predicate:** Let `t_auth` be `initData.auth_date` (UTC), `t_created` be `ui_session.created_at_utc`, `t_exp` be `ui_session.expires_at_utc`, and `skew = 60s`. `Bot.Host` requires:
     $$t_{\text{auth}} \le t_{\text{now}} + \text{skew} \quad \land \quad t_{\text{now}} \le t_{\text{exp}} \quad \land \quad t_{\text{now}} - t_{\text{auth}} \le 4\text{ hours}$$
     If a user keeps a `24h` workout card and taps `[Open Workout]` `6` hours later, Telegram generates a **fresh** `initData` with a new `t_auth ≈ t_now`, which satisfies all three predicates cleanly!
   - **Silent Unauthorized Drop (`F2`):** Failed `initData`, mismatched `user.id`, or revoked-account handshakes return a generic opaque `403` to the WebView and log to `security_audit_log` — **never** sending unsolicited Telegram messages (`ADR-002` zero-oracle posture).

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
    ui_session_id              TEXT    NOT NULL PRIMARY KEY
                               CHECK (length(ui_session_id) = 36 AND ui_session_id = lower(ui_session_id)),
    patient_id                 TEXT    NOT NULL,
    parent_job_id              TEXT,
    bound_extraction_id        TEXT,
    bound_routine_id           TEXT,
    telegram_chat_id           INTEGER NOT NULL,
    message_thread_id          INTEGER NOT NULL,
    authenticating_bot_user_id INTEGER NOT NULL DEFAULT 0, -- 0 = coordinator bot; >0 = pinned ManagedSpecialistBot
    topic_purpose              TEXT    NOT NULL
                               CHECK (topic_purpose IN ('clinical', 'personal_trainer', 'nutritionist', 'diabetologist')),
    mode                       TEXT    NOT NULL
                               CHECK (mode IN ('collect', 'display_and_track')),
    primary_kind               TEXT    NOT NULL,
    mailbox_id                 TEXT    NOT NULL UNIQUE
                               CHECK (length(mailbox_id) BETWEEN 20 AND 32),
    boot_key_b64               TEXT    NOT NULL,
    surface_rev                INTEGER NOT NULL DEFAULT 1 CHECK (surface_rev >= 1),
    surface_spec_json          TEXT    NOT NULL CHECK (json_valid(surface_spec_json)),
    current_state_json         TEXT    NOT NULL DEFAULT '{}' CHECK (json_valid(current_state_json)),
    telegram_message_id        INTEGER,
    last_processed_seq         INTEGER NOT NULL DEFAULT 0 CHECK (last_processed_seq >= 0),
    last_published_relay_epoch TEXT,
    status                     TEXT    NOT NULL DEFAULT 'active'
                               CHECK (status IN ('awaiting_submission', 'active', 'safety_held', 'completed', 'superseded_by_chat', 'cancelled', 'expired', 'revoked')),
    created_at_utc             TEXT    NOT NULL,
    expires_at_utc             TEXT    NOT NULL,
    updated_at_utc             TEXT    NOT NULL,
    UNIQUE (patient_id, ui_session_id),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE CASCADE,
    FOREIGN KEY (patient_id, bound_extraction_id) REFERENCES extractions(patient_id, extraction_id) ON DELETE CASCADE,
    FOREIGN KEY (patient_id, bound_routine_id) REFERENCES training_routines(patient_id, routine_id) ON DELETE CASCADE
) STRICT;

CREATE TABLE IF NOT EXISTS ui_session_events (
    ui_session_id       TEXT    NOT NULL,
    patient_id          TEXT    NOT NULL,
    seq                 INTEGER NOT NULL CHECK (seq >= 1),
    payload_sha256_hex  TEXT    NOT NULL CHECK (length(payload_sha256_hex) = 64),
    event_kind          TEXT    NOT NULL,
    processed_at_utc    TEXT    NOT NULL,
    PRIMARY KEY (ui_session_id, seq),
    FOREIGN KEY (patient_id, ui_session_id) REFERENCES ui_sessions(patient_id, ui_session_id) ON DELETE CASCADE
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

## 7. Reliable At-Least-Once Relay Protocol, Contiguous `seq` & Memory Quotas (`F8`, `F9`, `F10`, `F16`, `F17`)

### 7.1 Same-Origin DigitalOcean Routing & CORS (`F16`)

On DigitalOcean App Platform, both components mount under **one** HTTPS domain:
- `/*` -> `web/miniapp` Static Site (`Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors https://web.telegram.org https://*.telegram.org;`, `Referrer-Policy: no-referrer`).
- `/v1/*` -> `web/relay` container (**same origin** — zero browser CORS preflights needed!). If an operator configures separate origins, `web/relay` enforces an exact-match `AllowedOrigin` (`Access-Control-Allow-Origin: <exact>`, `Vary: Origin`, unauthenticated `OPTIONS` allowing `GET, POST`, `X-Client-Cap, Content-Type`).

### 7.2 Relay Epoch Reconciliation, Contiguous `seq` & Durable Host Receipts (`F8`, `F9`, `F10`)

1. **Relay Epoch & Automatic Re-Registration (`F10`):**
   - On startup, `web/relay` generates a random 128-bit `relayEpochId` returned on every `/v1/host/*` call.
   - Whenever `AiMedical.Bot.Host` connects (or observes a changed `relayEpochId` after a DigitalOcean redeploy/restart), `Bot.Host` queries all non-expired `ui_sessions` (`status IN ('awaiting_submission', 'active')`) from SQLCipher and idempotently re-provisions their mailbox metadata (`PUT /v1/mailboxes/{mailboxId}`)! If a client opens a link mid-redeploy and hits `404`, it retries with backoff (`1s, 2s, 4s`) while `Bot.Host` reconciles.
2. **Separated Control (`open`) vs State (`events`) Handlers & Contiguous Global Prefix Ack (`F8`):**
   - Relay assigns a monotonic per-epoch integer `relaySeq` (`1, 2, ...`) to every inbound envelope across two distinct kinds:
     - **`kind = "open"` (Control Handshake):** Keyed idempotently on `Bot.Host` by `(mailbox_id, launchNonceB64)` without touching `ui_session_events` (`seq >= 1`). `Bot.Host` validates `initData` and writes `PUT /v1/mailboxes/{mailboxId}/surface/{launchNonceB64}`. Each mailbox retains at most `4` active `launchNonceB64` surface slots (`TTL = 120s`, oldest slot evicted) so repeated/concurrent opens are idempotent and bounded.
     - **`kind = "event"` (`seq >= 1` Interaction):** Processed inside an atomic SQLCipher transaction recording `(ui_session_id, seq, payload_sha256_hex)` in `ui_session_events` and advancing `ui_sessions.last_processed_seq`.
   - **Contiguous Prefix `ackRelaySeq`:** `GET /v1/host/events?ackRelaySeq={contiguousAck}&epoch={epochId}&waitSeconds=25` deletes **only** relay items with `relaySeq <= contiguousAck` (matching `epochId`), where `Bot.Host` advances `contiguousAck` strictly to the **largest contiguous `relaySeq` prefix** whose items have all either committed durably in SQLCipher (`event`), completed Phase 2 response (`open`), or been terminally rejected (`400/403/409`) — **never** skipping an earlier uncommitted/retried delivery! Independently, `Bot.Host` posts per-mailbox `{ durableAckSeq: ui_sessions.last_processed_seq }` so the client only purges `DeviceStorage` entries `<= durableAckSeq`.
3. **Strict Contiguous Per-Session Sequence & Conflict Detection (`F9`):**
   - Client sends strictly single-flight `seq = 1, 2, 3...`.
   - On `Bot.Host`:
     - If `seq <= last_processed_seq`: looks up `ui_session_events(ui_session_id, seq)`. If `payload_sha256_hex` matches, it is a harmless network retry -> re-emits `durableAckSeq` with zero duplicate mutation. If `payload_sha256_hex` differs (split-tab conflict), rejects with `409 ConflictSeqNeedsResync` carrying authoritative `{ lastProcessedSeq, currentStateCiphertext }`!
     - If `seq > last_processed_seq + 1`: rejects with `409 GapDetected { expectedSeq: last_processed_seq + 1 }` — **never** advancing `last_processed_seq` past a gap!
4. **Hard Global Byte Accounting & Backpressure (`F17`):**
   - `web/relay` enforces `MaxRequestBodySize = 65,536` bytes at the Kestrel/HTTP socket layer **before** buffering/Base64 decoding, `MaxTotalMemoryBytes = 128 MiB` globally (`Interlocked` byte counter across all mailboxes), max `2,048` active mailboxes, max `48 KiB` surface ciphertext, and max `32` unacknowledged events (`<= 8 KiB` each) per mailbox.
   - Unacknowledged client events are **never** silently LRU-evicted; if a mailbox or global byte quota is full, `POST` returns `429 Too Many Requests` (`Retry-After: 5`) so the client retains the event in its local encrypted queue until `Bot.Host` drains and acknowledges!
   - On `aimed user revoke`, `Bot.Host` immediately calls `DELETE /v1/mailboxes/{mailboxId}` (`F2`).

### 7.3 Clean Architecture Layer Placement

- **`AiMedical.Domain`:** Pure records/enums (`IntakeFormSpecDto`, `UiSurfaceProjectionDto`, `PatientIntakeSubmissionRecord`, `IntakeSurfaceValidator`) — zero SDK/HTTP/SQLite references.
- **`AiMedical.Harness`:** Exposes `IMiniAppIntakeBridge` port and `present_intake_form` tool; `ClinicalEntailmentGate` validates `intake-<uuid>` provenance — zero `Storage` or `Bot.Host` references.
- **`AiMedical.Storage`:** SQLCipher `STRICT` repositories (`SqliteUiSessionRepository`).
- **`AiMedical.Bot.Host`:** `E2eeMiniAppCryptoCodec`, `RelayLongPollingBackgroundService`, `WorkoutUiSurfaceProjector`, `TelegramBotClientAdapter` (`InlineKeyboardButton.WithWebApp`).

---

## 8. Quantitative Acceptance & Security Gates

| Gate | Requirement |
| :--- | :--- |
| **Zero Unauthenticated PHI Disclosure (`F2`)** | Unopened relay mailboxes contain `0` bytes of PHI ciphertext; opening a forwarded `#m=&k=` URL from a second Telegram account or after `aimed user revoke` yields `403` and `0` decrypted surface bytes |
| **Zero Safety-Gate Bypass (`F1`, `F14`)** | `100%` of `workout_session_tracker`, `editable_table`, and `timeseries_chart` surfaces are projected deterministically in C# from safety-approved/quarantine-checked domain records; blocked `ProposedRoutine`s and hard-DOB-conflicted documents cannot publish or commit via Mini App |
| **Self-Hosted CSP & Hash Isolation (`F3`, `F4`)** | `0` third-party script/asset origins in CSP (`script-src 'self'`); `sessionStorage.__telegram__initParams` contains `0` bytes of `k` across iOS, Android, Desktop, Web A, and Web K |
| **Crash, Redeploy & Gap Resilience (`F5`, `F6`, `F8`, `F9`, `F10`)** | Zero lost events across simulated `web/relay` container restart and mid-batch `Bot.Host` crash; out-of-order `seq=2` before `seq=1` never drops `seq=1`; concurrent chat + Mini App submit resolves exactly once via SQLite CAS |
| **Clinical Grounding & Offline Safety Hold (`F7`, `F12`, `F13`)** | Submitted `collect` answers mint `intake-<uuid>` accepted by `ClinicalEntailmentGate`, re-run `ClinicalRedFlagDetector` before synthesis, preserve `"unanswered"` tri-state booleans, and trigger an immediate offline client-side Safety Hold when workout pain `>= 4/10` is flagged |

---

## Appendix A — Adversarial Review Audit Trail (`AR-13`)

| ID | Severity | Adversarial Finding Summary | Resolution in `SPEC-13` |
| :--- | :--- | :--- | :--- |
| `F1` | **CRITICAL** | Freehand LLM `workout_session_tracker` / `callout` / chart blocks could contradict `PersonalTrainerSafetyGate` or `ClinicalEntailmentGate` | Split into neutral `present_intake_form` (`collect` only) + 100% deterministic C# projections from gate-approved outbox/staging records (Section 3) |
| `F2` | **HIGH** | Single-phase URL `#m=&k=` allowed anyone with a forwarded link (or recently revoked account) to read decrypted PHI | Replaced with Two-Phase Rendezvous: Relay holds `0` PHI until client proves `initData` HMAC & active allowlist to `Bot.Host`, plus immediate `DELETE` on revoke (Section 2) |
| `F3` | **HIGH** | "Zero-knowledge" overstated against active JS origin compromise; external `telegram.org` script violated zero-third-party claim | Documented explicit active-JS trust boundary, self-hosted pinned WebApp shim, and locked CSP to `script-src 'self'` (Sections 1.2, 7.1) |
| `F4` | **HIGH** | Scrubbing whole `location.hash` broke `tgWebAppData`, while running SDK first leaked `k` into `sessionStorage.__telegram__initParams` | External synchronous `/assets/boot.js` selectively strips only `m` and `k` before WebApp shim init + 5-client QA gate (Section 2.1) |
| `F5` | **HIGH** | In-memory `TaskCompletionSource` tool call cannot survive `Bot.Host` restart during `awaiting_user_input` | Modeled `collect` as a checkpointed `background_jobs` stage resuming deterministically from SQLCipher (Section 5.1) |
| `F6` | **HIGH** | Race between concurrent chat reply, Mini App submit, `Stop`, and expiry lacked a single atomic winner | Enforced single-winner `BEGIN IMMEDIATE` SQLite CAS on `ui_sessions.status = 'awaiting_submission'` (Section 5.2) |
| `F7` | **HIGH** | `collect` form answers lacked ledger provenance IDs, causing `ClinicalEntailmentGate` `UNGROUNDED_CLAIM` rejections | Added `patient_intake_submissions` (`intake-<uuid>`) hydrated into `ClinicalTurnLedger` for `PatientObservation` claims (Section 5.3) |
| `F8` | **HIGH** | Implicit cursor read deletion lost events on mid-batch `Bot.Host` crash or premature client queue purge | Explicit post-commit `ackRelaySeq` + host-signed `durableAckSeq` receipt before client queue deletion (Section 7.2) |
| `F9` | **HIGH** | `seq > last_processed_seq` permanently dropped delayed earlier events (`seq=1` after `seq=2`) | Strict contiguous `seq == last_processed_seq + 1` with `ui_session_events` SHA-256 retry dedup & `409` gap/conflict resync (Section 7.2) |
| `F10` | **HIGH** | RAM-only relay restart/eviction orphaned unopened surfaces and dropped unacked events | Added `relayEpochId` auto-republish from SQLCipher + banned eviction of unacked events in favor of `429` backpressure (Section 7.2) |
| `F11` | **HIGH** | Scrubbing `K_ui` left reloaded WebViews unable to decrypt `DeviceStorage` drafts | Zero browser-stored keys; reopening the Telegram button re-derives `K_local` from `K_boot`, restores `currentState`, and flushes queued `DeviceStorage` deltas (Section 2.1) |
| `F12` | **HIGH** | Post-form red flags bypassed initial triage detector; offline workout pain flags waited on unreachable host | Mandatory `ClinicalRedFlagDetector` re-run on intake resume + immediate offline client-side Safety Hold modal on pain `>= 4/10` (Sections 4.2, 5.3) |
| `F13` | **HIGH** | Model-authored form bounds lacked domain/unit/pediatric validation; default `false` forged symptom denials | Exact `decimal` UCUM validation in C#, `tri_state_boolean` defaulting to `"unanswered"`, server-derived pediatric silhouette (Section 4.1) |
| `F14` | **HIGH** | `editable_table` confirmation bypassed hard-DOB mismatch quarantine and composite FK ownership | Composite FK `(patient_id, bound_extraction_id)` + revision check + non-overridable hard-DOB block + Steward invalidation (Section 5.4) |
| `F15` | **MEDIUM** | `surface_rev` in AAD alone did not prevent replay of an older revision ciphertext | Bound `K_s2c` and `AAD` to client's per-open CSPRNG `launch_nonce` (Section 2.1) |
| `F16` | **MEDIUM** | Separate relay origin lacked CORS `OPTIONS` specification for custom `X-Client-Cap` header | Mounted SPA (`/*`) and Relay (`/v1/*`) same-origin on DigitalOcean App Platform + specified exact-origin CORS fallback (Section 7.1) |
| `F17` | **MEDIUM** | `10,000 × 64 KiB + events` allowed >10 GiB RAM exhaustion on cheap DigitalOcean instances | Enforced socket-level `64 KiB` body cap, `128 MiB` global `Interlocked` byte ceiling, `2,048` mailboxes, and `429` backpressure (Section 7.2) |
| `F18` | **MEDIUM** | Managed-bot HMAC token lookup and `initData` timestamp inequality were underspecified | Pinned `authenticating_bot_user_id` on `ui_sessions` and defined exact `t_auth` / `t_exp` predicates (Section 2.1) |
| `F19` | **HIGH** | Second-pass: AEAD `AAD` required `launch_nonce` / `surface_rev` that were only inside ciphertext; inline `boot.js` conflicted with `script-src 'self'` | Added explicit cleartext header frames (`OpenFrame`, `SurfaceFrame`, `EventFrame`) bound into `AAD` and made `/assets/boot.js` the first external synchronous script (Section 2.1) |
| `F20` | **HIGH** | Second-pass: `open` handshakes collided with `ui_session_events` (`seq >= 1`), `ackRelaySeq` could skip stalled items, and SQLite composite `ON DELETE SET NULL` failed `patient_id NOT NULL` | Separated `kind="open"` control handler (`max 4` slots, `120s` TTL), defined `ackRelaySeq` as strict contiguous global prefix, changed composite FK to `ON DELETE RESTRICT`, and locked `present_intake_form` to server-owned `IntakeQuestionCatalog` templates (Sections 3, 6, 7.2) |
