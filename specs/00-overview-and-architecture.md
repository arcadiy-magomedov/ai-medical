# 00 — System Overview & Architecture

- **Document ID:** `SPEC-00`
- **Author:** `lead` (Technical Lead) · **Revised:** `docs` (ADR-007, ADR-008, ADR-009, ADR-010 & ADR-011 Alignment)
- **Status:** Approved Baseline
- **Last Updated:** `2026-11-30`
- **Governing ADRs:** ADR-001, ADR-002, ADR-003, ADR-004, ADR-005, ADR-006, ADR-007, ADR-008, ADR-009, ADR-010, ADR-011 (`.squad/decisions.md`)

---

## 1. Specification Suite Index (`00`–`06`)

All architectural, clinical, security, and implementation specifications live under `specs/`. Every production change must conform to the contracts and guardrails defined across this 7-part suite:

| Spec | File | Title & Domain Scope | Accountable Squad Owner(s) | Governing ADRs |
| :--- | :--- | :--- | :--- | :--- |
| **`00`** | [`specs/00-overview-and-architecture.md`](./00-overview-and-architecture.md) | **System Overview & Architecture** — System goals/non-goals, zero-inbound home-server topology, pluggable LLM inference backends (`LlmInferenceOptions`: `copilot`, `openai_compatible`, `azure_foundry`, ZDR & PII scrubbing), `.NET 10` Clean Architecture assembly map (`AiMedical.slnx`), exact `.csproj` + `Azure.Identity` + `System.CommandLine` (`3.0.0`) layer DAG, `--data-root` precedence & OS-reinstall-safe vault layout, production Linux deployment & atomic symlink update layout (`/opt/aimed/current`, `aimed-svc`, `release.yml`), `self` Topic `0` vs dedicated Forum Topic architecture, `aimed` CLI overview, data-flow diagrams, and shared `AiMedical.Domain` contracts. | `lead`, `docs` | ADR-001..011 |
| **`01`** | [`specs/01-onboarding-auth-and-isolation.md`](./01-onboarding-auth-and-isolation.md) | **Onboarding, Auth, Threat Model & PHI Isolation** — Threat model, single-use CSPRNG deep-link invites (`token_sha256` 32-byte `BLOB` + constant-time check + TTL in `control.db`), silent Telegram allowlist gate, silent burn of group-leaked tokens, SQLCipher + AES-256-GCM vault isolation, dedicated `aimed-svc` Linux account (`UMask=0077`, `0700`/`0600` owner-only ACLs via `/usr/local/bin/aimed` `sudo -u aimed-svc` delegation) & `systemd` sandboxing (`NoNewPrivileges`, `ProtectSystem=strict`, `ProtectHome=true`), `LlmInferenceOptions` credential & TLS hygiene, read-only clinical isolation for `ITrainerPatientScope` & trainer-topic PDF refusal (`TRN-ISO-06`), PHI egress firewall, and Git/secret guardrails. | `security` | ADR-001, ADR-002, ADR-006..011 |
| **`02`** | [`specs/02-data-model-dependants-and-clinical-engine.md`](./02-data-model-dependants-and-clinical-engine.md) | **SQLite Vaults, Dependants, Training Diary & Deterministic Clinical Engine** — `control.db` (`topic_purpose`) and per-user SQLCipher `medical.db` schemas (UUIDv7 IDs, `STRICT` `training_goals` / `training_routines` / `workout_sessions` / `workout_sets`), AES-256-GCM `{blob_id}.enc` store, multilingual (CS/RU/EN) PDF ingestion, hard DOB mismatch guard, 100% LLM-free `AiMedical.ClinicalEngine` adult/pediatric calculators + `decimal` `TrainingAnalyticsCalculator`, and in-memory PNG biomarker & training progression charts. | `data`, `backend`, `Fact Checker` | ADR-002..007, ADR-009, ADR-010 |
| **`03`** | [`specs/03-multi-specialist-harness-and-grounding.md`](./03-multi-specialist-harness-and-grounding.md) | **Multi-Specialist Copilot SDK Harness, Pluggable LLM Backends, 4-Layer Grounding & Personal Trainer** — Read-only PHI-free biomedical connectors (`AiMedical.Grounding`, `EvidenceChunk`), `Microsoft.Copilot.SDK` v2 in `CopilotClientMode.Empty` (`AiMedical.Harness`) via `LlmInferenceOptions` across `copilot`, `openai_compatible` (`SessionInferenceOptions`), and `azure_foundry` (`Type = "openai"` vs `Type = "azure"`, Entra ID `BearerTokenProvider` / `ApiKey`), ZDR & `LlmPromptPiiScrubber`, MARC clinical + Personal Trainer specialists (`GroundedClinicalAdviceDto`, `TrainingRoutineProposalDto`), `OnAgentStop` cross-model entailment & mandatory diary/injury safety gates (`EntailmentVerdictDto`), and per-turn language mirroring. | `ai`, `Rai`, `Fact Checker` | ADR-004, ADR-005, ADR-007..010 |
| **`04`** | [`specs/04-telegram-bot-and-cli-contracts.md`](./04-telegram-bot-and-cli-contracts.md) | **Telegram Bot UX, Clinical & Personal Trainer Forum Topics & `aimed` CLI Contracts** — Outbound HTTPS long-polling worker (`AiMedical.Bot.Host`), `System.CommandLine` (`3.0.0`) `--data-root <path>` startup precedence, `/start <token>` onboarding wizard (`message_thread_id = 0` for `self` clinical), Bot API 9.4 Private-Chat Forum Topics (`message_thread_id > 0` for `/dependant add` and every `/trainer start` `🏋️ Personal Trainer — <PatientName>`), trainer-topic upload refusal (`TRN-ISO-06`), dependant & workout-diary UX, and canonical `aimed` offline host CLI grammar (`aimed doctor` inference probe). | `backend`, `Rai` | ADR-001..003, ADR-005, ADR-007..011 |
| **`05`** | [`specs/05-testing-and-clinical-evaluation.md`](./05-testing-and-clinical-evaluation.md) | **Testing Pyramid, Security Negative Tests & Synthetic Clinical + Trainer Evaluation** — `Microsoft.Testing.Platform` + `xUnit v3` test pyramid (`AiMedical.Architecture.Tests`, `AiMedical.UnitTests`), `NetArchTest` DAG, `Azure.Identity` & `System.CommandLine` (`3.0.0`) layer-boundary & banned-symbol enforcement, `--data-root` precedence & Linux release packaging checks, pluggable-backend & `ITrainerPatientScope` read-only/upload-refusal (`TRN-ISO-01..06`) negative suites, `decimal` `TrainingAnalyticsCalculator` tests, and synthetic multilingual clinical & Personal Trainer evaluation benchmarks. | `tester`, `Rai`, `Fact Checker` | ADR-003..011 |
| **`06`** | [`specs/06-roadmap-and-work-breakdown.md`](./06-roadmap-and-work-breakdown.md) | **Phased Implementation Roadmap & Squad Work Breakdown** — Five-phase execution sequence, cross-phase dependency graph, work-item mapping across Squad owners (`data`, `backend`, `security`, `ai`, `tester`, `reviewer`, `Rai`, `Fact Checker`), and verifiable acceptance criteria covering ADR-001..011 (including `System.CommandLine` `--data-root` binding and `.github/workflows/release.yml` + `deploy/linux/install-or-update.sh` release verification). | `lead`, `docs` | ADR-001..011 |

---

## 2. Purpose, System Goals & Explicit Non-Goals

### 2.1 Mission Statement

`ai-medical` is a private, self-hosted, family-aware **informational clinical decision support, personal health record (PHR) synthesis, and medically grounded personal training system**. It enables an allowlisted household user on a locked-down mobile device to organize multilingual lab reports and clinical records for themselves and their dependants, compute deterministic biomarker trends and pediatric/adult clinical metrics, retrieve peer-reviewed consensus medical evidence, prepare structured, cited questions for licensed clinicians, and run a longitudinal Personal Trainer per patient grounded in logged workout history and read-only clinical safety constraints.

### 2.2 Core System Goals

