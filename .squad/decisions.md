# Squad Decisions

## Active Decisions

### 2026-11-30T10:49:02.311+01:00: User directive — Squad owns all code authoring
- **By:** Arkady Magomedov (via Copilot)
- **What:** Squad specialist agents are exclusively in charge of writing and modifying code and domain artifacts. The Coordinator routes, enforces gates, and manages `.squad/` state—never writes code inline.
- **Why:** Explicit user governance requirement to maintain specialist ownership, review gates, and traceable engineering history.

### 2026-11-30T13:01:10.029+01:00: User directive — Squad commits completed work in `ai-medical`
- **By:** Arkady Magomedov (via Copilot)
- **What:** In `ai-medical`, Squad agents are authorized to create clean git commits (with pre-commit PHI/secret guards enabled) as phases and reviewed deliverables complete, overriding the general cross-repo no-commit default for this repository.
- **Why:** Explicit repository workflow decision confirmed via user prompt on `2026-11-30T13:01:10.029+01:00`.

### 2026-11-30T10:49:02.311+01:00: ADR-001 — Zero-inbound-port home-server topology
- **By:** Arkady Magomedov & Squad
- **What:** Run as a pure `.NET 10` Telegram Bot worker using outbound HTTPS long-polling to `api.telegram.org` with zero public inbound ports, tunnels, or cloud-hosted Mini Apps.
- **Why:** Host runs behind home NAT and client runs on a corporate-managed phone where third-party VPN clients are prohibited and public internet exposure of medical endpoints is unacceptable.

### 2026-11-30T10:49:02.311+01:00: ADR-002 — CLI-provisioned single-use deep-link onboarding & per-user vault isolation
- **By:** Arkady Magomedov & Squad
- **What:** Local admin CLI (`aimed`) provisions each user with a dedicated filesystem directory (`{DataRoot}/users/{user_id}/`), a dedicated SQLite database (`medical.db`), and a single-use CSPRNG deep-link (`https://t.me/<bot>?start=<token>`). Only the SHA-256 token hash + TTL are stored in `control.db`. Upon redemption in a `private` chat, `(telegram_user_id, telegram_chat_id)` is allowlisted; all non-allowlisted chats are silently ignored.
- **Why:** Prevents `/login` brute-force spam, eliminates cross-account SQLite query leakage by physical database separation, and keeps onboarding under offline admin control.

### 2026-11-30T10:49:02.311+01:00: ADR-003 — Household dependants & pediatric isolation via Telegram Private-Chat Topics
- **By:** Arkady Magomedov & Squad
- **What:** Support multiple patients per account (self + children/dependants) mapped 1:1 to Telegram Private-Chat Forum Topics (`(chat_id, message_thread_id) -> PatientId`, Bot API 9.4 `createForumTopic`). Each `PatientId` gets an isolated `CopilotSession`, server-injected tool scope, PDF Name+DOB mismatch guard, and automatic pediatric clinical mode (age/sex-specific reference ranges, Schwartz vs CKD-EPI eGFR, `mg/kg` dosing bounds) derived from `DateOfBirth`.
- **Why:** Prevents wrong-patient context contamination and adult-vs-pediatric clinical interpretation errors.

### 2026-11-30T10:49:02.311+01:00: ADR-004 — Multi-specialist `Microsoft.Copilot.SDK` harness & 4-layer medical grounding
- **By:** Arkady Magomedov & Squad
- **What:** Use `Microsoft.Copilot.SDK` v2 in `CopilotClientMode.Empty` (all CLI shell/filesystem tools disabled) with MARC-style role-separated specialists (Intake/Coordinator, Lab & Longitudinal Analyst, Clinical Domain Specialists, Evidence Grounder, and an independent `OnAgentStop` Entailment & Safety Verifier). Ground every clinical claim across four layers: (1) LOINC/RxNorm normalization + deterministic C# math in `AiMedical.ClinicalEngine`, (2) consensus retrieval (MedlinePlus Connect, NCBI StatPearls, USPSTF/NICE/PubMed Practice Guidelines & Systematic Reviews, OpenFDA/DailyMed), (3) strict `ResponseSchema` citation IDs, and (4) cross-model entailment & emergency red-flag verification.
- **Why:** Eliminates LLM arithmetic errors, sycophantic confirmation bias, and ungrounded medical hallucinations.

### 2026-11-30T10:49:02.311+01:00: ADR-005 — Automatic language mirroring with canonical English/LOINC evidence retrieval
- **By:** Arkady Magomedov & Squad
- **What:** Detect the user's message language per turn (while parsing multilingual clinical PDFs, e.g., Czech/Russian/English), execute medical ontology lookups and literature searches in canonical English/LOINC/RxNorm, and generate all user-facing responses, inline buttons, and disclaimers in the exact language spoken by the user.
- **Why:** Users converse in Russian or English while uploading Czech/multilingual lab PDFs; medical indices have highest coverage in English/LOINC.

### 2026-11-30T10:49:02.311+01:00: ADR-006 — SOTA `.NET 10` build, analyzer, and PHI/secret guardrails before feature code
- **By:** Arkady Magomedov & Squad
- **What:** Enforce `.NET 10` (`AiMedical.slnx`), `TreatWarningsAsErrors`, `AnalysisLevel=latest-all`, Central Package Management with `NuGetAudit` (`low`/`all`), `Meziantou.Analyzer`, `Roslynator.Analyzers`, `SonarAnalyzer.CSharp`, `Microsoft.VisualStudio.Threading.Analyzers`, `BannedApiAnalyzers` (banning `System.Random`, ambient `DateTime.Now/UtcNow`, library `System.Console`/`Process`), `NetArchTest` keeping `AiMedical.ClinicalEngine` LLM-free, and `.gitignore` + `.gitleaks.toml` + `.githooks/pre-commit` blocking any `.pdf`, `.db`, national ID, or token from ever being committed.
- **Why:** Guarantees deterministic clinical math, zero secret/PHI leaks, and strict architecture boundaries from commit zero.

### 2026-11-30T10:49:02.311+01:00: ADR-007 — Canonical Cross-Spec & Scaffold Contract Alignment (Post-Review Reconciliation)
- **By:** Squad (Coordinator) enforcing `reviewer` & `Rai` review findings
- **What:** All specifications (`specs/00`–`06`, `README.md`) and `.NET 10` scaffold files must conform to these exact canonical contracts:
  1. **Assemblies & Exact DAG:** Only `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, `AiMedical.Harness`, `AiMedical.Bot.Host`, `AiMedical.Cli` (`AssemblyName=aimed`), `AiMedical.Architecture.Tests`, and `AiMedical.UnitTests` exist.
     - `Domain` -> none
     - `ClinicalEngine` -> `Domain`
     - `Grounding` -> `Domain`
     - `Storage` -> `Domain` (implements repository/cache interfaces declared in `Domain`)
     - `Harness` -> `Domain`, `ClinicalEngine`, `Grounding` (NO reference to `Storage`; wired via `Domain` interfaces in `Bot.Host`)
     - `Bot.Host` -> `Domain`, `Harness`, `Storage`
     - `Cli` -> `Domain`, `Storage`
  2. **Banned Symbols & SQLCipher Packages:** Ban `System.Random`, `DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, and `System.Diagnostics.Process` across ALL `src/` projects; ban `System.Console` across all `src/` projects EXCEPT `AiMedical.Cli`. Pin `Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher` in `Directory.Packages.props`.
  3. **Canonical `aimed` CLI Grammar:**
     - `aimed user create --display-name "<name>" [--ttl-minutes <int>]` (default `30`, range `5..1440`)
     - `aimed user list [--status <pending_onboarding|active|suspended|revoked>]`
     - `aimed invite regenerate --user-id <uuid> [--ttl-minutes <int>]`
     - `aimed user revoke --user-id <uuid> [--reason "<text>"]`
     - `aimed doctor`
  4. **Canonical Identifiers, Schemas & Vault Layout:**
     - All primary entity IDs (`user_id`, `patient_id`, `invite_id`, `document_id`, `observation_id`) use lowercase 36-char **UUIDv7** (`Guid.CreateVersion7().ToString("D")`).
     - `control.db.onboarding_invites.token_sha256` is `BLOB NOT NULL CHECK (length(token_sha256) = 32)` verified with `CryptographicOperations.FixedTimeEquals`.
     - `control.db.accounts.status` enum is `'pending_onboarding' | 'active' | 'suspended' | 'revoked'`.
     - Topic routing lives solely in `control.db.topic_patient_routes`.
     - `aimed user create` creates `{DataRoot}/users/{user_id}/`, `{DataRoot}/users/{user_id}/blobs/`, initializes SQLCipher `medical.db`, and inserts `accounts` (`pending_onboarding`) + `onboarding_invites` in `control.db`; the primary `self` row in `medical.db.patients` (`date_of_birth` and `sex_at_birth` `NOT NULL`) is inserted only upon completing the `/start <token>` onboarding wizard in Telegram (which flips `accounts.status` to `'active'`).
     - Raw uploaded files live only as AES-256-GCM encrypted `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` (quarantine vs verified state tracked in `medical.db`); longitudinal PNG charts are rendered strictly in-memory and never written unencrypted to disk.
  5. **Canonical Safety & Shared Domain Types (`AiMedical.Domain`):**
     - **Hard DOB Mismatch Block:** Never allow an `"Import Anyway"` override into the active patient when extracted PDF `DateOfBirth` conflicts with the active Topic's `Patient.DateOfBirth`; offer only `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`.
     - **Burn Group-Leaked Invite Tokens Silently:** Non-private chat updates never receive a bot reply (silent drop), AND if a non-private message contains an unconsumed `/start <token>`, `control.db` atomically revokes that token (`revoked_leaked_in_group`) and records a `security_audit_events` row.
     - Shared contract names: `IPatientClinicalScope` / `PatientExecutionScope`, `GroundedClinicalAdviceDto`, `EvidenceChunk`, `EntailmentVerdictDto`.
     - Inclusive terminology (`allowlist`/`blocklist`, `validation`/`smoke test`) and generic non-personal example paths (`/srv/aimed`, `C:\ProgramData\AiMedical`) across all docs.