1. **Zero-Inbound-Port Home-Server Privacy (ADR-001):** Run behind residential NAT or ISP CGNAT with zero open inbound ports, zero public webhooks, zero reverse tunnels, and zero cloud-hosted Mini Apps. Operate smoothly from a corporate-managed smartphone where MDM policy forbids third-party VPN clients (`WireGuard`, `Tailscale`, etc.) by relying strictly on standard Telegram client connectivity.
2. **Offline Admin Onboarding & Physical Vault Isolation (ADR-002, ADR-007):** Provision users exclusively via a local host CLI (`aimed`) that creates an isolated per-user directory (`{DataRoot}/users/{user_id}/` and `blobs/`), initializes a dedicated SQLCipher database (`medical.db`), and issues a single-use CSPRNG deep-link (`https://t.me/<bot>?start=<token>`) stored only as a 32-byte `SHA-256` `BLOB` (`token_sha256`, verified via `CryptographicOperations.FixedTimeEquals`) + expiration TTL in `control.db`. Silently drop all traffic from non-allowlisted Telegram users or non-private chats (burning any group-leaked `/start <token>` invite silently).
3. **Household Dependant, Pediatric & Purpose-Scoped Topic Isolation (ADR-003, ADR-007, ADR-009, ADR-010):** Bind the primary `self` clinical chat to the General thread `message_thread_id = 0` (`topic_purpose = 'clinical'`, **never** calling `createForumTopic` for `self` clinical), while invoking Bot API 9.4 `createForumTopic` (`message_thread_id > 0`) for **every dependant clinical profile** (`/dependant add`, `topic_purpose = 'clinical'`) and for **every Personal Trainer thread** (`/trainer start`, `topic_purpose = 'personal_trainer'`, **including `self`**). Persist `(telegram_chat_id, message_thread_id) -> (patient_id, topic_purpose)` solely in `control.db.topic_patient_routes` (`UNIQUE (user_id, patient_id, topic_purpose)`, `CHECK (topic_purpose = 'clinical' OR message_thread_id > 0)`), enforce `UNIQUE (patient_id, session_purpose)` on `medical.db.copilot_sessions`, inject `IPatientClinicalScope` vs. read-only-medical `ITrainerPatientScope` tool closures per turn, enforce a hard PDF `DateOfBirth` mismatch block, and switch pediatric vs. adult clinical/training bounds automatically from `DateOfBirth`.
4. **Deterministic Math + 4-Layer Grounded Multi-Specialist AI (ADR-004, ADR-007, ADR-009, ADR-010):** Forbid LLMs from performing unit conversions, age calculations, reference-interval comparisons, eGFR/BMI calculations, `mg/kg` dosing math, or workout tonnage/`e1RM`/ACWR/volume-spike calculations—all clinical and `decimal`-based training progression math lives in deterministic C# (`AiMedical.ClinicalEngine`). Orchestrate MARC-style specialists in `Microsoft.Copilot.SDK` v2 (`CopilotClientMode.Empty`) backed by read-only consensus biomedical APIs (`EvidenceChunk`), strict `GroundedClinicalAdviceDto` and `TrainingRoutineProposalDto` `ResponseSchema` contracts, and an independent `OnAgentStop` cross-model entailment, red-flag, and mandatory diary/injury safety verifier (`EntailmentVerdictDto`).
5. **Multilingual Clinical & Coaching Bridge (ADR-005, ADR-009):** Seamlessly ingest multilingual PDFs (e.g., Czech, Russian, English lab panels) and free-form workout feedback, normalize extracted analytes and drugs to canonical English + LOINC/RxNorm/UCUM for deterministic math and maximum literature retrieval recall, and mirror the user's active conversation language in every outgoing clinical or Personal Trainer response, button, and safety disclaimer.
6. **Zero-Compromise `.NET 10` Engineering & PHI Hygiene (ADR-006, ADR-007, ADR-008, ADR-010, ADR-011):** Enforce `net10.0`, `TreatWarningsAsErrors`, `AnalysisLevel=latest-all`, Central Package Management (`Microsoft.Data.Sqlite.Core`, `SQLitePCLRaw.bundle_e_sqlcipher`, `Azure.Core`, `Azure.Identity`, and `System.CommandLine` `3.0.0` pinned in `Directory.Packages.props`, with `Azure.Core`/`Azure.Identity` permitted in `Harness`, `Bot.Host`, and `Cli` and forbidden in `Domain`, `ClinicalEngine`, `Grounding`, and `Storage`, and `System.CommandLine` permitted **only** in `Bot.Host` and `Cli` and forbidden in `Domain`, `ClinicalEngine`, `Grounding`, `Storage`, and `Harness`) with `NuGetAudit` (`low`/`all`), `BannedApiAnalyzers` (banning `System.Random`, ambient `DateTime.Now/UtcNow/Today` & `DateTimeOffset.Now/UtcNow`, and `System.Diagnostics.Process` across all `src/`, plus `System.Console` across all `src/` except `AiMedical.Cli`), `NetArchTest` assembly isolation tests, and pre-commit `.gitleaks.toml` / `.gitignore` blocks preventing any `.pdf`, `.db`, national ID, or secret from entering Git (using `TEST_REDACTED_API_KEY_PLACEHOLDER` for synthetic test canaries).
7. **Pluggable LLM Inference Backends, Keyless Auth & ZDR Governance (ADR-008, ADR-010):** Support operator-selectable LLM inference in `AiMedical.Harness` via `LlmInferenceOptions` (`AIMED__INFERENCE__*`, snake_case enums, `AllowLoopbackHttp = false` via `AIMED__INFERENCE__ALLOWLOOPBACKHTTP` rejecting plaintext `http://` unless explicitly enabled for verified loopback, and mandatory `https://` for all remote hosts) without rewriting specialist, tool, or hook orchestration: (a) `copilot` (GitHub Copilot subscription, `GitHub.Capi.Enabled = true`, `Auth = none`), (b) `openai_compatible` (`GitHub.Capi.Enabled = false` + `SessionInferenceOptions` / `NamedProviderConfig` with `Type = "openai"`, `BaseUrl`, `WireApi = "responses" | "completions"`, `InferenceAuthMode` `api_key` or loopback `none` for OpenAI, LiteLLM, vLLM, Ollama, Foundry Local, OpenRouter), and (c) `azure_foundry` (`GitHub.Capi.Enabled = false`, mapping `/openai/v1` and Foundry `/models` routes to `Type = "openai"` and native Azure OpenAI resource hosts `https://<resource>.openai.azure.com` or Foundry project URLs `https://<host>/api/projects/<project>` to `Type = "azure"` with optional `AzureApiVersion`, authenticating via `InferenceAuthMode` `entra_id` using `Azure.Identity` `DefaultAzureCredential` + `BearerTokenProvider` on `https://ai.azure.com/.default` or `api_key`), with distinct `primary` and `verifier` named providers/models, mandatory `LlmPromptPiiScrubber` civil PII scrubbing before every prompt, and contractual Zero-Data-Retention (ZDR) + regional data-residency requirements on external endpoints.
8. **Dedicated Personal Trainer with Mandatory Diary Grounding & Read-Only Medical Safety (ADR-009, ADR-010):** Provide an opt-in `/trainer start` Forum Topic (`message_thread_id > 0`, `🏋️ Personal Trainer — <PatientName>`, including for `self`) in the same Telegram bot backed by normalized `STRICT` training tables (`training_goals`, `training_routines`, `workout_sessions`, `workout_sets`), deterministic `decimal` C# progression analytics (`TrainingAnalyticsCalculator`), mandatory `GetTrainingDiaryAnalysisAsync` + `GetReadOnlyMedicalTrainingProfileAsync` execution before any `TrainingRoutineProposalDto` prescription, and **strictly read-only** access to clinical constraints in `medical.db` via `ITrainerPatientScope` (7-method surface including `UpdateWorkoutSetAsync`, zero clinical write/blob methods, and hard refusal of clinical PDF/image uploads inside trainer topics per `TRN-ISO-06`).
9. **Turnkey Production Linux Deployment, OS-Reinstall-Safe `--data-root` & Atomic Symlink Updates (ADR-011):** Expose `--data-root <path>` on **both** `AiMedical.Bot.Host` and `aimed` via `System.CommandLine` (`3.0.0`) with deterministic precedence (`--data-root <path>` > `AIMED__DATAROOT` > platform default: `/var/lib/aimed` on Linux, `%ProgramData%\AiMedical` on Windows, `./data` in `Development`) so mounting `{DataRoot}` on a persistent/external disk (e.g., `/mnt/vault/aimed`) preserves all user allowlists, Forum Topic routes, and encrypted SQLCipher/AEAD vaults across OS reinstalls; isolate the Linux service under dedicated account `aimed-svc` with a `/usr/local/bin/aimed` terminal wrapper delegating via `sudo -u aimed-svc`; and ship self-contained `linux-x64`/`linux-arm64` archives via `.github/workflows/release.yml` with atomic `/opt/aimed/current -> /opt/aimed/releases/<version>` upgrades and instant symlink rollback.

### 2.3 Explicit Non-Goals & Clinical Safety Boundaries