- **Why:** Eliminates every cross-spec and `.csproj`/`NetArchTest` contradiction identified by `reviewer` and `Rai` before Phase 1 coding starts.

### 2026-11-30T13:16:57.055+01:00: ADR-008 — Pluggable LLM Inference Backends (Copilot Subscription, OpenAI-Compatible & Azure AI Foundry)
- **By:** Arkady Magomedov & Squad
- **What:** `AiMedical.Harness` supports three configurable LLM backend modes via `Microsoft.Copilot.SDK` v2 `CreateSessionOptions` (`AIMED__INFERENCE__MODE`):
  1. `copilot` (default): GitHub Copilot subscription (`GitHub.Capi.Enabled = true`).
  2. `openai_compatible`: Sets `GitHub.Capi.Enabled = false` and configures `SessionInferenceOptions` (`NamedProviderConfig` with `Type = "openai"`, `BaseUrl`, optional `ApiKey` or `BearerToken`, `WireApi = "completions" | "responses"`) for OpenAI, LiteLLM, vLLM, Ollama, Foundry Local, OpenRouter, etc.
  3. `azure_foundry`: Sets `GitHub.Capi.Enabled = false` and supports both Azure AI Foundry's OpenAI-compatible v1 route (`Type = "openai"`, `BaseUrl = "https://<resource>.openai.azure.com/openai/v1/"` or Foundry `/models` v1 endpoint, `WireApi = "responses" | "completions"`) and native Azure/Foundry project URLs (`Type = "azure"`, `BaseUrl = "https://<host>/api/projects/<project>"`, optional `Azure.ApiVersion`), authenticating via **keyless Microsoft Entra ID** (`BearerTokenProvider` + `Azure.Identity` `DefaultAzureCredential` on scope `https://ai.azure.com/.default`) or `ApiKey`.
  - `Inference.Providers` supports distinct `primary` and `verifier` named providers/models so cross-model `OnAgentStop` entailment verification works across all backend modes. Pin `Azure.Core` and `Azure.Identity` in `Directory.Packages.props`.
- **Why:** Allows running the full medical and trainer harnesses on GitHub Copilot, self-hosted/third-party OpenAI-compatible endpoints, or enterprise Azure AI Foundry deployments without rewriting agent, tool, elicitation, or hook orchestration.

### 2026-11-30T13:16:57.055+01:00: ADR-009 — Personal Trainer Dedicated Forum Topic, Training Diary & Read-Only Medical Safety Context
- **By:** Arkady Magomedov & Squad
- **What:**
  1. **Dedicated Forum Topic (`control.db.topic_patient_routes`):** Add `topic_purpose TEXT NOT NULL DEFAULT 'clinical' CHECK (topic_purpose IN ('clinical', 'personal_trainer'))` with `UNIQUE (user_id, patient_id, topic_purpose)`. `/trainer start` creates/focuses a dedicated Forum Topic (`🏋️ Personal Trainer — <PatientName>`) in the same private bot chat with its own isolated `CopilotSession` (`session_purpose` `'clinical' | 'personal_trainer'` in `medical.db.copilot_sessions`).
  2. **Training Diary Schema (`medical.db`):** Add normalized `STRICT` tables `training_goals`, `training_routines`, `workout_sessions`, and `workout_sets` capturing goals, prescribed routines (`based_on_diary_through_utc`, `medical_constraints_snapshot_json`), and user-reported performance feedback (e.g., *"3 sets of 10 reps of Romanian deadlift 80kg"*, RPE/RIR, bodyweight, pain/discomfort flags).
  3. **Deterministic Progression Math (`AiMedical.ClinicalEngine`):** Compute tonnage (`sets * reps * load_kg`), Epley/Brzycki estimated 1RM (`e1RM`), progressive overload deltas, weekly volume-spike ratios, stall/deload signals, and pain-flag regressions strictly in C# (`TrainingAnalyticsCalculator`).
  4. **Mandatory Diary Analysis & Read-Only Medical Scope:** Before prescribing any new routine (`TrainingRoutineProposalDto`), the Personal Trainer specialist MUST call `GetTrainingDiaryAnalysis` and `GetReadOnlyMedicalTrainingProfile` (enforced by `OnAgentStop`). Through `ITrainerPatientScope` (`AiMedical.Domain`), the trainer has **read-only** access to musculoskeletal injuries/limitations, chronic conditions, anthropometrics/weight/BMI trends, relevant labs, active meds/supplements, and pediatric safety bounds (`Age < 18`), and **zero** write access to clinical tables (writes restricted strictly to training goal/routine/diary tables). Same-language response mirroring (`ADR-005`) applies.
- **Why:** Gives each patient a dedicated, longitudinal, medically safe strength/conditioning coach that grounds every new routine in actual logged workout history and real clinical/orthopedic constraints without risking mutation or contamination of clinical records.