- **NOT an Autonomous Medical Device (Non-SaMD) or Physical Therapy Service:** `ai-medical` is **strictly informational clinical decision support and general strength/conditioning guidance**, NOT a regulated diagnostic, therapeutic, or rehabilitative medical device. It never issues definitive diagnoses, writes prescriptions, initiates/discontinues/titrates prescription regimens, clears post-surgical/orthopedic return-to-sport protocols, or substitutes for evaluation by a qualified physician or licensed physical therapist.
- **NOT an Emergency Dispatch Service:** The system does not monitor continuous physiological telemetry or contact emergency medical services (EMS). When acute red-flag symptoms, exertional red flags (e.g., chest pain, syncope, acute radicular/joint trauma during training), or critical panic laboratory values are detected, deterministic and `OnAgentStop` safety gates override conversational or training exploration and display immediate stop-activity and local emergency instructions (e.g., `112` / `155` / `911`).
- **NO Clinical Record Mutation or Document Ingestion from Personal Trainer Topics (ADR-009, ADR-010):** The Personal Trainer specialist operates exclusively through `ITrainerPatientScope`; it cannot insert, modify, or delete clinical observations, uploaded medical documents, diagnoses, or medication lists in `medical.db`. Furthermore, clinical PDF/image uploads posted inside a `personal_trainer` Topic are **never** routed, downloaded, staged, ingested, or stored from the trainer thread—the bot refuses trainer-side ingestion/storage immediately and replies in the user's detected language (`ADR-005`) directing them to upload clinical documents in that patient's Clinical Topic (`message_thread_id = 0` for `self`, or the dependant's `clinical` Forum Topic `message_thread_id > 0`; `TRN-ISO-06`).
- **NO Public Endpoints, Cloud Sync, or Multi-Tenant Web UI:** There is no Kestrel public HTTP listener, no browser portal, no Telegram Mini App (`WebAppInfo`), and no third-party cloud storage of patient vaults.
- **NO Group or Channel Bot Participation:** Non-private chat updates (`Chat.Type != ChatType.Private`) never receive a bot reply (silent drop). If a non-private message contains an unconsumed `/start <token>`, `control.db` atomically revokes that token (`revoked_leaked_in_group`) and appends a `security_audit_events` record before dropping the update.
- **NO Agent Shell, Filesystem, or Raw SQL Execution:** `Microsoft.Copilot.SDK` always runs in `CopilotClientMode.Empty` across all `AIMED__INFERENCE__MODE` backends. Specialists have zero access to PowerShell/Bash, arbitrary host file paths, or unconstrained SQL queries.
- **NO PHI Egress to Public Medical APIs:** Outbound queries to NLM, NCBI, USPSTF, NICE, OpenFDA, and DailyMed carry only de-identified ontology codes (LOINC, RxCUI, MeSH) or canonical English clinical concepts—never patient names, DOBs, national IDs, or free-text narrative notes.

---

## 3. Deployment & Network Topology

### 3.1 Operational Constraints

1. **Home Server Behind NAT/CGNAT:** The `.NET 10` worker runs on a private residential server behind a consumer router and/or carrier-grade NAT. Inbound WAN TCP/UDP ports are 100% closed (`0` port forwards, UPnP disabled).
2. **Corporate-Phone Friendly (Zero VPN):** The user interacts from an enterprise MDM-enrolled mobile phone where installing personal VPN profiles (`Tailscale`, `WireGuard`, `OpenVPN`) or trusting private root CAs is prohibited, while standard Telegram mobile client traffic (`api.telegram.org`) is permitted.
3. **Outbound-Only HTTPS Egress:** All external communication originates from the home server over TLS 1.2+/1.3 TCP `443` toward three strictly partitioned trust zones.

### 3.2 Topology Diagram (ASCII)

```text
+--------------------------------------------+
| Corporate / Personal Smartphone            |
| - Official Telegram App                    |
| - No VPN client / No custom CA             |
| - Private Chat (General + Forum Topics):   |
|     [Thread 0: Self — Clinical (General)]  |
|     [Topic >0: Child A — Clinical (<18y)]  |
|     [Topic >0: 🏋️ Personal Trainer — Self] |
+----------------------+---------------------+
                       | Standard Telegram MTProto / HTTPS (TCP 443)
                       v
            +----------+-----------+
            |   api.telegram.org   |
            |  (Bot API 9.4 Queue) |
            +----------+-----------+
                       ^
                       | Outbound-Only HTTPS Long-Polling (getUpdates / sendMessage / sendPhoto)
                       | ZERO Inbound Ports | ZERO Webhooks | ZERO Tunnels
=======================|====================================================================
HOME LAN / NAT         |   Firewall: INBOUND DROP ALL | OUTBOUND HTTPS 443 (+ opt-in loopback)
=======================|====================================================================
                       |
+----------------------+-------------------------------------------------------------------+
| Home Server Host (.NET 10 Runtime)                                                       |
|                                                                                          |
|  +---------------------------+      Local Admin TTY       +---------------------------+  |
|  | AiMedical.Cli (`aimed`)   |<-------------------------->| Host Administrator        |  |
|  | Provisioning & `doctor`   |                            +---------------------------+  |
|  +-------------+-------------+                                                           |
|                | Writes token_sha256 BLOB + TTL, SQLCipher Vault & Probes Inference      |
|                v                                                                         |
|  +---------------------------+     +--------------------------------------------------+  |
|  | {DataRoot}/control.db     |     | {DataRoot}/users/{user_id}/                      |  |
|  | - accounts & allowlist    |     | - medical.db (Per-User SQLCipher Vault:          |  |
|  | - onboarding_invites      |     |   clinical tables + STRICT training diary tables |  |
|  | - topic_patient_routes    |     |   + copilot_sessions UNIQUE(patient_id, purpose))|  |
|  |   (self clinical=0; >0    |     | - blobs/{blob_id}.enc (AES-256-GCM Uploads)      |  |
|  |    dependant & trainer)   |     | - [Biomarker & trainer PNG charts in-memory]     |  |
|  +-------------+-------------+     +------------------------+-------------------------+  |
|                ^                                            ^ IPatientClinicalScope /    |
|                |                                            | ITrainerPatientScope (RO   |
|                |                                            | clinical + RW diary)       |
|  +-------------+--------------------------------------------+-------------------------+  |
|  | AiMedical.Bot.Host (BackgroundService Worker)                                      |  |
|  |  -> Allowlist Gate -> Purpose-Aware Topic Router -> Hard DOB / Trainer PDF Guard   |  |
|  +----------------------------+------------------------------------+------------------+  |
+-------------------------------|------------------------------------|---------------------+
                                |                                    |
     Zone B: Outbound HTTPS 443 |         Zone C: Outbound HTTPS 443 | (100% PHI-Free Queries:
     (loopback http:// iff      |         LOINC / RxNorm / English   |  Ontology Codes & Terms)
      AllowLoopbackHttp=true;   v                                    v
      LlmPromptPiiScrubber+ZDR)                                      +-------+----------------------------+
      +-------------------------+-------------------------+          | Public Read-Only Biomedical APIs   |
      | Pluggable LLM Backends (LlmInferenceOptions,      |          | - MedlinePlus Connect / NLM LOINC  |
      | Copilot SDK v2, CopilotClientMode.Empty)          |          | - NCBI StatPearls & PubMed         |
      | 1. `copilot`: GitHub Copilot CAPI (Auth=none)     |          | - USPSTF / NICE Guidelines         |
      | 2. `openai_compatible`: Type="openai",            |          | - OpenFDA / DailyMed / RxNorm      |
      |    WireApi=responses|completions, Auth=api_key|   |          +------------------------------------+
      |    loopback none                                  |
      | 3. `azure_foundry`: /openai/v1 & /models          |
      |    (Type="openai") vs native resource &           |
      |    /api/projects/<proj> (Type="azure");           |
      |    Auth=entra_id (DefaultAzureCredential) |       |
      |    api_key; distinct primary + verifier           |
      +---------------------------------------------------+
```

### 3.3 Outbound Egress Trust Zones

| Zone | Destination Endpoints | Protocol & Direction | Payload Classification | Enforced Guardrails |
| :--- | :--- | :--- | :--- | :--- |
| **Zone A: User Channel** | `https://api.telegram.org` | Outbound HTTPS `443` (`getUpdates`, `createForumTopic`, `getFile`, `sendMessage`, `sendPhoto`) | User messages, clinical PDFs (strictly inside `clinical` topics), workout diary logs, localized responses, in-memory biomarker & training progression PNG streams | Silent allowlist drop on `(telegram_user_id, chat_id)`; `ChatType.Private` enforced (group-leaked `/start <token>` invites silently burned); `self` clinical uses `message_thread_id = 0`, while `/dependant add` and `/trainer start` (including `self`) use `createForumTopic` (`message_thread_id > 0`) in `control.db.topic_patient_routes`; clinical PDF/image uploads in `personal_trainer` topics are refused (`TRN-ISO-06`). |
| **Zone B: Agent Runtime & Pluggable LLM Inference (`ADR-008`, `ADR-010`)** | `LlmInferenceOptions` (`AIMED__INFERENCE__*`):<br/>Mode `copilot`: GitHub Copilot CAPI (`GitHub.Capi.Enabled = true`, `Auth = none`)<br/>Mode `openai_compatible`: Configured `BaseUrl` (OpenAI, LiteLLM, vLLM, Ollama, Foundry Local, OpenRouter; `Type = "openai"`, `WireApi = "responses" \| "completions"`, `Auth = api_key \| none`)<br/>Mode `azure_foundry`: `/openai/v1` or Foundry `/models` (`Type = "openai"`) vs native Azure resource `https://<resource>.openai.azure.com` or `https://<host>/api/projects/<project>` (`Type = "azure"`, optional `AzureApiVersion`) + `https://login.microsoftonline.com` (`Auth = entra_id` via `DefaultAzureCredential` `BearerTokenProvider` on `https://ai.azure.com/.default`, or `Auth = api_key`) | Outbound HTTPS `443` (`AllowLoopbackHttp = false` by default via `AIMED__INFERENCE__ALLOWLOOPBACKHTTP`; cleartext `http://` rejected unless `AllowLoopbackHttp == true` on `127.0.0.1` / `[::1]` / `localhost` with auto-redirects disabled; remote hosts require `https://`, e.g., `https://vllm.internal.example/v1`) | Pseudonymized `PatientId`-scoped clinical or training diary context scrubbed by `LlmPromptPiiScrubber` (stripping `display_name`, header names, national IDs, addresses, phone/email, and filenames), grounded `EvidenceChunk` snippets, deterministic `ClinicalEngine` outputs | `CopilotClientMode.Empty` (zero shell/FS tools); `GitHub.Capi.Enabled = false` in non-`copilot` modes; isolated `CopilotSession` per `(UserId, PatientId, SessionPurpose)`; distinct `primary` and `verifier` named providers (`Inference.Providers`); contractual Zero-Data-Retention (ZDR), prompt/abuse-logging opt-out, model-training opt-out, and regional data residency required on all external endpoints (never consumer free-tier or logging aggregators). |
| **Zone C: Biomedical Knowledge** | `connect.medlineplus.gov`, `eutils.ncbi.nlm.nih.gov`, `rxnav.nlm.nih.gov`, `clinicaltables.nlm.nih.gov`, `api.fda.gov`, `dailymed.nlm.nih.gov`, USPSTF/NICE feeds | Outbound HTTPS `443` (`GET` only) | **Zero PHI** — Canonical LOINC codes, RxCUIs, UCUM units, MeSH/English disease or drug terms, coarse age bracket (`pediatric` / `adult`) | Outbound query sanitizer rejects requests containing digits matching DOB/ID patterns, non-ASCII personal names, or raw user prose. |

### 3.4 Host Storage Layout, `--data-root` Precedence & Canonical `aimed` CLI

#### `--data-root <path>` Startup Parameter & OS-Reinstall Survival (`ADR-011`)
Both executable composition roots—`AiMedical.Bot.Host` (`--data-root <path>`, `--help`, `--version`) and `AiMedical.Cli` (`aimed`, global `--data-root <path>`)—bind CLI arguments via `System.CommandLine` (`3.0.0`) and resolve `{DataRoot}` in strict precedence order:
1. **Explicit `--data-root <path>` CLI argument** (highest priority; overrides environment and defaults for that process invocation).
2. **`AIMED__DATAROOT` environment variable** (sourced from `/etc/aimed/aimed.env` on production Linux hosts).
3. **Platform default** (`/var/lib/aimed` on Linux, `%ProgramData%\AiMedical` / `C:\ProgramData\AiMedical` on Windows, or `./data` in `Development`).

Placing `{DataRoot}` on a dedicated persistent/external disk mount (for example `--data-root /mnt/vault/aimed` or `/srv/aimed`, alongside backed-up `systemd-creds` / `VaultRootKey` material) decouples stateful vaults from the root OS partition: wiping or reinstalling the host OS and re-running `install-or-update.sh --data-root /mnt/vault/aimed` preserves every `control.db` allowlist binding, `topic_patient_routes` Forum Topic mapping, and per-user `medical.db` + `blobs/*.enc` vault with **zero data loss**.

```text
{DataRoot}/                                 # e.g., /mnt/vault/aimed, /var/lib/aimed, or C:\ProgramData\AiMedical
├── control.db                              # Global control plane: accounts ('pending_onboarding'|'active'|'suspended'|'revoked'),
│                                           # onboarding_invites (32-byte token_sha256 BLOB + TTL), allowlisted bindings,
│                                           # topic_patient_routes ((telegram_chat_id, message_thread_id) -> (patient_id, topic_purpose),
│                                           #   self clinical -> message_thread_id = 0; dependant clinical & all personal_trainer -> > 0,
│                                           #   UNIQUE (user_id, patient_id, topic_purpose)), security_audit_events
└── users/
    └── {user_id}/                          # Dedicated per-account directory (lowercase 36-char UUIDv7) with restrictive OS ACLs
        ├── medical.db                      # Dedicated SQLCipher household vault (patients, documents [quarantine|verified],
        │                                   # lab_observations, medications, copilot_sessions [UNIQUE (patient_id, session_purpose)],
        │                                   # STRICT training_goals, training_routines, workout_sessions, workout_sets, audit log)
        └── blobs/
            └── {blob_id}.enc               # AES-256-GCM encrypted raw uploaded files (quarantine vs verified tracked in medical.db)
```

- **Zero Unencrypted Raw Files or On-Disk Charts:** Uploaded documents exist on disk solely as AES-256-GCM encrypted `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` blobs (ingested strictly from `topic_purpose = 'clinical'` threads; refused in `personal_trainer` threads per `TRN-ISO-06`); longitudinal biomarker and Personal Trainer progression PNG charts are rendered **strictly in-memory** (`ReadOnlyMemory<byte>`) and streamed directly to Telegram—never written unencrypted to disk.
- **Physical, Patient & Topic-Purpose Isolation:** Separate `{DataRoot}/users/{user_id}/medical.db` SQLCipher vaults guarantee a SQL bug cannot leak data across user accounts; `control.db.topic_patient_routes` (`message_thread_id = 0` for `self` `'clinical'`; `message_thread_id > 0` via `createForumTopic` for dependant `'clinical'` and every `'personal_trainer'` thread) + mandatory `PatientId` repository parameters isolate household dependants; and closure-bound `IPatientClinicalScope` vs. `ITrainerPatientScope` enforce read-only clinical access from Personal Trainer sessions.
- **Canonical `aimed` Host CLI Grammar (`AiMedical.Cli`, `AssemblyName=aimed`, `System.CommandLine` `3.0.0`):**
  ```text
  aimed [--data-root <path>] user create --display-name "<name>" [--ttl-minutes 30]
  aimed [--data-root <path>] user list [--status <pending_onboarding|active|suspended|revoked>]
  aimed [--data-root <path>] invite regenerate --user-id <uuid> [--ttl-minutes <int>]
  aimed [--data-root <path>] user revoke --user-id <uuid> [--reason "<text>"]
  aimed [--data-root <path>] doctor
  ```
  *(Default `--ttl-minutes` is `30`, valid range `5..1440`; `<uuid>` is a lowercase 36-char UUIDv7 `Guid.CreateVersion7().ToString("D")`; `--help` and `--version` are supported on both `aimed` and `AiMedical.Bot.Host`. `aimed doctor` validates SQLCipher/ACL health, Telegram Bot API long-polling/topics configuration, and active `LlmInferenceOptions` readiness—including `AllowLoopbackHttp` / remote `https://` URL checks, snake_case enum binding, and live `Azure.Identity` `DefaultAzureCredential` token acquisition on `https://ai.azure.com/.default` when `Auth = entra_id`—while referencing `Domain` + `Storage` `.csproj`s only and never referencing `AiMedical.Harness` or `Microsoft.Copilot`.)*

### 3.5 Production Linux Deployment & Atomic Symlink Update Layout (`ADR-011`)

Production Linux hosts separate immutable release binaries (`/opt/aimed/`), operator configuration (`/etc/aimed/`), single-word CLI ergonomics (`/usr/local/bin/aimed`), and persistent encrypted vaults (`--data-root`, e.g., `/mnt/vault/aimed` or `/var/lib/aimed`):

```text
/opt/aimed/
├── releases/
│   ├── v1.1.0/                             # Prior retained release (previous 2 releases kept alongside active for instant rollback)
│   └── v1.2.0/                             # Immutable self-contained .NET 10 bundle (linux-x64 | linux-arm64, PublishSingleFile=false)
│       ├── VERSION                         # Release version marker
│       ├── bin/
│       │   ├── AiMedical.Bot.Host          # Worker binary (--data-root <path>, --help, --version)
│       │   ├── aimed                       # Operator CLI binary (AiMedical.Cli)
│       │   ├── copilot-runtime / runtime.node # Intact Microsoft.Copilot.SDK native sidecars
│       │   └── libe_sqlcipher.so           # Intact SQLCipher 4 native library
│       └── deploy/linux/                   # Bundled install-or-update.sh, aimed-bot.service, aimed-launcher.sh, aimed.env.example
└── current -> /opt/aimed/releases/v1.2.0   # Atomic symlink flipped during install, upgrade, or rollback

/usr/local/bin/aimed                        # Wrapper (deploy/linux/aimed-launcher.sh): when id -un != aimed-svc, re-execs via
                                            # `sudo -H -u aimed-svc`, sources /etc/aimed/aimed.env, and runs /opt/aimed/current/bin/aimed "$@"
/etc/aimed/aimed.env                        # 0600 env file inside 0700 /etc/aimed (AIMED__DATAROOT, TELEGRAM__*, AIMED__INFERENCE__*)
/etc/systemd/system/aimed-bot.service       # Hardened systemd unit running /opt/aimed/current/bin/AiMedical.Bot.Host --data-root ${AIMED__DATAROOT}
/etc/systemd/system/aimed-bot.service.d/data-root.conf # Managed drop-in granting ProtectSystem=strict ReadWritePaths=<data-root>
/mnt/vault/aimed/ (or /var/lib/aimed/)      # Persistent --data-root (0700 aimed-svc:aimed-svc) untouched across binary upgrades & OS reinstalls
```

- **GitHub Actions Release Pipeline (`.github/workflows/release.yml`):** Triggered on `v*.*.*` tags and `workflow_dispatch`. Executes the full build, `NetArchTest`, unit/eval, and PHI/secret guard gates (`verify-repo-guards.ps1` + Squad health), publishes self-contained `linux-x64` and `linux-arm64` archives (`aimed-<version>-<rid>.tar.gz`) with `PublishSingleFile=false` (so native `copilot-runtime`, `runtime.node`, and `libe_sqlcipher.so` sidecars remain intact inside `bin/` next to `AiMedical.Bot.Host` and `aimed`), bundles `deploy/linux/{install-or-update.sh,aimed-bot.service,aimed-launcher.sh,aimed.env.example}`, generates `SHA256SUMS.txt` with build provenance attestations, and uploads assets to GitHub Releases.
- **Zero-Data-Loss Atomic Upgrades & Instant Rollback (`deploy/linux/install-or-update.sh`):** Verifies archive integrity against `SHA256SUMS.txt` (downloading `--version vX.Y.Z` directly from GitHub Releases or reading `--archive <path>`), extracts into `/opt/aimed/releases/<version>/`, provisions `aimed-svc` + `/etc/aimed/aimed.env` + `/usr/local/bin/aimed` + `aimed-bot.service.d/data-root.conf`, atomically flips `/opt/aimed/current`, and restarts `aimed-bot.service`. On startup, `AiMedical.Bot.Host` applies forward-only idempotent SQLCipher schema migrations without touching `{DataRoot}` blobs or existing rows, while SQLite WAL mode safely coordinates concurrent `AiMedical.Bot.Host` + `aimed` CLI access to `control.db`. Previous 2 release directories are retained (`KEEP_RELEASES=3` total) so `install-or-update.sh --rollback <vX.Y.Z>` flips `/opt/aimed/current` back and restarts `aimed-bot.service` instantaneously.

---

## 4. `.NET 10` Clean Architecture Assembly Map (`AiMedical.slnx`)

### 4.1 Solution Inventory

**Only these nine assemblies exist in `AiMedical.slnx`** (ADR-007). Every assembly targets `net10.0` under `Directory.Build.props` (`Nullable=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-all`, `Deterministic=true`, `ManagePackageVersionsCentrally=true`, `NuGetAuditLevel=low`), with `Microsoft.Data.Sqlite.Core`, `SQLitePCLRaw.bundle_e_sqlcipher`, `Azure.Core`, `Azure.Identity`, and `System.CommandLine` (`3.0.0`) pinned in `Directory.Packages.props` (ADR-007, ADR-008, ADR-010, ADR-011):

| Solution Folder | Project Path | Layer / Role | Exact `.csproj` Project References | Key Responsibilities & Constraints |
| :--- | :--- | :--- | :--- | :--- |
| `/src/` | `src/AiMedical.Domain` | **Core Domain** | *(None)* | Pure BCL domain entities, lowercase 36-char UUIDv7 IDs (`user_id`, `patient_id`, `invite_id`, `document_id`, `observation_id`, `goal_id`, `routine_id`, `workout_session_id`, `workout_set_id`), `TopicPurpose` / `SessionPurpose` (`Clinical`, `PersonalTrainer`), ontology value objects (`LoincCode`, `RxCui`, `UcumUnit`), shared contracts (`IPatientClinicalScope` / `PatientExecutionScope`, `ITrainerPatientScope` / `TrainerExecutionScope`, `GroundedClinicalAdviceDto`, `TrainingDiaryAnalysisDto`, `TrainingRoutineProposalDto`, `ReadOnlyMedicalTrainingProfileDto`, `EvidenceChunk`, `EntailmentVerdictDto`, `TrainerSafetyVerdictDto`, `LlmInferenceOptions`, `InferenceAuthMode`), and repository/cache/charting port interfaces. Zero I/O, zero external NuGet coupling (`Azure.Core`, `Azure.Identity`, and `System.CommandLine` forbidden). |
| `/src/` | `src/AiMedical.ClinicalEngine` | **Deterministic Clinical & Training Core** | `AiMedical.Domain` | **100% deterministic, stateless, and LLM-free (`Azure.Core`, `Azure.Identity`, and `System.CommandLine` forbidden).** `decimal`-based UCUM unit converters, `TimeProvider` + `DateOfBirth` exact age & pediatric/adult mode selector, 2021 CKD-EPI & Bedside Schwartz eGFR, BMI/growth percentiles, age/sex reference range & panic-value classifiers, longitudinal deltas, `mg/kg` dosing bound math, and `decimal`-based `TrainingAnalyticsCalculator` (`load_kg`, `tonnage_kg`, Epley/Brzycki `e1rm_kg`, `rpe`, `acwr`, progressive overload deltas, weekly volume-spike ratios, stall/deload signals, pain-flag regressions, and `Age < 18` youth bounds prohibiting `1RM`/`< 6`-rep max testing and requiring `reps >= 8` in `8..15` range, `RPE <= 8.0`, `RIR >= 2`). |
| `/src/` | `src/AiMedical.Grounding` | **Biomedical Evidence Infrastructure** | `AiMedical.Domain` | **Zero `Azure.Core`, `Azure.Identity`, or `System.CommandLine` coupling.** Read-only HTTP connectors (`IHttpClientFactory` + `Microsoft.Extensions.Http.Resilience`), PHI-free query guard, LOINC/RxNorm lookup adapters, MedlinePlus Connect, StatPearls/PubMed guidelines, USPSTF/NICE, OpenFDA/DailyMed, and provenance-tagged `EvidenceChunk` retrieval. |
| `/src/` | `src/AiMedical.Storage` | **Persistence, Ingestion & Charting Infrastructure** | `AiMedical.Domain` | **References `AiMedical.Domain` ONLY (`ClinicalEngine`, `Grounding`, `Azure.Core`, `Azure.Identity`, and `System.CommandLine` forbidden).** Implements `Domain` repository/cache/charting interfaces: `control.db` (`accounts`, `onboarding_invites` `token_sha256` BLOB, `topic_patient_routes` with `topic_purpose` and `CHECK (topic_purpose = 'clinical' OR message_thread_id > 0)`, `security_audit_events`), per-user SQLCipher `medical.db` (clinical tables, `copilot_sessions` enforcing `UNIQUE (patient_id, session_purpose)`, `STRICT` `training_goals` / `training_routines` / `workout_sessions` / `workout_sets` with canonical `'hinge'` movement slugs and pain columns), `ITrainerPatientScope` read-only medical projection + training-only write repositories (`UpdateWorkoutSetAsync` included), AES-256-GCM `{blob_id}.enc` blob store, multilingual PDF & Name+DOB extraction, local ontology synonym catalog, and **in-memory** biomarker + training progression PNG chart rendering. |
| `/src/` | `src/AiMedical.Harness` | **Multi-Specialist AI Application Layer** | `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding` | **Never references `AiMedical.Storage` (wired via `Domain` interfaces in `Bot.Host`); `Azure.Core` and `Azure.Identity` permitted; `System.CommandLine` forbidden.** `Microsoft.Copilot.SDK` v2 orchestration in `CopilotClientMode.Empty` via `LlmInferenceOptions` (`AllowLoopbackHttp = false`, `InferenceAuthMode` `entra_id` / `api_key` / `none`) across `copilot`, `openai_compatible` (`SessionInferenceOptions`), and `azure_foundry` (`/openai/v1` & `/models` -> `Type = "openai"` vs native Azure resource & `/api/projects/<project>` -> `Type = "azure"`, keyless Entra ID `BearerTokenProvider`/`DefaultAzureCredential` on `https://ai.azure.com/.default` or `ApiKey`, distinct `primary` & `verifier` providers), mandatory `LlmPromptPiiScrubber`, per-`(UserId, PatientId, SessionPurpose)` `CopilotSession` registry, closure-bound `IPatientClinicalScope` and `ITrainerPatientScope` tools, MARC clinical + Personal Trainer specialists, ADR-005 language mirroring, `GroundedClinicalAdviceDto` & `TrainingRoutineProposalDto` `ResponseSchema` enforcement, and `OnAgentStop` entailment, red-flag, and mandatory diary/injury verification (`EntailmentVerdictDto`). |
| `/src/` | `src/AiMedical.Bot.Host` | **Worker Composition Root** | `AiMedical.Domain`, `AiMedical.Harness`, `AiMedical.Storage` | **`Azure.Core`, `Azure.Identity`, and `System.CommandLine` (`3.0.0`, for `--data-root <path>`, `--help`, `--version`) permitted.** `.NET 10` `BackgroundService` running outbound Telegram Bot API 9.4 long-polling, `--data-root` > `AIMED__DATAROOT` > platform-default resolution, silent allowlist gate + group-leaked token burn, `/start <token>` onboarding wizard (binding `self` clinical to `message_thread_id = 0`), Private-Chat Forum Topic lifecycle (`createForumTopic` `message_thread_id > 0` + `control.db.topic_patient_routes` for every `/dependant add` `clinical` profile and every `/trainer start` `🏋️ Personal Trainer — <PatientName>` `personal_trainer` topic, including `self`), trainer-topic clinical PDF/image upload refusal (`TRN-ISO-06`), hard DOB mismatch guard UX, and localized message + in-memory biomarker & training progression PNG chart delivery. |
| `/src/` | `src/AiMedical.Cli` | **Admin CLI Composition Root** | `AiMedical.Domain`, `AiMedical.Storage` | **`System.CommandLine` (`3.0.0`, for subcommands, `--data-root <path>`, `--help`, `--version`) and `Azure.Core`/`Azure.Identity` (for `aimed doctor` Entra ID token checks on `https://ai.azure.com/.default`) permitted.** Offline host CLI (`AssemblyName=aimed`) for user vault provisioning (`aimed user create`), user listing (`aimed user list`), invite regeneration (`aimed invite regenerate`), account revocation (`aimed user revoke`), and host/vault/inference readiness validation (`aimed doctor`, probing `LlmInferenceOptions` across `copilot`, `openai_compatible`, and `azure_foundry` without referencing `AiMedical.Harness` or `Microsoft.Copilot`). **Only `AiMedical.Cli` may use `System.Console`.** |
| `/tests/` | `tests/AiMedical.Architecture.Tests` | **Architectural Fitness Tests** | All `/src/` projects (inspection) | `NetArchTest` suite executed on `Microsoft.Testing.Platform` verifying the exact 9-assembly `.csproj` DAG, enforcing `Azure.Core`/`Azure.Identity` and `System.CommandLine` (`3.0.0`) layer boundaries, proving `Domain` and `ClinicalEngine` remain 100% free of LLM, HTTP, SQLite, and Telegram references, checking CPM pins, and auditing banned symbols, synthetic key canaries (`TEST_REDACTED_API_KEY_PLACEHOLDER`), and tool-scoping rules. |
| `/tests/` | `tests/AiMedical.UnitTests` | **Unit, Integration & Clinical/Trainer Eval Suite** | All `/src/` projects | Deterministic clinical & `decimal` `TrainingAnalyticsCalculator` boundary tests (`FakeTimeProvider`), `--data-root` > `AIMED__DATAROOT` > platform-default precedence tests, pediatric cutoff tests, `FixedTimeEquals` token redemption concurrency & group-leak burn tests, `LlmInferenceOptions` (`AllowLoopbackHttp = false`, `InferenceAuthMode`) & backend tests, `ITrainerPatientScope` (`UpdateWorkoutSetAsync`, clinical write-denial, and `TRN-ISO-06` trainer PDF upload refusal) negative tests, synthetic multilingual PDF fixtures, `EntailmentVerdictDto` & trainer diary-gate tests, and end-to-end clinical + Personal Trainer safety evaluations. |

### 4.2 Assembly Dependency Graph (Mermaid)

```mermaid
graph TD
    subgraph Composition Roots
        BOT[AiMedical.Bot.Host<br/>Outbound Telegram Worker · Clinical & Trainer Topics]
        CLI[AiMedical.Cli · AssemblyName=aimed<br/>Offline Admin CLI & Inference Doctor Probe]
    end

    subgraph Application & AI Orchestration
        HAR[AiMedical.Harness<br/>Copilot SDK v2 · CopilotClientMode.Empty<br/>copilot / openai_compatible / azure_foundry<br/>MARC Clinical + Personal Trainer + OnAgentStop]
    end

    subgraph Infrastructure Adapters
        STO[AiMedical.Storage<br/>control.db · SQLCipher medical.db + STRICT Training Diary<br/>blobs/{blob_id}.enc · In-Memory Biomarker & Trainer Charts]
        GRD[AiMedical.Grounding<br/>PHI-Free Biomedical Connectors<br/>LOINC/RxNorm · NCBI · OpenFDA]
    end

    subgraph Pure Deterministic Core
        CE[AiMedical.ClinicalEngine<br/>100% Deterministic & LLM-Free<br/>UCUM · eGFR · Pediatric Mode · TrainingAnalyticsCalculator]
        DOM[AiMedical.Domain<br/>UUIDv7 IDs · IPatientClinicalScope · ITrainerPatientScope]
    end

    BOT --> HAR
    BOT --> STO
    BOT --> DOM

    CLI --> STO
    CLI --> DOM

    HAR --> GRD
    HAR --> CE
    HAR --> DOM

    STO --> DOM

    GRD --> DOM
    CE --> DOM
```

### 4.3 Strict Dependency & Purity Rules

1. **`AiMedical.ClinicalEngine` Is 100% Deterministic and LLM-Free:**
   - **Forbidden dependencies (enforced by `AiMedical.Architecture.Tests`):** `Microsoft.Copilot.*`, `Microsoft.Extensions.AI*`, `OpenAI*`, `Azure.AI.*`, `Azure.Core*`, `Azure.Identity*`, `System.CommandLine*`, `Telegram.Bot*`, `Microsoft.Data.Sqlite*`, `System.Net.Http*`, `System.IO.File*`.
   - **Precision & Determinism (enforced by `BannedApiAnalyzers` + code review):** Clinical thresholds, conversions, `mg/kg` dosing bounds, and all externally facing `TrainingAnalyticsCalculator` and workout DTO values (`load_kg`, `tonnage_kg`, `e1rm_kg`, `rpe`, `acwr`) use `decimal` (never `double`; IEEE-754 `Math.Pow` is confined strictly inside published clinical power equations such as CKD-EPI and rounded deterministically to clinical significant figures). Ambient wall-clock properties and `System.Random` are compile-time errors (`RS0030`); callers pass explicit `DateOnly` observation/workout dates or an injected `System.TimeProvider`.
2. **`AiMedical.Domain` Has Zero Outward Couplings:**
   - Contains no ORM attributes, no JSON transport SDK types, no CLI parser types (`System.CommandLine` forbidden), no cloud auth SDK types (`Azure.Core` / `Azure.Identity` forbidden), and no infrastructure exceptions.
3. **Exact `.csproj` Port Inversion, `Azure.Identity` & `System.CommandLine` Layer Rules (ADR-007, ADR-008, ADR-010, ADR-011):**
   - `AiMedical.Storage` references `AiMedical.Domain` **only**—never `AiMedical.ClinicalEngine` or `AiMedical.Grounding`.
   - `AiMedical.Harness` references `AiMedical.Domain`, `AiMedical.ClinicalEngine`, and `AiMedical.Grounding` **only**—never `AiMedical.Storage` or `Telegram.Bot`; repository/cache/charting ports declared in `AiMedical.Domain` are wired in `AiMedical.Bot.Host`.
   - `AiMedical.Bot.Host` references `AiMedical.Domain`, `AiMedical.Harness`, and `AiMedical.Storage`.
   - `AiMedical.Cli` (`AssemblyName=aimed`) references `AiMedical.Domain` and `AiMedical.Storage` (never `AiMedical.Harness` or `Microsoft.Copilot`).
   - **`Azure.Core` & `Azure.Identity` Layer Rule (`ADR-010`, enforced by `NetArchTest`):** Allowed **only** in `AiMedical.Harness` (`BearerTokenProvider` for `azure_foundry`), `AiMedical.Bot.Host` (`DefaultAzureCredential` DI registration), and `AiMedical.Cli` (`aimed doctor` Entra ID token checks on `https://ai.azure.com/.default`); **strictly forbidden** in `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, and `AiMedical.Storage`.
   - **`System.CommandLine` (`3.0.0`) Layer Rule (`ADR-011`, enforced by `NetArchTest`):** Centrally pinned in `Directory.Packages.props` (`3.0.0`); allowed **only** in the two executable composition roots `AiMedical.Bot.Host` (for `--data-root <path>`, `--help`, `--version`) and `AiMedical.Cli` (`aimed`); **strictly forbidden** in `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, and `AiMedical.Harness`.
4. **Static Analysis, Banned Symbols & Pinned Packages (`eng/`, `Directory.Packages.props`):**
   - Ban `System.Random` (forcing `RandomNumberGenerator`), `DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, and `System.Diagnostics.Process` across **all** `src/` projects.
   - Ban `System.Console` across **all** `src/` projects **except** `AiMedical.Cli`.
   - Pin `Microsoft.Data.Sqlite.Core`, `SQLitePCLRaw.bundle_e_sqlcipher`, `Azure.Core`, `Azure.Identity`, and `System.CommandLine` (`3.0.0`) in `Directory.Packages.props` (ADR-007, ADR-008, ADR-010, ADR-011).

---

## 5. End-to-End Runtime Data Flows

### 5.1 Flow A — Offline Provisioning, `/start <token>` Onboarding (`message_thread_id = 0`) & Dependant Forum Topic Creation

```mermaid
sequenceDiagram
    autonumber
    actor Admin as Host Admin (SSH/Local)
    participant CLI as AiMedical.Cli (aimed)
    participant Ctrl as control.db + SQLCipher Vault
    actor User as Mobile User (Telegram)
    participant TG as api.telegram.org
    participant Bot as AiMedical.Bot.Host

    Admin->>CLI: aimed user create --display-name "Primary Household" --ttl-minutes 30
    CLI->>Ctrl: Create /srv/aimed/users/{user_id}/blobs/ + SQLCipher medical.db (UUIDv7)
    CLI->>Ctrl: Insert accounts('pending_onboarding') + onboarding_invites(token_sha256 BLOB[32], TTL)
    CLI-->>Admin: Print single-use link https://t.me/<bot>?start=<token>
    Admin-->>User: Share link out-of-band (QR / secure channel)

    User->>TG: Tap deep-link (/start <token> in Private Chat)
    Bot->>TG: Outbound HTTPS getUpdates (long-polling)
    TG-->>Bot: Update(ChatType.Private, tg_user_id, chat_id, "/start <token>")
    Bot->>Ctrl: FixedTimeEquals verify token_sha256 (unused, not expired)
    Bot->>TG: Onboarding wizard prompts (collect DateOfBirth + SexAtBirth)
    User->>TG: Submit DateOfBirth + SexAtBirth
    Bot->>Ctrl: Insert primary 'self' patient in medical.db.patients; bind (chat_id, message_thread_id=0, topic_purpose='clinical') in topic_patient_routes; set accounts.status='active'
    Bot->>TG: Localized welcome in General thread (message_thread_id=0, NO createForumTopic) + non-SaMD disclaimer + "[➕ Add Dependant]" button
    opt User adds household dependant (/dependant add)
        User->>TG: "/dependant add" + submit Child DateOfBirth + SexAtBirth
        Bot->>TG: createForumTopic("🧒 Child: <Name>") -> returns message_thread_id > 0
        Bot->>Ctrl: Insert child patient + bind (chat_id, message_thread_id>0, topic_purpose='clinical') in topic_patient_routes
    end
```

### 5.2 Flow B — Multilingual Clinical Turn, Hard DOB Guard & 4-Layer Grounded Verification

```mermaid
sequenceDiagram
    autonumber
    actor User as Mobile User (RU/EN/CS)
    participant Bot as AiMedical.Bot.Host
    participant Sto as AiMedical.Storage (control.db + SQLCipher medical.db)
    participant Har as AiMedical.Harness (CopilotClientMode.Empty)
    participant CE as AiMedical.ClinicalEngine (Deterministic C#)
    participant Grd as AiMedical.Grounding (PHI-Free APIs)
    participant Ver as OnAgentStop Verifier (Cross-Model)

    User->>Bot: Upload Czech Lab PDF + Russian question in Child's Forum Topic
    Bot->>Sto: Allowlist check + resolve (chat_id, thread_id) -> Child PatientId via control.db.topic_patient_routes
    Bot->>Sto: Encrypt upload to blobs/{blob_id}.enc (quarantine) & extract PDF tables + Name/DOB header
    alt Extracted PDF DateOfBirth conflicts with Child Patient.DateOfBirth
        Bot-->>User: Hard block (never "Import Anyway" into active patient)! Offer: Route to Dependant | Create Dependant | Discard
    else Header matches Child PatientProfile
        Bot->>Har: Dispatch turn to isolated Session(UserId, Child PatientId) via IPatientClinicalScope (Language="ru")
        Har->>CE: Normalize units -> LOINC + UCUM; compute pediatric age, Schwartz eGFR, deltas & panic flags
        CE-->>Har: Deterministic CalculationResults + PanicValueFlags
        Har->>Sto: Mark {blob_id}.enc verified & persist normalized LabObservations via Domain port
        Har->>Grd: Query canonical English/LOINC evidence (zero PHI)
        Grd-->>Har: EvidenceChunk records with immutable CitationIds (MedlinePlus, StatPearls, Guidelines)
        Har->>Ver: Candidate GroundedClinicalAdviceDto (Russian text + CitationIds + CalculationIds)
        Ver->>Ver: Verify cross-model entailment, pediatric safety, anti-sycophancy & red-flag rules
        Ver-->>Bot: EntailmentVerdictDto (Approved) + in-memory PNG trend chart bytes (via Domain port)
        Bot-->>User: Localized Russian clinical summary + inline [Citation] refs + clinician questions + PNG stream
    end
```

### 5.3 Flow C — Personal Trainer Forum Topic (`message_thread_id > 0`), Upload Refusal (`TRN-ISO-06`) & Medically Safe Routine Prescription (ADR-008, ADR-009, ADR-010)

```mermaid
sequenceDiagram
    autonumber
    actor User as Mobile User (RU/EN/CS)
    participant TG as api.telegram.org
    participant Bot as AiMedical.Bot.Host
    participant Sto as AiMedical.Storage (control.db + SQLCipher medical.db)
    participant Har as AiMedical.Harness (copilot | openai_compatible | azure_foundry)
    participant CE as AiMedical.ClinicalEngine (TrainingAnalyticsCalculator)
    participant Ver as OnAgentStop Verifier (verifier Provider)

    User->>TG: "/trainer start" in Self General Clinical Chat (thread 0) or Dependant Clinical Topic (thread > 0)
    Bot->>Sto: Lookup UNIQUE(user_id, patient_id, topic_purpose='personal_trainer') in topic_patient_routes
    Bot->>TG: createForumTopic("🏋️ Personal Trainer — <PatientName>") -> message_thread_id > 0 (always dedicated, including self)
    Bot->>Sto: Bind (chat_id, message_thread_id > 0, topic_purpose='personal_trainer') -> patient_id
    Bot-->>User: Focus Trainer Topic + localized non-rehabilitative safety notice

    alt User uploads clinical PDF or image inside personal_trainer Topic (TRN-ISO-06)
        User->>Bot: Upload lab PDF / clinical image in 🏋️ Personal Trainer — <PatientName>
        Bot-->>User: Refuse trainer-side download/ingestion/storage (0 blobs/rows written); reply in user's language directing upload to Patient's Clinical Topic (thread 0 for self, or dependant clinical Topic > 0)
    else User logs workout & requests next routine inside personal_trainer Topic
        User->>Bot: "3 sets of 10 reps of Romanian deadlift 80kg, RPE 8 — next week's lower-body plan?"
        Bot->>Sto: Resolve (chat_id, thread_id > 0) -> (PatientId, topic_purpose='personal_trainer')
        Bot->>Har: Dispatch to isolated Session(UserId, PatientId, SessionPurpose='personal_trainer') via ITrainerPatientScope
        Har->>Sto: LogWorkoutSessionAsync / UpdateWorkoutSetAsync (decimal math, 'hinge', UUIDv7; training tables RW only)
        Har->>Sto: GetReadOnlyMedicalTrainingProfileAsync() (injuries, chronic conditions, BMI, labs, meds, Age<18; ZERO clinical writes)
        Har->>CE: GetTrainingDiaryAnalysisAsync() -> decimal tonnage_kg, Epley/Brzycki e1rm_kg, overload delta, acwr & pain flags
        CE-->>Har: TrainingDiaryAnalysisDto + CalculationProvenanceIds
        Har->>Ver: Candidate TrainingRoutineProposalDto (RoutineId, GoalId, BasedOnDiaryThroughUtc, AnalyzedSessionCount, AppliedMedicalConstraintNotes, WorkoutDays, ...)
        Ver->>Ver: Enforce mandatory diary + RO medical tool calls, injury/pain/youth <18y safety & language mirroring
        Ver-->>Bot: TrainerSafetyVerdictDto / EntailmentVerdictDto (Approved) + SaveTrainingRoutineAsync + optional in-memory PNG stream
        Bot-->>User: Localized routine + progression summary + safety accommodations + PNG chart stream
    end
```

---

## 6. Cross-Agent Architectural Contracts (`AiMedical.Domain`)

To keep parallel implementation across `data`, `backend`, `security`, `ai`, `tester`, `Rai`, and `Fact Checker` friction-free, the following seven boundary contracts in `AiMedical.Domain` are canonical (ADR-007, ADR-008, ADR-009, ADR-010) unless amended in `.squad/decisions.md`:

### 6.1 `IPatientClinicalScope` / `PatientExecutionScope` (Security & Routing -> Storage & Harness)
- Resolved **exclusively** inside `AiMedical.Bot.Host` middleware after passing the `control.db` allowlist gate (`accounts.status = 'active'`), resolving `(telegram_chat_id, message_thread_id) -> (patient_id, topic_purpose = 'clinical')` in `control.db.topic_patient_routes` (`message_thread_id = 0` for `self` clinical; `message_thread_id > 0` created via `createForumTopic` for dependant clinical profiles), and loading `Patient` demographics (`date_of_birth`, `sex_at_birth`) from the user's SQLCipher `medical.db`.
- Carries lowercase 36-char UUIDv7 `(UserId, PatientId)` plus `(SessionPurpose.Clinical, DateOnly DateOfBirth, SexAtBirth, PediatricClinicalMode, DetectedTurnLanguage)`.
- **Hard Invariant:** No `AIFunction` tool registered in `AiMedical.Harness` may expose `userId` or `patientId` in its JSON schema parameters; tools close over the server-resolved `IPatientClinicalScope` (`PatientExecutionScope`).

### 6.2 `PdfPatientIdentityCheck`, Hard DOB Mismatch Block & Trainer-Topic Upload Refusal (Storage -> Security & Bot.Host)
- Clinical document/image ingestion is permitted **exclusively** inside `topic_purpose = 'clinical'` threads (`message_thread_id = 0` for `self`, or `message_thread_id > 0` for a dependant's clinical Forum Topic). Any PDF or image uploaded inside a `topic_purpose = 'personal_trainer'` Topic is **never** routed, downloaded, staged, ingested, or written as `{blob_id}.enc` from the trainer thread; `AiMedical.Bot.Host` refuses trainer-side ingestion/storage and replies in the user's language (`ADR-005`) directing them to upload clinical documents in that patient's Clinical Topic (`TRN-ISO-06`).
- Inside `clinical` Topics, uploaded documents are written solely as AES-256-GCM encrypted `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` files (initially marked `quarantine` in `medical.db`).
- Pre-commit header validation compares extracted patient identifiers (normalized name tokens + `DateOnly? ExtractedDob`, including Czech birth-number date decoding without persisting or exposing raw national IDs in LLM prompts) against `IPatientClinicalScope`.
- **Hard DOB Mismatch Block (ADR-007):** Whenever extracted PDF `DateOfBirth` conflicts with the active Topic's `Patient.DateOfBirth`, the bot **never** offers an `"Import Anyway"` override into the active patient; it offers **only** `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`.

### 6.3 `ClinicalEvaluationBundle` (Harness -> ClinicalEngine)
- Inputs: `PatientDemographics (DateOfBirth, SexAtBirth, WeightKg?, HeightCm?)`, `EvaluationTimestamp` (via `TimeProvider` or lab collection date), and canonicalized `LoincCode` + `decimal Value` + `UcumUnit` (`observation_id` as UUIDv7).
- Outputs: `CalculationProvenanceId`, canonical SI & conventional values, age/sex-specific `ReferenceInterval`, `AbnormalityFlag` (`Low`, `Normal`, `High`, `CriticalPanicLow`, `CriticalPanicHigh`), pediatric/adult equation selector metadata (e.g., `BedsideSchwartz_2009` vs. `CKDEPI_2021_Creatinine`), and longitudinal delta percentage/slope.

### 6.4 `EvidenceChunk` & `GroundedClinicalAdviceDto` (Grounding <-> Harness)
- Every external medical fact retrieved by `AiMedical.Grounding` is wrapped in an immutable `EvidenceChunk(CitationId, SourceSystem, CanonicalIdentifier, Title, PublicationYear, EvidenceTier, VerbatimExcerpt)`.
- `AiMedical.Harness` enforces a strict JSON `ResponseSchema` (`GroundedClinicalAdviceDto`) where every clinical claim carries `SupportingCitationIds[]` and/or `CalculationProvenanceIds[]`, `ClinicianFollowUpQuestions[]`, `LocalizedDisclaimer`, and `UserLanguageTag`.

### 6.5 `EntailmentVerdictDto` & `TrainerSafetyVerdictDto` (`OnAgentStop` Safety Gates)
- Before any assistant turn reaches Telegram, the `OnAgentStop` hook invokes an independent `verifier` provider/model configuration against `(UserPrompt, ClinicalEvaluationBundle | TrainingDiaryAnalysisDto, RetrievedEvidenceChunks | ReadOnlyMedicalTrainingProfileDto, CandidateDto)` returning an `EntailmentVerdictDto` (clinical) or `TrainerSafetyVerdictDto` (Personal Trainer).
- Any hallucinated `CitationId`, unsupported numerical claim, adult threshold or maximal/`< 6`-rep load applied to a pediatric (`Age < 18`) patient, sycophantic validation of unsafe self-medication or training through acute pain, omitted mandatory Personal Trainer pre-routine tool calls, or missing emergency escalation on a `CriticalPanic*` / red-flag symptom produces a rejected verdict—forcing bounded single-retry synthesis or deterministic safe fallback.

### 6.6 `LlmInferenceOptions`, `Azure.Identity` Layer Rules & ZDR Governance (`ADR-008`, `ADR-010`)
- Configures `Microsoft.Copilot.SDK` v2 `CreateSessionOptions` in `AiMedical.Harness` via `LlmInferenceOptions` bound to `AIMED__INFERENCE__*` with snake_case enum parsing (`LlmInferenceMode`: `copilot` | `openai_compatible` | `azure_foundry`; `WireApi`: `responses` | `completions`; `InferenceAuthMode`: `entra_id` | `api_key` | `none`) and `bool AllowLoopbackHttp = false` (`AIMED__INFERENCE__ALLOWLOOPBACKHTTP`), keeping `#pragma warning disable MCPSDK001` scoped strictly inside `SessionInferenceOptionsFactory`:
  1. **`copilot` (default):** GitHub Copilot subscription (`GitHub.Capi.Enabled = true`, `Auth = InferenceAuthMode.None`).
  2. **`openai_compatible`:** Sets `GitHub.Capi.Enabled = false` and binds `SessionInferenceOptions` (`NamedProviderConfig` with `Type = "openai"`, `BaseUrl`, `WireApi = "responses" | "completions"`, `Auth = InferenceAuthMode.ApiKey` via `ApiKey` or `InferenceAuthMode.None` on verified loopback when `AllowLoopbackHttp == true`) supporting OpenAI, LiteLLM, vLLM, Ollama, Foundry Local, and OpenRouter. Plaintext `http://` is rejected by default (`AllowLoopbackHttp = false`) and permitted **only** when `AllowLoopbackHttp == true` on `127.0.0.1` / `[::1]` / `localhost` with auto-redirects disabled; all remote endpoints require `https://` (e.g., `https://vllm.internal.example/v1`). Synthetic tests use `TEST_REDACTED_API_KEY_PLACEHOLDER` (never real-key prefixes).
  3. **`azure_foundry`:** Sets `GitHub.Capi.Enabled = false` and maps endpoint topologies deterministically:
     - `/openai/v1` (or `/openai/v1/`) and Foundry `/models` (or `/models/`) routes -> `Type = "openai"` (`WireApi = "responses" | "completions"`).
     - Native Azure OpenAI resource hosts (`https://<resource>.openai.azure.com`) and Azure AI Foundry project URLs (`https://<host>/api/projects/<project>`) -> `Type = "azure"` (with optional `AzureApiVersion` mapped to `Azure.ApiVersion`).
     - Authenticates via `InferenceAuthMode.EntraId` (`entra_id`, keyless `Azure.Identity` `DefaultAzureCredential` + in-process `NamedProviderConfig.BearerTokenProvider` on scope `https://ai.azure.com/.default`, failing closed on token error) or `InferenceAuthMode.ApiKey` (`api_key`).
- **Distinct `primary` & `verifier` Providers & `Azure.Identity` Layer Rules:** `Inference.Providers` defines distinct `primary` and `verifier` named providers/models (`VerifierModel`, optional `VerifierProviderType`, `VerifierBaseUrl`, `VerifierWireApi`, `VerifierAuth`, `VerifierApiKey`) for cross-model `OnAgentStop` verification. `Azure.Core` and `Azure.Identity` are permitted **only** in `AiMedical.Harness`, `AiMedical.Bot.Host`, and `AiMedical.Cli` (for `aimed doctor` Entra ID token probes), and are **forbidden** in `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, and `AiMedical.Storage`.
- **Mandatory Civil PII Scrubbing & Zero-Data-Retention (ZDR) Governance:** Across **all** `LlmInferenceMode` backends, deterministic C# `LlmPromptPiiScrubber` strips direct civil/contact identifiers (`display_name`, patient header full names, national IDs such as Czech *rodné číslo*, street addresses, phone/email, and upload filenames) prior to prompt assembly. Whenever routing real household health or training context to an external endpoint (`azure_foundry`, remote `openai_compatible`, or `copilot`), operators MUST verify contractual **Zero Data Retention (ZDR)**, disable provider prompt/completion logging, abuse-monitoring retention, and model-training opt-ins, and deploy within compliant regional data-residency boundaries (never consumer free-tier or prompt-logging aggregators).

### 6.7 `ITrainerPatientScope` / `TrainerExecutionScope` & `TrainingRoutineProposalDto` (`ADR-009`, `ADR-010`)
- **`ITrainerPatientScope` / `TrainerExecutionScope` (Verbatim `specs/02` Contract — Security & Routing -> Storage & Harness):**
  - Least-privilege Personal Trainer port interface (intentionally **does not** inherit from `IPatientClinicalScope`) resolved exclusively in `AiMedical.Bot.Host` when `control.db.topic_patient_routes.topic_purpose == 'personal_trainer'` (`message_thread_id > 0`, provisioned via `/trainer start` `createForumTopic` as `🏋️ Personal Trainer — <PatientName>`—**including for `self`**—with `UNIQUE (user_id, patient_id, topic_purpose)`), binding to an isolated `CopilotSession` (`UNIQUE (patient_id, session_purpose)` with `session_purpose = 'personal_trainer'` in `medical.db.copilot_sessions`).
  - Exposes **read-only** clinical safety context and **write-scoped** training goal/diary/routine operations (all numeric metrics using `decimal`, never `double`), with **zero** clinical write or blob methods and zero `userId`/`patientId` tool JSON parameters:
  ```csharp
  namespace AiMedical.Domain.Training;

  // All entity Guid values use UUIDv7 (Guid.CreateVersion7()) persisted as lowercase 36-char "D" strings in SQLite STRICT tables.
  public interface ITrainerPatientScope
  {
      TrainerExecutionScope ExecutionScope { get; } // TopicPurpose == TopicPurpose.PersonalTrainer; MessageThreadId > 0

      // Training goals (training_goals)
      Task<TrainingGoalDto?> GetActiveTrainingGoalAsync(CancellationToken ct);
      Task<TrainingGoalDto> SetTrainingGoalAsync(SetTrainingGoalRequestDto request, CancellationToken ct);

      // Workout diary logging & inline [✏️ Edit Set] / [⚠️ Flag Pain] updates (workout_sessions + workout_sets; decimal math)
      Task<WorkoutSessionLoggedDto> LogWorkoutSessionAsync(LogWorkoutSessionRequestDto request, CancellationToken ct);
      Task<WorkoutSetUpdatedDto> UpdateWorkoutSetAsync(UpdateWorkoutSetRequestDto request, CancellationToken ct);

      // Mandatory pre-prescription analysis & read-only clinical safety projection (zero clinical write/blob methods)
      Task<TrainingDiaryAnalysisDto> GetTrainingDiaryAnalysisAsync(int lookbackDays, CancellationToken ct);
      Task<ReadOnlyMedicalTrainingProfileDto> GetReadOnlyMedicalTrainingProfileAsync(CancellationToken ct);

      // Validated routine persistence (training_routines; supersedes prior active routine atomically)
      Task<TrainingRoutineSavedDto> SaveTrainingRoutineAsync(
          TrainingRoutineProposalDto proposal,
          string medicalConstraintsSnapshotJson,
          CancellationToken ct);
  }
  ```
- **`TrainingRoutineProposalDto` (Verbatim `specs/02` Contract — Harness <-> `ClinicalEngine` & `OnAgentStop`):**
  - Structured `ResponseSchema` DTO using exact `decimal` metrics (`load_kg`, `tonnage_kg`, `e1rm_kg`, `rpe`, `acwr`) and binding every proposed routine to deterministic `TrainingAnalyticsCalculator` outputs, read-only medical constraint notes, youth `< 18y` submaximal bounds (`1RM` / `< 6`-rep max testing prohibited; prescribed `reps >= 8` in `8..15` range, `RPE <= 8.0m`, `RIR >= 2`), and exertional red-flag stop semantics, verified by `OnAgentStop` before presentation or `SaveTrainingRoutineAsync(..., medicalConstraintsSnapshotJson, ct)` persistence:
  ```csharp
  namespace AiMedical.Domain.Training;

  public sealed record TrainingRoutineProposalDto(
      Guid RoutineId,                                          // UUIDv7 -> training_routines.routine_id
      Guid GoalId,                                             // UUIDv7 -> training_routines.goal_id
      string Title,
      DateTimeOffset BasedOnDiaryThroughUtc,                   // Must match in-turn GetTrainingDiaryAnalysisAsync watermark
      int AnalyzedSessionCount,                                // >= 0 sessions analyzed through BasedOnDiaryThroughUtc
      bool ExertionalRedFlagStopTriggered,                     // True on chest pain, syncope, acute tear/pop, radicular deficit -> 0 exercises prescribed
      string? ExertionalRedFlagEscalationMessage,              // Localized urgent stop-exertion & medical escalation message when triggered
      IReadOnlyList<string> AppliedMedicalConstraintNotes,     // Explicit injury, chronic-condition, lab/medication, or youth <18y accommodations
      IReadOnlyList<PrescribedWorkoutDayDto> WorkoutDays,      // Empty when ExertionalRedFlagStopTriggered == true
      IReadOnlyList<string> CalculationProvenanceIds,
      IReadOnlyList<EvidenceCitationDto> EvidenceCitations,
      string UserLanguageTag);
  ```
  - **Mandatory Diary & Medical Safety Gate:** `OnAgentStop` deterministically rejects any `TrainingRoutineProposalDto` if `GetTrainingDiaryAnalysisAsync` or `GetReadOnlyMedicalTrainingProfileAsync` was not invoked during the turn, if `BasedOnDiaryThroughUtc` does not match the in-turn diary watermark, or if the proposed routine violates documented injuries, pain-flag regressions, volume-spike safety ceilings, exertional red-flag stop rules, or `Age < 18` youth training bounds.