### 2026-11-30T13:16:57.055+01:00: ADR-010 — Post-Review Canonical Alignment for Inference Backends & Personal Trainer
- **By:** Squad (Coordinator) enforcing `reviewer` & `Rai` review gates
- **What:**
  1. **Synthetic Test Canaries:** Never place strings matching OpenAI-prefixed key literals or real key regexes in specs/tests; use `TEST_REDACTED_API_KEY_PLACEHOLDER` so `.githooks/pre-commit` and `verify-repo-guards.ps1` remain strict with zero exceptions.
  2. **ADR-008 Inference & `Azure.Identity` Alignment:**
     - `Azure.Core` and `Azure.Identity` are permitted in `AiMedical.Harness`, `AiMedical.Bot.Host`, and `AiMedical.Cli` (for `aimed doctor` Entra ID token checks), and forbidden in `Domain`, `ClinicalEngine`, `Grounding`, and `Storage`.
     - `LlmInferenceOptions` includes `bool AllowLoopbackHttp = false` (`AIMED__INFERENCE__ALLOWLOOPBACKHTTP`), snake_case enum binding (`copilot`, `openai_compatible`, `azure_foundry`; `responses`, `completions`; `entra_id`, `api_key`, `none`), remote `https://` enforcement (e.g., `https://vllm.internal.example/v1`), `Type = "openai"` for `/openai/v1/` or Foundry `/models` routes vs `Type = "azure"` for native Azure resource or `/api/projects/<project>` routes, and explicit Zero-Data-Retention (ZDR) + PII-scrubbing guidance in `specs/03`, `.env.example`, and `README.md`.
  3. **ADR-009 Trainer Schema, `decimal` Math & Safety Alignment:**
     - `training_goals.goal_type`: `'hypertrophy' | 'weight_gain_hypertrophy' | 'strength' | 'fat_loss' | 'body_recomposition' | 'endurance' | 'rehab_mobility' | 'general_fitness'`; `session_minutes BETWEEN 15 AND 240`.
     - `workout_sets.movement_pattern`: `'hinge' | 'squat' | 'horizontal_push' | 'horizontal_pull' | 'vertical_push' | 'vertical_pull' | 'lunge_single_leg' | 'carry' | 'core' | 'isolation' | 'cardio' | 'mobility'` (always `'hinge'`, never `'hip_hinge'`).
     - `workout_sets` pain columns: `pain_flag INTEGER NOT NULL DEFAULT 0 CHECK (pain_flag IN (0, 1))`, `pain_location TEXT NULL`, `pain_severity INTEGER NULL CHECK (pain_severity IS NULL OR pain_severity BETWEEN 1 AND 10)`, `pain_notes TEXT NULL`.
     - Use `decimal` (never `double`) for all externally facing `TrainingAnalyticsCalculator` and workout DTO values (`load_kg`, `tonnage_kg`, `e1rm_kg`, `rpe`, `acwr`).
     - Youth `< 18y` bounds: prohibit `1RM` or `< 6`-rep max testing; require prescribed `reps >= 8` (`8..15` range) and `RPE <= 8.0` (`RIR >= 2`).
     - `TrainingRoutineProposalDto` includes `Guid GoalId`, `DateTimeOffset BasedOnDiaryThroughUtc`, `int AnalyzedSessionCount`, `bool ExertionalRedFlagStopTriggered`, `string? ExertionalRedFlagEscalationMessage`, and `IReadOnlyList<string> AppliedMedicalConstraintNotes`.
     - `ITrainerPatientScope` exposes `GetActiveTrainingGoalAsync`, `SetTrainingGoalAsync`, `LogWorkoutSessionAsync`, `UpdateWorkoutSetAsync` (for `[✏️ Edit Set]` / `[⚠️ Flag Pain]`), `GetTrainingDiaryAnalysisAsync`, `GetReadOnlyMedicalTrainingProfileAsync`, and `SaveTrainingRoutineAsync`, with zero clinical write/blob methods.
     - Primary `self` clinical chat uses `message_thread_id = 0` (`topic_purpose = 'clinical'`); `/trainer start` always creates a dedicated Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`), and `medical.db.copilot_sessions` enforces `UNIQUE (patient_id, session_purpose)`.
     - Clinical PDF/image uploads posted in a `personal_trainer` Topic are never ingested or stored from the trainer thread; the bot refuses trainer ingestion and directs the user (in their language) to upload clinical documents in that patient's Clinical Topic.
- **Why:** Resolves all cross-spec schema, enum, numeric-type, and guard findings from `reviewer` and `Rai`.

### 2026-11-30T13:25:00.000+01:00: ADR-011 — Production Linux Release Pipeline (`release.yml`), `--data-root` Precedence & `System.CommandLine`
- **By:** Arkady Magomedov & Squad
- **What:**
  1. **CLI Parser Library (`System.CommandLine` `3.0.0`):** Centrally pin Microsoft's official `System.CommandLine` (`3.0.0`) in `Directory.Packages.props`. Permitted in `AiMedical.Cli` (`aimed`) and `AiMedical.Bot.Host` (for `--data-root <path>`, `--help`, `--version`); forbidden in `Domain`, `ClinicalEngine`, `Grounding`, `Storage`, and `Harness`.
  2. **OS-Reinstall-Safe `--data-root <path>` Precedence (Both `AiMedical.Bot.Host` & `aimed`):**
     - Resolution order: (1) explicit `--data-root <path>` CLI argument, (2) `AIMED__DATAROOT` environment variable (sourced from `/etc/aimed/aimed.env` on Linux), (3) platform default (`/var/lib/aimed` on Linux, `%ProgramData%\AiMedical` on Windows, `./data` in dev).
     - Storing `control.db` and `users/{user_id}/medical.db` + `blobs/*.enc` on a dedicated mount (e.g., `--data-root /mnt/data/aimed`) preserves all user allowlists, Forum Topic routes, and encrypted vaults across OS reinstalls.
  3. **Single-Word Terminal `aimed` Launcher & Dedicated `aimed-svc` Linux Account:**
     - Run the Linux daemon under dedicated system account `aimed-svc` (preserving strict `0700`/`0600` owner-only vault ACLs per ADR-002/007).
     - Install `/usr/local/bin/aimed` wrapper (`deploy/linux/aimed-launcher.sh`) that loads `/etc/aimed/aimed.env` and, when invoked by a `sudo`-capable admin (`id -un != aimed-svc`), transparently delegates to `sudo -u aimed-svc /opt/aimed/current/bin/aimed "$@"` so operators simply run `aimed user create --display-name "..."` from any terminal while SQLite WAL mode safely coordinates concurrent daemon + CLI access on `control.db`.
  4. **GitHub Actions Release Pipeline (`.github/workflows/release.yml`) & Atomic Symlink Updates:**
     - Triggered on `v*.*.*` tags and `workflow_dispatch`; runs full CI/PHI/Squad gates, publishes self-contained `linux-x64` and `linux-arm64` bundles (`PublishSingleFile=false` so native `copilot-runtime`, `runtime.node`, and `libe_sqlcipher.so` sidecars remain intact alongside `AiMedical.Bot.Host` and `aimed`), includes `deploy/linux/{install-or-update.sh,aimed-bot.service,aimed-launcher.sh,aimed.env.example}`, emits `SHA256SUMS.txt`, and uploads to GitHub Releases.
     - `install-or-update.sh` verifies `SHA256SUMS.txt`, extracts into `/opt/aimed/releases/<version>/`, atomically flips `/opt/aimed/current`, restarts `aimed-bot.service` (auto-applying forward-only idempotent SQLCipher schema migrations without touching `--data-root`), and retains the previous 2 releases for instant symlink rollback.
- **Why:** Delivers immediate turnkey Linux installation, zero-data-loss OS reinstall survival, clean terminal `aimed` ergonomics, and atomic upgrades/rollbacks.

### 2026-12-03T08:43:11.034+01:00: ADR-012 — Zero-Emoji Clinical Tone, Instant Multi-Persona Provisioning, Wizard-Free Fluent Chat & Runtime/PDF Reliability Fixes
- **By:** Arkady Magomedov & Squad
- **What:**
  1. **Strict Zero-Emoji Policy:** Remove all emojis and decorative symbols from 100% of Forum Topic titles (`General Physician`, `Personal Trainer`), bot messages, headers, buttons, chart captions, disclaimers, and LLM prompts; enforce calm, concise professional prose.
  2. **Instant All-Persona Provisioning & Zero Guided Wizards:**
     - Redeeming `/start <token>` (or any next message from an account still in `pending_onboarding`) immediately activates the account, creates the primary `Self` profile (`date_of_birth` and `sex_at_birth` optional until extracted from uploaded PDFs or mentioned naturally in chat via `update_patient_demographics`), and creates all specialist Forum Topics (`General Physician` and `Personal Trainer`) at once.
     - Remove the multi-step onboarding wizard and the 5-step Personal Trainer goal wizard (`TrainerGoalWizardState`) completely; all goal setting, profile updates, routine building, and workout logging happen through natural LLM conversation and scoped tools.
  3. **End-to-End Runtime & PDF Reliability Fixes:**
     - Separate writable `{DataRoot}/runtime/copilot-state` (`0700`) from read-only `empty-jail` (`0500`); preserve essential host OS/TLS/proxy/auth env vars in `SessionInferenceOptionsFactory`, wire `COPILOT_GITHUB_TOKEN` / `GH_TOKEN` into `ClientGitHubOptions.Token`, and leave `Model` unset in `copilot` mode unless `AIMED__INFERENCE__MODEL` is explicitly configured.
     - Register `AddSimpleConsole` wrapped by `RedactingLoggerProvider` in `BotHostCommandLine`, emit `sendChatAction(Typing)` during turns, never delete user uploads before replying, and always send a clear emoji-free error message in Telegram if an unexpected turn failure occurs.
     - Fix `DeterministicPdfExtractor` to scan stream dictionaries from `obj` (so nested `/DecodeParms <<...>>` never masks `/FlateDecode`), parse inline multi-analyte biochemical lines and inline headers, store `extracted_redacted_text` on `clinical_documents` so the General Physician LLM can read full report text, and auto-commit single-user uploads when no conflicting DOB exists.
- **Why:** Fixes live Linux bot silence (`chmod 0500` `baseDirectory` + wiped child env + invisible `NullLogger` + nested-dictionary PDF parse bug) and eliminates unprofessional emojis and rigid button wizards.

## Governance

- All meaningful changes require team consensus
- Document architectural decisions here
- Keep history focused on work, decisions focused on direction
