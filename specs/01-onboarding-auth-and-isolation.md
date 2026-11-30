# Spec 01 — Cryptographic Onboarding, Telegram Allowlisting, Vault Isolation & PHI Hygiene

- **Status:** Approved Baseline Specification (Reconciled to ADR-007, ADR-008, ADR-009, ADR-010 & ADR-011)
- **Owner:** `security` (Security Engineer; ADR-007 cross-spec alignment by `backend`; ADR-010 & ADR-011 cross-spec alignment by `docs`)
- **Date:** 2026-11-30
- **Governing ADRs:** ADR-001 (Zero-inbound-port home-server topology), ADR-002 (CLI-provisioned single-use deep-link onboarding & per-user vault isolation), ADR-003 (Household dependants via Telegram Private-Chat Topics), ADR-004 (`Microsoft.Copilot.SDK` `CopilotClientMode.Empty` & 4-layer medical grounding), ADR-005 (Automatic language mirroring & canonical English/LOINC retrieval), ADR-006 (`.NET 10` build, analyzer, and secret/PHI guardrails), ADR-007 (Canonical cross-spec & scaffold contract alignment), ADR-008 (Pluggable LLM inference backends: `copilot`, `openai_compatible` & `azure_foundry`), ADR-009 (Personal Trainer dedicated Forum Topic, training diary & read-only medical safety context), ADR-010 (Post-review canonical alignment for inference backends & Personal Trainer), ADR-011 (Production Linux release pipeline, `--data-root` precedence, `aimed-svc` isolation & `System.CommandLine` `3.0.0`)

---

## 1. Repository Guardrail Audit Baseline

Before authoring feature code, the repository's secret, PHI, and static-analysis guardrails were audited and verified:

| Control Artifact | Scope | Audit Findings & Remediations Applied |
| :--- | :--- | :--- |
| `.gitignore` | Working-tree exclusion | **Pass.** Blocks `*.pdf`/`*.PDF`, `*.dcm`/`*.dicom`, `*.hl7`, `*.fhir.json` (except `tests/fixtures/synthetic/**`), `data/`, `users/`, `vault/`, `*.db*`, `*.sqlite*`, `.env*` (except `.env.example`), `*.pem`/`*.key`/`*.pfx`/`*.p12`/`*.kdbx`, `appsettings.*local.json`, `secrets.json`, and `.squad/` runtime logs/sessions. |
| `.gitleaks.toml` | Commit/PR/CI secret & PHI scan | **Hardened (ADR-007, ADR-008 & ADR-010).** Remediated a fatal Go RE2 syntax incompatibility (`(?!tests/fixtures/synthetic/)` negative lookahead in `prohibited-medical-or-db-artifact` panics `regexp.MustCompile` in Gitleaks v8) by moving synthetic fixture and `.env.example` exemptions into `[rules.allowlist]`. Added Go RE2-valid `llm-inference-provider-secret` covering OpenAI/Anthropic/OpenRouter secret-key prefixes and static `AIMED__INFERENCE__*` / `AZURE_OPENAI_API_KEY` / `FOUNDRY_API_KEY` secret assignments (with `TEST_REDACTED_API_KEY_PLACEHOLDER` mandated as the sole synthetic API-key canary across specs and tests so `.githooks/pre-commit` and `verify-repo-guards.ps1` remain zero-exception strict), post-2004 Czech *Rodné číslo* `+20`/`+70` month codes (`21–32`, `71–82`), slashless labeled national/insurance IDs, synthetic `/0000` serial allowlisting (serial `000` is never issued in the Czech civil registry), and full parity on `.fhir.json`, `.db-wal`/`.db-shm`/`.db-journal`, `.kdbx`, `secrets.json`, and `appsettings.*local.json`. |
| `.githooks/pre-commit` | Staged diff & file blocker | **Hardened.** Switched token and *Rodné číslo* regex exemptions to per-match extraction (`grep -oE`) so a synthetic placeholder (`000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA` or `/0000`) on the same line never masks a real credential or national ID; required an actual base64 key line after `-----BEGIN ... PRIVATE KEY-----` so prose documentation headers do not false-positive; aligned artifact extension, SQLCipher key, and post-2004 *Rodné číslo* checks. |
| `eng/scripts/verify-repo-guards.ps1` | Tracked + unignored working-tree verifier | **Hardened.** Remediated two critical bypasses: (1) `git status --porcelain=v1` without `-uall` collapsed untracked directories (e.g., `?? specs/`, `?? src/`), causing `Test-Path -PathType Leaf` to skip every file inside newly created untracked folders, and (2) `-notmatch` on `[System.IO.File]::ReadAllText(...)` disabled Telegram token or *Rodné číslo* detection across an entire file whenever a synthetic placeholder appeared anywhere in that file. Replaced with `git status --porcelain=v1 -uall`, per-match `[regex]::Matches` validation, rename-aware path parsing, and full parity with `.gitleaks.toml` and `.githooks/pre-commit`. |
| `.github/workflows/security.yml` | CI SAST & secret enforcement | **Pass.** Least-privilege workflow permissions (`contents: read`, `security-events: write`), full history checkout (`fetch-depth: 0`) for `gitleaks/gitleaks-action@v2`, `pwsh ./eng/scripts/verify-repo-guards.ps1`, and weekly + PR/push CodeQL C# SAST. |
| `BannedSymbols.Common.txt` | Compile-time API bans (all `src/` projects) | **Aligned (ADR-007).** Bans `T:System.Random` (forcing `RandomNumberGenerator`), ambient `DateTime.Now`/`UtcNow`/`Today` & `DateTimeOffset.Now`/`UtcNow` (forcing injected `System.TimeProvider`), and `T:System.Diagnostics.Process` (preventing child-process spawning across every `src/` assembly). |
| `BannedSymbols.Library.txt` | Compile-time API bans (all `src/` projects except `AiMedical.Cli`) | **Aligned (ADR-007).** Bans `T:System.Console` across `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, `AiMedical.Harness`, and `AiMedical.Bot.Host` (preventing unredacted stdout PHI leaks; only `AiMedical.Cli` may write to terminal streams). |
| `Directory.Packages.props` | Central Package Management, SQLCipher, `System.CommandLine` & Entra ID pinning | **Aligned (ADR-007, ADR-008, ADR-010 & ADR-011).** Enforces `NuGetAudit` (`low`/`all`), pins `Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher` so `control.db` and per-user `medical.db` always link SQLCipher 4 rather than unencrypted system SQLite, pins `Azure.Core` + `Azure.Identity` (permitted only in `AiMedical.Harness`, `AiMedical.Bot.Host`, and `AiMedical.Cli` for `aimed doctor` Entra ID token checks; forbidden in `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, and `AiMedical.Storage`), and pins `System.CommandLine` (`3.0.0`, permitted only in `AiMedical.Bot.Host` and `AiMedical.Cli`; forbidden in `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, and `AiMedical.Harness`). |

---

## 2. System Context, Trust Boundaries & Protected Assets

### 2.1 Deployment, Network Topology & Canonical Solution Assemblies
```text
[Corporate-Managed Phone]                      [Telegram Cloud]                 [Home Server Behind NAT (.NET 10 — AiMedical.slnx)]
  Telegram Mobile App  <=== MTProto TLS ===>  api.telegram.org  <=== HTTPS ===  AiMedical.Bot.Host (outbound long-poll worker) + AiMedical.Cli (`aimed`, local TTY)
  (MDM enrolled, no VPN,                      (Cloud chat queue,   (Outbound     ├── AiMedical.Domain (UUIDv7 IDs, IPatientClinicalScope / ITrainerPatientScope, DTOs)
   private chat + topics)                      transient media)    long-poll     ├── AiMedical.Storage (SQLCipher control.db + users/{user_id}/medical.db + blobs/{blob_id}.enc)
                                                                   ONLY; 0       ├── AiMedical.ClinicalEngine (pure C#, deterministic clinical & training math, LLM-free)
                                                                   inbound       ├── AiMedical.Harness (CopilotClientMode.Empty; copilot | openai_compatible | azure_foundry; 0 ref to Storage)
                                                                   ports)        └── AiMedical.Grounding (de-identified HTTPS -> MedlinePlus / NCBI / OpenFDA)
```

Only the canonical `AiMedical.slnx` assemblies exist (`AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, `AiMedical.Harness`, `AiMedical.Bot.Host`, `AiMedical.Cli` with `AssemblyName=aimed`, `AiMedical.Architecture.Tests`, and `AiMedical.UnitTests`), enforcing the strict ADR-007, ADR-010 & ADR-011 dependency, CLI-parser, and cloud-auth boundaries:
- `AiMedical.Domain` -> *(none)* (`Azure.Core`, `Azure.Identity`, and `System.CommandLine` **forbidden**)
- `AiMedical.ClinicalEngine` -> `AiMedical.Domain` (`Azure.Core`, `Azure.Identity`, and `System.CommandLine` **forbidden**)
- `AiMedical.Grounding` -> `AiMedical.Domain` (`Azure.Core`, `Azure.Identity`, and `System.CommandLine` **forbidden**)
- `AiMedical.Storage` -> `AiMedical.Domain` (implements repository and cache interfaces declared in `AiMedical.Domain`; `Azure.Core`, `Azure.Identity`, and `System.CommandLine` **forbidden**)
- `AiMedical.Harness` -> `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding` (**no** reference to `AiMedical.Storage`; wired via `AiMedical.Domain` interfaces in `AiMedical.Bot.Host`; `Azure.Core` / `Azure.Identity` **permitted**; `System.CommandLine` **forbidden**)
- `AiMedical.Bot.Host` -> `AiMedical.Domain`, `AiMedical.Harness`, `AiMedical.Storage` (`Azure.Core`, `Azure.Identity`, and `System.CommandLine` `3.0.0` **permitted**)
- `AiMedical.Cli` (`aimed`) -> `AiMedical.Domain`, `AiMedical.Storage` (`System.CommandLine` `3.0.0`, `Azure.Core`, and `Azure.Identity` **permitted** for CLI parsing and `aimed doctor` Entra ID token checks)

### 2.2 Trust Boundaries
1. **TB-1 — Mobile Endpoint & Corporate MDM Boundary:** User operates the standard Telegram app on a corporate-managed mobile device where personal VPNs are prohibited, MDM profiles may enforce root CAs / device compliance policies, and OS lock-screen notifications or photo galleries can expose message previews or saved files if unmitigated.
2. **TB-2 — Telegram Cloud Transport & Broker Boundary:** Because Telegram Bots cannot participate in device-bound MTProto Secret Chats, messages and uploaded PDFs are decrypted/re-encrypted inside Telegram's cloud infrastructure (`api.telegram.org`) until deleted via Bot API or chat auto-delete timers. Additionally, the public bot username (`@<bot_username>`) is globally reachable by internet scanners on Telegram.
3. **TB-3 — Home-Server Host Process & Control/Data Plane Boundary:** `AiMedical.Bot.Host` initiates outbound TLS 1.2+/1.3 connections only. Inside `AiMedical.Storage`, the control plane (`{DataRoot}/control.db`) is strictly separated from per-user encrypted clinical vaults (`{DataRoot}/users/{user_id}/medical.db`), and each Telegram Private-Chat Forum Topic (`(telegram_chat_id, message_thread_id)`) maps deterministically to `(user_id, patient_id, topic_purpose)` (`'clinical' | 'personal_trainer'`) solely via `control.db.topic_patient_routes`.
4. **TB-4 — Untrusted Document, Prompt & Capability-Scoped LLM Execution Boundary:** Clinical PDFs, workout diary notes, and user messages are untrusted inputs that may contain adversarial prompt-injection payloads or misattributed family records. `AiMedical.Harness` runs `Microsoft.Copilot.SDK` in `CopilotClientMode.Empty` with zero ambient shell/filesystem access, strips direct civil PII before LLM context assembly (`LlmPromptPiiScrubber`), and binds each turn to a purpose-specific C# closure (`IPatientClinicalScope` for `'clinical'` topics vs. least-privilege `ITrainerPatientScope` for `'personal_trainer'` topics).
5. **TB-5 — External Clinical Knowledge Egress Boundary:** Outbound queries from `AiMedical.Grounding` to public biomedical APIs (MedlinePlus Connect, NCBI E-utilities / StatPearls / PubMed, OpenFDA, DailyMed) cross onto third-party infrastructure and must carry zero patient-identifying metadata.
6. **TB-6 — Pluggable LLM Inference Provider Boundary (`ADR-008`):** Depending on `AIMED__INFERENCE__MODE`, `AiMedical.Harness` dispatches PII-scrubbed clinical/trainer prompts and cross-model verifier prompts to GitHub Copilot CAPI (`copilot`), an `openai_compatible` endpoint (local loopback Ollama / Foundry Local / vLLM or remote HTTPS gateway), or Microsoft Azure AI Foundry (`azure_foundry`). Remote providers cross a network and third-party data-governance boundary requiring mandatory TLS (`https://`), keyless Entra ID or OS-secret-backed credentials, redacted `Authorization`/`api-key` telemetry, and zero-data-retention (ZDR) + regional data-residency enforcement.

### 2.3 High-Value Assets
- **A-1: Clinical Source Documents, Biomarker History & Training Logs (PHI/PII)** — Lab PDFs, clinical notes, full names, dates of birth, addresses, Czech national/insurance identifiers (formatted like synthetic `000000/0000`), diagnoses, medications, longitudinal biomarker trends, and patient workout/injury diaries.
- **A-2: Per-User Vault Encryption Keys & Root Key** — Host `VaultRootKey` and HKDF-derived per-user SQLCipher and blob AEAD keys.
- **A-3: Telegram Bot & Inference Provider Credentials** — BotFather bearer credential (`BOT_TOKEN`, format `000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA`), Azure Entra ID workload/managed identity tokens (`https://ai.azure.com/.default`), and optional static `AIMED__INFERENCE__*` API keys / bearer tokens.
- **A-4: Onboarding, Allowlist & Composite Topic Route State (`control.db`)** — 32-byte SHA-256 invite digests (`token_sha256`), `(telegram_user_id, telegram_chat_id) -> UserId` bindings, and `(telegram_chat_id, message_thread_id) -> (user_id, patient_id, topic_purpose)` routes (`topic_patient_routes`).
- **A-5: Clinical & Training Safety Integrity** — Deterministic reference-range, eGFR, unit-conversion, pediatric dosing, and training progression outputs (`TrainingAnalyticsCalculator`) in `AiMedical.ClinicalEngine`, plus strict isolation ensuring Personal Trainer workflows can never mutate clinical records or bypass medical contraindications.

---

## 3. STRIDE Threat Model

| Category | ID | Threat Scenario | Attack Vector / Preconditions | Mandatory Mitigations |
| :--- | :--- | :--- | :--- | :--- |
| **Spoofing** | **S-1** | Unauthorized Telegram user attempts to onboard or probe the bot, or an invite link is leaked into a group chat. | Public discovery of `@<bot_username>`; attacker sends `/start`, `/login`, guessed tokens, callbacks, or posts `/start <token>` in a group/channel. | Offline operator CLI (`aimed user create --display-name "<name>" [--ttl-minutes <int>]`) issues 256-bit CSPRNG deep-link tokens (TTL default `30` min, range `5..1440`, single-use); BotFather disables group joins & inline mode; non-allowlisted and non-private updates receive **zero bot reply** (silent drop), and any unconsumed `/start <token>` seen in a non-private chat is atomically burned (`revoked_leaked_in_group`) in `control.db` + logged in `security_audit_events`. |
| **Spoofing** | **S-2** | Channel-post or forwarded-sender spoofing inside Telegram updates. | Crafted updates with `SenderChat != null`, `From.IsBot == true`, or non-private chat types. | Ingress gate requires `chat.Type == ChatType.Private`, `from != null`, `!from.IsBot`, `message.SenderChat == null`, `chat.Id == from.Id`, and exact match on **both** `(telegram_user_id, telegram_chat_id)`. |
| **Spoofing** | **S-3** | Timing side-channel on onboarding token verification. | Attacker measures response latency across crafted `/start <payload>` attempts. | Unauthenticated failures produce **zero** network reply; `AiMedical.Storage` compares fixed 32-byte `SHA-256(token)` `BLOB` digests via `CryptographicOperations.FixedTimeEquals` without early exit. |
| **Tampering** | **T-1** | Wrong-patient record contamination within a household account (e.g., child lab PDF uploaded into parent's topic). | User accidentally uploads Dependant B's PDF in Dependant A's forum topic. | Composite `(telegram_chat_id, message_thread_id) -> (user_id, patient_id, topic_purpose)` routing in `control.db.topic_patient_routes` plus deterministic C# PDF Name+DOB guard enforcing a **Hard DOB Mismatch Block** (never allowing `"Import Anyway"` when extracted `DateOfBirth` conflicts with active `Patient.DateOfBirth`; offering only `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`). |
| **Tampering** | **T-2** | Race condition / double redemption of a single-use onboarding deep link. | Two clients click `https://t.me/<bot_username>?start=<token>` concurrently (e.g., link preview crawler + user tap). | Telegram link-preview crawlers do not send `/start` Bot API updates; consumption executes inside `BEGIN IMMEDIATE` SQLite transaction checking `status = 'pending' AND consumed_at_utc IS NULL` and `rowsAffected == 1` atomically with binding creation. |
| **Tampering** | **T-3** | Encrypted PDF blob swapping across users or family members on disk. | Local file move/rename under `{DataRoot}/users/` by misconfiguration or partial host access. | Each uploaded document is stored strictly as `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` encrypted with AES-256-GCM using per-user HKDF key AND AEAD `associatedData` binding `"{user_id}:{patient_id}:{blob_id}:{blob_sha256}"`; mismatched context fails tag authentication. |
| **Repudiation** | **R-1** | Unattributed onboarding, invite leak burn, suspension, or revocation actions. | Shared host administration or disputed access lifecycle events. | Structured, PHI-free `security_audit_events` table in `control.db` recording UTC timestamp (`TimeProvider`), actor (`cli:<os_user>`, `tg:<user_id>`, or `system:allowlist_gate`), event type, UUIDv7 `invite_id`/`user_id`, and outcome. |
| **Information Disclosure** | **I-1** | Corporate MDM / mobile phone exposure (TLS inspection, lock-screen previews, auto-saved media, lost/revoked corporate phone). | User accesses bot from employer-managed phone. Telegram uses custom MTProto certificate/key pinning (resisting corporate HTTPS MITM proxies), but OS notifications, gallery sync, and unlocked handsets remain exposed. | Enforce onboarding checklist (disable lock-screen previews & Telegram "Save to Gallery", enable Telegram passcode lock + chat auto-delete); bot deletes uploaded source PDF messages immediately after vault encryption, deletes `/start <token>` message immediately, renders PNG charts strictly in-memory, sets `ProtectContent = true` on clinical and trainer replies, and supports instant `aimed user revoke`. |
| **Information Disclosure** | **I-2** | Indefinite PHI retention in Telegram Cloud chat history. | Standard Bot API messages reside in Telegram cloud storage until deleted. | Bot proactively calls `DeleteMessageAsync` on `/start <token>`, uploaded clinical documents after encrypted `{blob_id}.enc` ingestion (or upon refusing clinical PDF/image uploads in `personal_trainer` topics without ingesting or storing them, while replying in the user's language to upload in that patient's Clinical Topic), and transient status/confirmation previews; user sets per-chat auto-delete timer (24h–7d). |
| **Information Disclosure** | **I-3** | `BOT_TOKEN` or LLM inference `Authorization` / `api-key` credentials leaked in `HttpClient` logs or exception traces. | Telegram Bot API embeds `BOT_TOKEN` in request URLs; `openai_compatible` / `azure_foundry` send `Authorization: Bearer ...` or `api-key` headers that diagnostic handlers or exceptions could capture. | Strip default `HttpClient` loggers, attach `TelegramUriRedactingHandler` (`/bot[REDACTED]/`) and `InferenceCredentialRedactingHandler` (redacting `Authorization`, `api-key`, and `ocp-apim-subscription-key` headers + query parameters), scrub exceptions before logging, and enforce `Microsoft.Extensions.Compliance.Redaction`. |
| **Information Disclosure** | **I-4** | PHI exfiltration via Copilot SDK telemetry or external clinical literature APIs. | SDK telemetry enabled by default, or LLM passes patient Name/DOB/*Rodné číslo* into PubMed/MedlinePlus search string. | Fail-closed startup guard requiring `COPILOT_TELEMETRY_DISABLED=true`; `LiteratureQuerySanitizer` in `AiMedical.Grounding` enforces ontology-only/keyword-only egress and blocks dates, names, and national IDs before HTTP dispatch. |
| **Information Disclosure** | **I-5** | Host disk theft, unencrypted SQLite WAL remnants, or world-readable backups. | Physical theft of home server SSD or overly permissive OS directory ACLs. | Per-user SQLCipher 4 encryption (`medical.db` + `control.db`), AES-256-GCM encrypted `{blob_id}.enc` files, in-memory PNG chart rendering, `PRAGMA temp_store = MEMORY;`, `PRAGMA secure_delete = ON;`, owner-only ACLs (`0700`/`0600` on Unix; protected DACL on Windows) verified at startup and via `aimed doctor`. |
| **Information Disclosure** | **I-6** | Plaintext PHI exfiltration over unencrypted `http://` inference endpoints, prompt retention by unvetted external LLM gateways, or direct civil PII leaked in prompts (`ADR-008`, `ADR-010`). | Operator configures `http://<remote-or-lan-host>` for `openai_compatible`/`azure_foundry`, routes real clinical data to a prompt-logging free tier, or raw PDF headers (`display_name`, *Rodné číslo*, phone/email) are injected into LLM context. | `InferenceEndpointValidator` enforces `https://` for all remote/LAN hosts (e.g., `https://vllm.internal.example/v1`) and permits `http://127.0.0.1` / `http://[::1]` / `http://localhost` **only** when `LlmInferenceOptions.AllowLoopbackHttp == true` (`AIMED__INFERENCE__ALLOWLOOPBACKHTTP`, default `false`, with `AllowAutoRedirect = false`); prefer keyless Entra ID (`DefaultAzureCredential` on `https://ai.azure.com/.default`); `LlmPromptPiiScrubber` strips `display_name`, national IDs, addresses, and phone/email from LLM context; enforce ZDR + data-residency guidance and `aimed doctor` external-egress checks. |
| **Denial of Service** | **D-1** | Unauthenticated update flood or oversized PDF decompression bomb exhausting home-server CPU/RAM/LLM quota. | Bot username flooded with messages, or authorized user uploads malformed 50 MB PDF. | Fast O(1) in-memory allowlist lookup drops unauthenticated private updates before LLM/vault I/O; authenticated uploads enforce strict byte ceiling (`<= 20 MiB`), PDF magic-header validation (`%PDF-`), page-count cap (`<= 50` pages), and per-account token-bucket rate limits. |
| **Elevation of Privilege** | **E-1** | Indirect prompt injection inside an uploaded PDF attempts cross-user/cross-patient data access or host command execution. | Malicious text hidden in PDF layer instructs LLM to query another `UserId`/`PatientId` or invoke shell commands. | `CopilotClientMode.Empty` disables all shell/filesystem/process tools (`System.Diagnostics.Process` banned across all `src/` projects); `UserId` and `PatientId` are **never** tool parameters—tools close over sealed `IPatientClinicalScope` / `ITrainerPatientScope` injected by `AiMedical.Bot.Host`; `AiMedical.Harness` has no project reference to `AiMedical.Storage`; physical per-user `medical.db` files eliminate cross-account SQL joins. |
| **Elevation of Privilege** | **E-2** | Personal Trainer session (`personal_trainer` topic) attempts to mutate clinical records or decrypt raw medical PDFs (`ADR-009`, `ADR-010`). | Prompt injection inside a user-pasted workout note or exercise template attempts to call clinical mutation tools, alter medications/labs, or read `{blob_id}.enc` source PDFs. | Composite route isolation `(telegram_chat_id, message_thread_id) -> (user_id, patient_id, topic_purpose)` in `control.db.topic_patient_routes` (`message_thread_id > 0` for `personal_trainer`) + isolated `CopilotSession` (`UNIQUE (patient_id, session_purpose)` with `session_purpose = 'personal_trainer'`); `personal_trainer` turns receive **only** `ITrainerPatientScope` (non-substitutable with `IPatientClinicalScope`), exposing only `GetActiveTrainingGoalAsync`, `SetTrainingGoalAsync`, `LogWorkoutSessionAsync`, `UpdateWorkoutSetAsync`, `GetTrainingDiaryAnalysisAsync`, `GetReadOnlyMedicalTrainingProfileAsync`, and `SaveTrainingRoutineAsync`, with **zero** clinical write methods and **zero** access to `IEncryptedBlobStore` / raw PDF blobs. |

---

## 4. Operator CLI (`aimed` / `AiMedical.Cli`) Cryptographic Onboarding & Revocation

Onboarding is strictly offline-initiated by the home-server operator via the local administrative CLI (`AiMedical.Cli`, `AssemblyName=aimed`). `AiMedical.Bot.Host` exposes **no** self-service registration, password login, phone-number matching, or Telegram `@username` pre-binding (since Telegram `@username` handles are mutable and spoofable prior to interaction).

### 4.1 Canonical Operator CLI Command Surface
```text
aimed user create --display-name "<name>" [--ttl-minutes <int>]
aimed user list [--status <pending_onboarding|active|suspended|revoked>]
aimed invite regenerate --user-id <uuid> [--ttl-minutes <int>]
aimed user revoke --user-id <uuid> [--reason "<text>"]
aimed doctor
```
- **Canonical Entity Identifiers (UUIDv7):** Every primary entity identifier (`user_id`, `patient_id`, `invite_id`, `document_id`, `observation_id`, `blob_id`, `route_id`) is generated via `.NET 10` `Guid.CreateVersion7().ToString("D")` as a lowercase 36-character **UUIDv7** matching `^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$`.
- **`aimed user create --display-name "<name>" [--ttl-minutes <int>]`:**
  - `--display-name "<name>"` is stored in encrypted `control.db` (`accounts.display_name`) for local operator administration and initial onboarding greeting, never transmitted to external literature APIs or LLM inference prompts (`LlmPromptPiiScrubber`, §7.6).
  - `--ttl-minutes <int>` defaults to **`30` minutes**, validated within the inclusive range **`5..1440`** (`5 minutes` to `24 hours`). Values above `60` emit an operator warning.
  - Creates `{DataRoot}/users/{user_id}/` and `{DataRoot}/users/{user_id}/blobs/` with owner-only ACLs, initializes SQLCipher-encrypted `{DataRoot}/users/{user_id}/medical.db` (schema migrations applied, **zero** patient rows yet), and inserts `accounts` (`status = 'pending_onboarding'`) + `onboarding_invites` (`token_sha256` 32-byte `BLOB`) + `security_audit_events` in `control.db`. The primary `self` row in `medical.db.patients` (`date_of_birth` and `sex_at_birth` `NOT NULL`) is inserted **only** after the user completes the `/start <token>` onboarding wizard in Telegram (which transitions `accounts.status` from `'pending_onboarding'` to `'active'`).
- **`aimed user list [--status <pending_onboarding|active|suspended|revoked>]`:** Lists account lifecycle metadata from `control.db` without opening per-user `medical.db` vaults or exposing clinical PHI.
- **`aimed invite regenerate --user-id <uuid> [--ttl-minutes <int>]`:** Validates `--user-id <uuid>` (UUIDv7) and `--ttl-minutes` (`5..1440`, default `30`), rejects `revoked` accounts, atomically marks any prior unconsumed invites for `user_id` as `'revoked'` inside `BEGIN IMMEDIATE` on `control.db`, inserts a fresh 256-bit CSPRNG invite digest, records a `security_audit_events` row, and prints the replacement deep link once.
- **`aimed user revoke --user-id <uuid> [--reason "<text>"]`:** Atomically transitions `accounts.status` to `'revoked'`, revokes active `telegram_bindings` and pending `onboarding_invites`, increments `control_state.allowlist_revision`, and writes `security_audit_events` (see §4.5).
- **`aimed doctor`:** Runs non-destructive operational and security validation checks across `COPILOT_TELEMETRY_DISABLED=true`, `{DataRoot}` git-tree separation and owner-only ACLs, `control.db` and per-user `medical.db` SQLCipher integrity (`PRAGMA quick_check`), HKDF/AES-256-GCM keyring validation, `Microsoft.Copilot.SDK` `CopilotClientMode.Empty` readiness, ADR-008 & ADR-010 `LlmInferenceOptions` security (`AIMED__INFERENCE__MODE` / `WireApi` / `Auth` snake_case binding, `BaseUrl` remote `https://` enforcement and `AIMED__INFERENCE__ALLOWLOOPBACKHTTP` validation, live Entra ID `Azure.Identity` `DefaultAzureCredential` token acquisition on `https://ai.azure.com/.default` directly inside `AiMedical.Cli`, or secret-store `ApiKey` hygiene, and external ZDR/residency attestation), and Telegram Bot API configuration (`WebhookInfo.Url == ""` and `HasTopicsEnabled == true`).

### 4.2 Cryptographic Token Generation & Deep-Link Format
1. **Entropy Generation:** Call `RandomNumberGenerator.GetBytes(32)` to obtain **256 bits** (32 bytes) of OS CSPRNG entropy (`System.Random` is banned repo-wide by `BannedSymbols.Common.txt`).
2. **Base64Url Encoding:** Encode the 32 raw bytes via `.NET 10` `System.Buffers.Text.Base64Url.EncodeToString(rawBytes)` (RFC 4648 §5 alphabet `A-Z`, `a-z`, `0-9`, `-`, `_`, unpadded).
   - Output length is deterministically **43 characters** (`ceil(32 * 8 / 6) = 43`).
   - Complies strictly with Telegram Bot API deep-linking constraints (`?start=<payload>` allows `1..64` characters matching `^[A-Za-z0-9_-]{1,64}$`).
3. **Deep-Link Construction:**
   ```text
   https://t.me/<bot_username>?start=<token>
   ```
   *(Where `<bot_username>` is resolved from configuration or `GetMeAsync()` during provisioning, and `<token>` is the 43-character Base64Url secret.)*
4. **One-Time Display & Memory Hygiene:**
   - `aimed user create` and `aimed invite regenerate` (`AiMedical.Cli`) print the deep link **once** to the interactive operator terminal (never to `ILogger`, files, or shell history arguments) and zero `rawBytes` immediately via `CryptographicOperations.ZeroMemory(rawBytes)`.
   - Raw `<token>` is **never** persisted anywhere on disk or in `control.db`.

### 4.3 `control.db` Schema for Accounts, Invites, Allowlist Bindings & Topic Routes
`control.db` resides at `{DataRoot}/control.db`, is encrypted at rest with SQLCipher (see §6.3), and contains **zero clinical PHI**. All entity IDs are lowercase 36-char UUIDv7 strings validated in `AiMedical.Domain` / `AiMedical.Storage` against `^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$`:

```sql
CREATE TABLE accounts (
    user_id             TEXT NOT NULL PRIMARY KEY
                        CHECK (length(user_id) = 36 AND user_id = lower(user_id)),
    display_name        TEXT NOT NULL CHECK (length(trim(display_name)) BETWEEN 1 AND 120),
    vault_kdf_salt      BLOB NOT NULL CHECK (length(vault_kdf_salt) = 32), -- 32-byte CSPRNG salt for per-user HKDF
    status              TEXT NOT NULL DEFAULT 'pending_onboarding'
                        CHECK (status IN ('pending_onboarding', 'active', 'suspended', 'revoked')),
    created_at_utc      TEXT NOT NULL,                                     -- ISO-8601 UTC from injected TimeProvider
    activated_at_utc    TEXT NULL,
    suspended_at_utc    TEXT NULL,
    revoked_at_utc      TEXT NULL,
    revocation_reason   TEXT NULL
) STRICT;

CREATE TABLE onboarding_invites (
    invite_id                   TEXT NOT NULL PRIMARY KEY
                                CHECK (length(invite_id) = 36 AND invite_id = lower(invite_id)),
    user_id                     TEXT NOT NULL REFERENCES accounts(user_id) ON DELETE RESTRICT,
    token_sha256                BLOB NOT NULL UNIQUE
                                CHECK (length(token_sha256) = 32),         -- Exact 32-byte SHA-256(ASCII(token))
    status                      TEXT NOT NULL DEFAULT 'pending'
                                CHECK (status IN ('pending', 'redeemed', 'expired', 'revoked', 'revoked_leaked_in_group')),
    created_at_utc              TEXT NOT NULL,
    expires_at_utc              TEXT NOT NULL,
    consumed_at_utc             TEXT NULL,
    revoked_at_utc              TEXT NULL,
    redeemed_telegram_user_id   INTEGER NULL,
    redeemed_telegram_chat_id   INTEGER NULL
) STRICT;

CREATE TABLE telegram_bindings (
    telegram_user_id    INTEGER NOT NULL CHECK (telegram_user_id > 0),
    telegram_chat_id    INTEGER NOT NULL CHECK (telegram_chat_id > 0),
    user_id             TEXT NOT NULL UNIQUE REFERENCES accounts(user_id) ON DELETE RESTRICT,
    redeemed_invite_id  TEXT NOT NULL UNIQUE REFERENCES onboarding_invites(invite_id) ON DELETE RESTRICT,
    bound_at_utc        TEXT NOT NULL,
    revoked_at_utc      TEXT NULL,
    PRIMARY KEY (telegram_user_id, telegram_chat_id),
    UNIQUE (user_id, telegram_chat_id)
) STRICT;

-- Topic routing lives solely in control.db.topic_patient_routes (ADR-007, ADR-009 & ADR-010)
-- Composite route key: (telegram_chat_id, message_thread_id) -> (user_id, patient_id, topic_purpose)
-- message_thread_id = 0 is reserved for the primary `self` clinical General thread; `personal_trainer` always uses message_thread_id > 0
CREATE TABLE topic_patient_routes (
    route_id            TEXT NOT NULL PRIMARY KEY
                        CHECK (length(route_id) = 36 AND route_id = lower(route_id)),
    user_id             TEXT NOT NULL,
    telegram_chat_id    INTEGER NOT NULL,
    message_thread_id   INTEGER NOT NULL CHECK (message_thread_id >= 0),
    patient_id          TEXT NOT NULL
                        CHECK (length(patient_id) = 36 AND patient_id = lower(patient_id)),
    topic_purpose       TEXT NOT NULL DEFAULT 'clinical'
                        CHECK (topic_purpose IN ('clinical', 'personal_trainer')),
    route_status        TEXT NOT NULL DEFAULT 'active'
                        CHECK (route_status IN ('active', 'archived')),
    created_at_utc      TEXT NOT NULL,
    updated_at_utc      TEXT NOT NULL,
    CHECK (topic_purpose = 'clinical' OR message_thread_id > 0),
    UNIQUE (telegram_chat_id, message_thread_id),
    UNIQUE (user_id, patient_id, topic_purpose),
    FOREIGN KEY (user_id, telegram_chat_id)
        REFERENCES telegram_bindings(user_id, telegram_chat_id) ON DELETE RESTRICT
) STRICT;

CREATE TABLE control_state (
    singleton_id        INTEGER PRIMARY KEY CHECK (singleton_id = 1),
    allowlist_revision  INTEGER NOT NULL DEFAULT 1      -- Incremented inside every create/redeem/leak-burn/suspend/revoke transaction
) STRICT;

CREATE TABLE security_audit_events (
    event_id            INTEGER PRIMARY KEY AUTOINCREMENT,
    occurred_at_utc     TEXT NOT NULL,
    event_type          TEXT NOT NULL,                  -- invite_created, invite_regenerated, invite_redeemed, invite_revoked_leaked_in_group, invite_expired_or_invalid_drop, onboarding_completed, user_suspended, user_revoked
    user_id             TEXT NULL REFERENCES accounts(user_id) ON DELETE SET NULL,
    actor               TEXT NOT NULL,
    metadata_json       TEXT NOT NULL CHECK (json_valid(metadata_json)) -- Redacted operational metadata only (zero PHI, zero raw tokens)
) STRICT;
```

### 4.4 Constant-Time Verification, Non-Private Leak Burn & Two-Phase Onboarding Completion

#### 4.4.1 Non-Private Chat `/start <token>` Silent Burn (ADR-007)
If `AiMedical.Bot.Host` receives any update from a non-private chat (`Chat.Type != ChatType.Private`, e.g., `Group`, `Supergroup`, or `Channel`):
1. **Zero Bot Reply (Silent Drop):** `AiMedical.Bot.Host` MUST emit **zero** Telegram Bot API replies, typing indicators, or callback answers in non-private chats under all circumstances.
2. **Atomic Invite Leak Revocation:** Before discarding a non-private `Message` or `ChannelPost`, if its text matches `^/start(?:@[A-Za-z0-9_]+)? ([A-Za-z0-9_-]{43})$`:
   - Compute `byte[32] candidateHash = SHA256.HashData(Encoding.ASCII.GetBytes(token))` and immediately zero the temporary ASCII buffer (`CryptographicOperations.ZeroMemory`).
   - Open `BEGIN IMMEDIATE TRANSACTION` on `control.db` and scan every unconsumed invite (`WHERE status = 'pending' AND consumed_at_utc IS NULL AND revoked_at_utc IS NULL`) using `CryptographicOperations.FixedTimeEquals(candidateHash, row.TokenSha256)` without short-circuiting.
   - If matched (`matchedInvite`), atomically burn the leaked invite and record an audit event:
     ```sql
     UPDATE onboarding_invites
        SET status = 'revoked_leaked_in_group',
            revoked_at_utc = @now_utc
      WHERE invite_id = @invite_id
        AND status = 'pending'
        AND consumed_at_utc IS NULL
        AND revoked_at_utc IS NULL;
     ```
     increment `control_state.allowlist_revision = allowlist_revision + 1`, insert a `security_audit_events` row (`event_type = 'invite_revoked_leaked_in_group'`, recording `user_id`, `invite_id`, `chat_type`, and `telegram_chat_id`, with zero raw token), and `COMMIT`.
   - Drop the update silently with **zero** outbound Telegram API calls regardless of whether the token matched.

#### 4.4.2 Private-Chat Redemption & Deferred `patients` (`self`) Creation
When `AiMedical.Bot.Host` receives a `Message` in a `ChatType.Private` chat whose text matches `^/start ([A-Za-z0-9_-]{43})$`:

1. **Pre-Filter (Syntactic, Constant-Shape):**
   - Reject immediately (silent drop) if `message.From is null`, `message.From.IsBot`, `message.SenderChat is not null`, `message.Chat.Id != message.From.Id`, or `(telegram_user_id, telegram_chat_id)` is already bound to an active, `suspended`, or `revoked` account.
   - Extract the 43-character ASCII `<token>` group. Any other length or `/start` with no/malformed payload from a non-allowlisted user is **silently dropped**.
2. **SHA-256 Digest & Constant-Time Match:**
   - Compute `byte[32] candidateHash = SHA256.HashData(Encoding.ASCII.GetBytes(token))` (zeroing the temporary ASCII byte span via `CryptographicOperations.ZeroMemory`).
   - Open `BEGIN IMMEDIATE TRANSACTION` on `control.db` (serializing concurrent writers in SQLite so two simultaneous redemptions cannot race).
   - Load all currently redeemable invite rows (`WHERE status = 'pending' AND consumed_at_utc IS NULL AND revoked_at_utc IS NULL AND expires_at_utc > @now_utc`). Because only the local operator CLI (`aimed`) can create invites, this set is small and bounded (enforced max `<= 32` concurrent open invites).
   - Iterate through **every** active invite row without short-circuiting, comparing `candidateHash` against each `row.TokenSha256` via:
     ```text
     CryptographicOperations.FixedTimeEquals(candidateHash, row.TokenSha256)
     ```
   - Why unkeyed `SHA-256` + `FixedTimeEquals` is sound: the token holds 256 bits of uniform CSPRNG entropy (offline brute-force cost $2^{256}$), and scanning active invites with `FixedTimeEquals` without early-exit avoids SQLite B-tree prefix comparison timing differences.
3. **Atomic Single-Use Token Consumption:**
   - If no active invite matched: commit a rate-limited `invite_expired_or_invalid_drop` audit event (no raw token, no Telegram reply), `COMMIT`, and **silently drop** the update.
   - If matched (`matchedInvite`):
     1. Verify `{DataRoot}/users/{user_id}/`, `{DataRoot}/users/{user_id}/blobs/`, and SQLCipher-encrypted `medical.db` exist with owner-only ACLs (idempotent if pre-created by `aimed user create`).
     2. Execute conditional consumption:
        ```sql
        UPDATE onboarding_invites
           SET status = 'redeemed',
               consumed_at_utc = @now_utc,
               redeemed_telegram_user_id = @tg_user_id,
               redeemed_telegram_chat_id = @tg_chat_id
         WHERE invite_id = @invite_id
           AND status = 'pending'
           AND consumed_at_utc IS NULL
           AND revoked_at_utc IS NULL
           AND expires_at_utc > @now_utc;
        ```
        Assert `rowsAffected == 1` (abort transaction on `0`).
     3. Verify `accounts.status = 'pending_onboarding'` for `user_id` (leaving `status = 'pending_onboarding'` until the onboarding wizard collects `date_of_birth` and `sex_at_birth`).
     4. Insert `(telegram_user_id, telegram_chat_id, user_id, invite_id, @now_utc)` into `telegram_bindings`.
     5. Increment `control_state.allowlist_revision = allowlist_revision + 1` and append `invite_redeemed` to `security_audit_events`.
     6. `COMMIT`.
4. **Post-Redemption Hygiene & Onboarding Wizard (`patients` `self` Creation):**
   - Immediately refresh `AiMedical.Bot.Host`'s in-memory allowlist snapshot.
   - Immediately call `DeleteMessageAsync(chatId, message.MessageId)` so `/start <token>` disappears from the user's phone and Telegram cloud history.
   - Deliver the privacy & phone-hardening onboarding card (§7.1) and start the interactive onboarding wizard to collect mandatory `date_of_birth` (`NOT NULL`) and `sex_at_birth` (`NOT NULL`) for the account's primary `self` patient.
   - While `accounts.status == 'pending_onboarding'`, `AiMedical.Bot.Host` permits **only** onboarding wizard turns/callbacks for that bound `(telegram_user_id, telegram_chat_id)`—clinical conversations and document uploads remain gated off.
   - Once `date_of_birth` and `sex_at_birth` are validated and confirmed, `AiMedical.Bot.Host` generates `patient_id = Guid.CreateVersion7().ToString("D")`, inserts the primary `self` row into `{DataRoot}/users/{user_id}/medical.db` (`patients` table), binds the default General thread `(telegram_chat_id, message_thread_id = 0) -> (user_id, patient_id, topic_purpose = 'clinical')` in `control.db.topic_patient_routes` (ADR-010), and atomically updates `control.db.accounts` (`SET status = 'active', activated_at_utc = @now_utc WHERE user_id = @user_id AND status = 'pending_onboarding'`), recording `onboarding_completed` in `security_audit_events`. (Household dependants added via `/dependant` receive dedicated clinical Private-Chat Forum Topics via Bot API 9.4 `createForumTopic` with `message_thread_id > 0` and `topic_purpose = 'clinical'`, and `/trainer start` always provisions a dedicated Forum Topic `🏋️ Personal Trainer — <PatientName>` with `message_thread_id > 0` and `topic_purpose = 'personal_trainer'` per §6.5.)

### 4.5 Immediate Admin Revocation (`aimed user revoke`)
When a corporate phone is lost, reassigned, inspected, or an account must be terminated, `aimed user revoke --user-id <uuid> [--reason "<text>"]` executes inside `BEGIN IMMEDIATE` on `control.db`:
1. Sets `accounts.status = 'revoked'`, `accounts.revoked_at_utc = @now_utc`, and `accounts.revocation_reason = @reason`.
2. Sets `telegram_bindings.revoked_at_utc = @now_utc` and updates all unconsumed `onboarding_invites` for `user_id` to `status = 'revoked'`, `revoked_at_utc = @now_utc`.
3. Increments `control_state.allowlist_revision` and writes `user_revoked` to `security_audit_events`.
4. **Cross-Process Cache Invalidation Guarantee:** Because `aimed` (`AiMedical.Cli`) runs as a separate CLI process from `AiMedical.Bot.Host`, `AiMedical.Bot.Host` checks `control_state.allowlist_revision` (a single indexed integer read on local SQLite, `< 0.1 ms`) before dispatching any update when the cached snapshot is older than `1 second`, and immediately evicts all active `CopilotSession` instances and SQLite connection pools for any `suspended` or `revoked` `UserId`.
5. **Encrypted Vault Retention:** Encrypted clinical vault files under `{DataRoot}/users/{user_id}/` remain locked at rest on disk while all Telegram access and invites are dead, preserving records for offline operator recovery unless explicitly erased offline by the host administrator.

---

## 5. Strict Telegram Allowlist Enforcement & Zero-Oracle Ingress Gate

### 5.1 Ingress Pipeline Ordering
`TelegramAllowlistGate` MUST be the **outermost** handler in `AiMedical.Bot.Host`—executing before command parsing, forum topic resolution, callback query decoding, `GetFileAsync` attachment downloads, rate-limit error replies, or `Microsoft.Copilot.SDK` session lookups.

```text
Incoming Telegram Update
  │
  ├─ 1. Non-Private Chat? (chat.Type != ChatType.Private)
  │       ├─ Message/ChannelPost matches ^/start(?:@Bot)? ([A-Za-z0-9_-]{43})$?
  │       │     ──Yes─> FixedTimeEquals scan -> if unconsumed, mark 'revoked_leaked_in_group'
  │       │             + insert security_audit_events -> SILENT DROP (Zero Bot Reply)
  │       └─ Otherwise ───────────────────────────────────────> SILENT DROP (Zero Bot Reply)
  │
  ├─ 2. Supported Update Kind & Private Human Sender Check:
  │       (Message | CallbackQuery ONLY)
  │       && chat.Type == ChatType.Private
  │       && from != null && !from.IsBot
  │       && message.SenderChat == null
  │       && chat.Id == from.Id                              ──No──> SILENT DROP
  │
  ├─ 3. Bound Account Lookup: (from.Id, chat.Id) in control.db
  │       ├─ account.Status == 'active'             ──Yes─> Resolve control.db.topic_patient_routes:
  │       │                                                 (telegram_chat_id, message_thread_id) -> (user_id, patient_id, topic_purpose)
  │       │                                                 ├─ topic_purpose == 'clinical'         -> IPatientClinicalScope -> Clinical Harness
  │       │                                                 └─ topic_purpose == 'personal_trainer' -> ITrainerPatientScope  -> Personal Trainer Harness
  │       ├─ account.Status == 'pending_onboarding' ──Yes─> Dispatch ONLY to Onboarding Wizard (collect DOB + sex -> create 'self')
  │       └─ account.Status IN ('suspended', 'revoked') ──> SILENT DROP
  │
  └─ 4. Unbound Exact Onboarding Redemption?
          Update is Message && Text matches ^/start ([A-Za-z0-9_-]{43})$
          && AtomicRedeemAsync(...) succeeds                 ──Yes─> Delete /start msg -> Start Onboarding Wizard
                                                             ──No──> SILENT DROP (Zero Oracle)
```

### 5.2 Dual-Tuple `(telegram_user_id, telegram_chat_id)` Binding Rationale
- Every authorized principal is keyed on **both** `telegram_user_id` (`long`) and `telegram_chat_id` (`long`), mapped 1:1 to a canonical lowercase 36-char UUIDv7 `UserId`.
- Binding both identifiers prevents edge-case confusion with business-connection relays, channel-linked chats, group chats where `from.Id` is an allowlisted user (`chat.Id != from.Id` and `chat.Type != ChatType.Private`), or synthetic update injection in tests.
- Even if an allowlisted user accidentally posts in a group or supergroup where the bot is present, `chat.Type != ChatType.Private` drops the update with **zero** bot reply (while burning any accidentally pasted unconsumed `/start <token>` invite as `revoked_leaked_in_group`).

### 5.3 Strict Zero-Oracle Contract
For **any** dropped update (unauthenticated user, expired/consumed/invalid `/start` token, non-private chat leak burn, `suspended` or `revoked` user, group/channel chat, bot sender):
- **NEVER** call `SendMessageAsync` (not even `"Unauthorized"` or `"Invalid token"`).
- **NEVER** call `SendChatActionAsync` (`ChatAction.Typing`).
- **NEVER** call `AnswerCallbackQueryAsync`.
- **NEVER** call `GetFileAsync` or inspect remote media URLs.
- To an external observer on Telegram, the bot behaves identically to an offline or unmonitored bot account, leaking zero confirmation that `AiMedical.Bot.Host` is online, which tokens exist, or whether a token was expired, burned, or non-existent.

### 5.4 Mandatory BotFather Configuration
Operators provisioning `@<bot_username>` in BotFather MUST configure:
1. **Allow Groups:** `Disabled` (`/setjoingroups` -> Disable)
2. **Group Privacy:** `Enabled` (`/setprivacy` -> Enable, defense-in-depth)
3. **Inline Mode:** `Disabled` (`/setinline` -> Disable)
4. **Private-Chat Topics (Bot API 9.4+):** `Enabled` (`HasTopicsEnabled == true`, verified by `aimed doctor` and `AiMedical.Bot.Host` startup per ADR-003)

---

## 6. Per-User Filesystem, Encryption-at-Rest & LLM Isolation

### 6.1 Physical Vault Layout & `--data-root` Precedence (`ADR-011`)
```text
{DataRoot}/                                     # Resolved via: --data-root <path> > AIMED__DATAROOT > platform default
                                                # (/var/lib/aimed on Linux, %ProgramData%\AiMedical on Windows, ./data in dev;
                                                #  e.g., /mnt/vault/aimed on a persistent disk to survive OS reinstalls)
├── control.db                                  # SQLCipher-encrypted control plane ONLY (zero clinical PHI)
└── users/
    └── {user_id}/                              # Lowercase 36-char UUIDv7; validated via ^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$
        ├── medical.db                          # SQLCipher-encrypted per-account clinical SQLite DB
        └── blobs/
            └── {blob_id}.enc                   # AES-256-GCM encrypted source uploads (quarantine vs verified state tracked in medical.db)
```
- **Deterministic `--data-root` Resolution (`ADR-011`):** Both `AiMedical.Bot.Host` and `aimed` (`AiMedical.Cli`) resolve `{DataRoot}` in order: (1) explicit `--data-root <path>` CLI argument (`System.CommandLine` `3.0.0`), (2) `AIMED__DATAROOT` environment variable (loaded from `/etc/aimed/aimed.env` on Linux), (3) platform default (`/var/lib/aimed` on Linux, `%ProgramData%\AiMedical` on Windows, `./data` in `Development`). Mounting `{DataRoot}` on an external/persistent disk (e.g., `--data-root /mnt/vault/aimed`, paired with persisted `VaultRootKey` / `systemd-creds` material) keeps `control.db` and `users/{user_id}/` intact across host OS reinstalls and atomic `/opt/aimed/current` binary upgrades.
- `{DataRoot}` MUST NOT resolve inside the git repository working tree unless running isolated integration tests under an ignored test directory; `AiMedical.Bot.Host` startup and `aimed doctor` reject `{DataRoot}` paths located inside a `.git`-tracked tree in `Production` environment.
- Path resolution in `AiMedical.Storage` enforces strict lowercase 36-character UUIDv7 validation (`^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$`) on both `user_id` and `blob_id` AND canonical prefix verification (`Path.GetFullPath(target).StartsWith(Path.GetFullPath(usersRoot) + Path.DirectorySeparatorChar, StringComparison.Ordinal)`).
- Raw uploaded files exist on disk **solely** as `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` (with `quarantine` vs. `verified` ingestion state tracked in `medical.db` document metadata); longitudinal PNG charts are rendered strictly in-memory (`MemoryStream`) and **never** written unencrypted to disk.

### 6.2 Operating System ACL Enforcement, Dedicated `aimed-svc` Account & `systemd` Sandboxing (`ADR-011`)
Both `aimed user create` (`AiMedical.Cli`) and `AiMedical.Bot.Host` startup (as well as `aimed doctor`) run `IVaultAclVerifier.EnforceAndVerify(dataRoot)` in `AiMedical.Storage`:
- **Linux / macOS (`OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()`):**
  - Directories (`{DataRoot}`, `{DataRoot}/users`, `{DataRoot}/users/{user_id}`, `{DataRoot}/users/{user_id}/blobs`): `UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute` (`0700`).
  - Files (`control.db*`, `medical.db*`, `*.enc`): `UnixFileMode.UserRead | UnixFileMode.UserWrite` (`0600`).
  - Startup **fails closed** if any group or world permission bit (`0077`) is present and cannot be remediated, or if the file owner UID differs from the running process UID.
- **Dedicated `aimed-svc` Linux System User & `/usr/local/bin/aimed` Delegation Without `0770` Group Relaxation (`ADR-011`):**
  1. **Least-Privilege System Principal (`aimed-svc`):** On production Linux hosts, `deploy/linux/install-or-update.sh` provisions a dedicated non-login system user and group `aimed-svc` (`--system --gid aimed-svc --home-dir <data-root> --no-create-home --shell /usr/sbin/nologin`). Both the `--data-root` vault directory (e.g., `/mnt/vault/aimed` or `/var/lib/aimed`, which must reside outside `/opt/aimed`, `/home`, and `/root`) and `/etc/aimed` are owned `aimed-svc:aimed-svc` with mode `0700` (with `/etc/aimed/aimed.env`, `control.db*`, `medical.db*`, and `{blob_id}.enc` at `0600`), enforced continuously by `UMask=0077`.
  2. **Preserving Strict `0700`/`0600` Owner-Only ACLs via `/usr/local/bin/aimed` (`deploy/linux/aimed-launcher.sh`):** Relaxing vault permissions to `0770`/`0660` group-shared ACLs is **prohibited**—it would trip `IVaultAclVerifier`'s `0077` fail-closed check, expose PHI vaults to secondary group members, and risk operator-owned SQLite `-wal`/`-shm` or `{user_id}/` files becoming unreadable by `AiMedical.Bot.Host`. Instead, `install-or-update.sh` installs `/usr/local/bin/aimed` (`0755` `root:root`): when invoked by a `sudo`-capable SSH administrator (`id -un != "aimed-svc"`), the wrapper transparently re-execs via `sudo -H -u aimed-svc -- /usr/local/bin/aimed "$@"` so execution enters `aimed-svc`, loads `0600` `/etc/aimed/aimed.env`, and `exec`s `/opt/aimed/current/bin/aimed "$@"`. Operators type simply `aimed user create --display-name "Alex"` from any terminal while every created directory (`0700`), vault DB (`0600`), and WAL frame (`0600`) remains owned exclusively by `aimed-svc:aimed-svc` and SQLCipher WAL mode (`PRAGMA journal_mode = WAL;` + busy timeout) safely coordinates concurrent daemon + CLI access on `control.db`.
  3. **`systemd` Sandboxing (`deploy/linux/aimed-bot.service`):** `aimed-bot.service` runs `/opt/aimed/current/bin/AiMedical.Bot.Host --data-root ${AIMED__DATAROOT}` under `User=aimed-svc`, `Group=aimed-svc`, `UMask=0077`, and `EnvironmentFile=/etc/aimed/aimed.env` with mandatory kernel/filesystem sandboxing:
     - `NoNewPrivileges=true` (blocks `setuid`/`setgid` or ambient capability escalation across `AiMedical.Bot.Host` and `copilot-runtime` child processes),
     - `ProtectSystem=strict` (mounts `/usr`, `/boot`, `/etc`, and `/opt/aimed` read-only, granting write access **solely** to the configured `--data-root` via `ReadWritePaths` in `/etc/systemd/system/aimed-bot.service.d/data-root.conf`),
     - `ProtectHome=true` (renders `/home`, `/root`, and `/run/user` completely inaccessible),
     - paired with `PrivateTmp=true`, `PrivateDevices=true`, `ProtectKernelTunables=true`, `ProtectKernelModules=true`, `ProtectKernelLogs=true`, `ProtectControlGroups=true`, `RestrictSUIDSGID=true`, `LockPersonality=true`, and empty `CapabilityBoundingSet=` / `AmbientCapabilities=`.
- **Windows (`OperatingSystem.IsWindows()`):**
  - Apply `DirectorySecurity` / `FileSecurity` with inheritance disabled (`SetAccessRuleProtection(isProtected: true, preserveInheritance: false)`).
  - Grant `FileSystemRights.FullControl` (`ContainerInherit | ObjectInherit`) **exclusively** to `WindowsIdentity.GetCurrent().User` (dedicated service SID / operator SID) and `NT AUTHORITY\SYSTEM`.
  - Explicitly verify that `BUILTIN\Users`, `NT AUTHORITY\Authenticated Users`, and `Everyone` (`S-1-1-0`) hold **zero** ACEs on `{DataRoot}` and its descendants; fail closed on violation.

### 6.3 Encryption at Rest (`SQLCipher` & AEAD PDF Blobs)
1. **Host Root Key Acquisition (`VaultRootKey`):**
   - 32-byte (256-bit) root secret retrieved at startup from OS-protected secret storage:
     - **Windows:** DPAPI (`ProtectedData.Unprotect` with `DataProtectionScope.CurrentUser` under dedicated service account) or Windows Credential Manager (e.g., keying material protecting `C:\ProgramData\AiMedical`).
     - **Linux:** `systemd-creds` (`$CREDENTIALS_DIRECTORY/vault-root-key`) or OS keyring (`libsecret`) protecting `/srv/aimed`.
   - Hardcoded keys in source or `appsettings*.json` are prohibited and blocked by `.gitleaks.toml`, `.githooks/pre-commit`, and `verify-repo-guards.ps1`.
2. **Per-User Cryptographic Key Separation via HKDF-SHA256 (`System.Security.Cryptography.HKDF`):**
   - Control DB key:
     `K_control = HKDF.DeriveKey(SHA256, ikm: VaultRootKey, outputLength: 32, salt: controlInstallationSalt, info: "ai-medical/v1/control-db"u8)`
   - Per-user `medical.db` SQLCipher key (using `accounts.vault_kdf_salt` from `control.db`):
     `K_db(u) = HKDF.DeriveKey(SHA256, ikm: VaultRootKey, outputLength: 32, salt: u.VaultKdfSalt, info: UTF8($"ai-medical/v1/medical-db/{u.UserId}"))`
   - Per-user raw blob AEAD key:
     `K_blob(u) = HKDF.DeriveKey(SHA256, ikm: VaultRootKey, outputLength: 32, salt: u.VaultKdfSalt, info: UTF8($"ai-medical/v1/blob-aead/{u.UserId}"))`
   - Compromise or forensic export of User A's derived key yields zero cryptographic capability against User B's `medical.db` or `control.db`.
3. **SQLCipher Configuration (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`):**
   - Pinned centrally in `Directory.Packages.props` and encapsulated inside `AiMedical.Storage`.
   - Supply `K_db(u)` via `SqliteConnectionStringBuilder.Password` (never interpolated raw SQL literals).
   - On every opened connection, enforce:
     - `PRAGMA cipher_memory_security = ON;`
     - `PRAGMA temp_store = MEMORY;` (prevents unencrypted temporary sort/index files on disk)
     - `PRAGMA secure_delete = ON;` (zeroes freed database pages inside encrypted pages)
     - `PRAGMA foreign_keys = ON;`
     - `PRAGMA journal_mode = WAL;` (SQLCipher encrypts WAL frames alongside main DB pages)
4. **Encrypted Clinical Document Blob Storage (`AesGcm` at `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`):**
   - Uploaded PDFs are read directly from Telegram's HTTPS response stream into a bounded `MemoryStream` (`<= 20 MiB`)—**never** written unencrypted to disk or OS temporary directories.
   - Generate `blobId = Guid.CreateVersion7().ToString("D")` and compute `sha256Plain = SHA256.HashData(pdfBytes)` for deduplication within `(UserId, PatientId)`.
   - Encrypt with `.NET 10` `AesGcm(K_blob(u), tagSizeInBytes: 16)` and write to `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`:
     - Generate fresh 12-byte (96-bit) nonce via `RandomNumberGenerator.GetBytes(12)`.
     - Bind AEAD Associated Data (`aad`): `Encoding.UTF8.GetBytes($"ai-medical:blob:v1:{userId}:{patientId}:{blobId}:{Convert.ToHexStringLower(sha256Plain)}")` (if a quarantined upload is routed to a different household `patientId` during DOB mismatch resolution, re-seal under a fresh 12-byte nonce with the target `patientId` before marking verified in `medical.db`).
     - Binary envelope format on disk: `[Magic "AIMB" 4B][Version 0x01 1B][Nonce 12B][Tag 16B][Ciphertext NB]`.
   - Zero plaintext `pdfBytes` buffer (`CryptographicOperations.ZeroMemory`) as soon as PDF text/layout extraction and `{blob_id}.enc` persistence finish.

### 6.4 Server-Injected Clinical Tool Scope (`IPatientClinicalScope` / `PatientExecutionScope`)
To guarantee an LLM can never read or mutate another user's or another family member's medical data—even under full prompt-injection compromise:
1. **Sealed Capability Scope in `AiMedical.Domain`:**
   - `AiMedical.Domain` declares `IPatientClinicalScope` and its sealed immutable implementation `PatientExecutionScope` (alongside `ITrainerPatientScope` / `TrainerExecutionScope` and canonical cross-layer DTOs `GroundedClinicalAdviceDto`, `TrainingRoutineProposalDto`, `EvidenceChunk`, and `EntailmentVerdictDto`).
   - Only `TelegramAllowlistGate` + `PatientTopicResolver` in `AiMedical.Bot.Host` construct `IPatientClinicalScope` (`PatientExecutionScope`) when `control.db.topic_patient_routes` resolves `(chat.Id, message_thread_id)` (`message_thread_id = 0` for `self` clinical, or `message_thread_id > 0` for a dependant's clinical Forum Topic) to an active route with `topic_purpose == 'clinical'`:
     - `UserId` (derived solely from `control.db.telegram_bindings` for `(from.Id, chat.Id)` where `accounts.status == 'active'`)
     - `PatientId` and `TopicPurpose` (`'clinical' | 'personal_trainer'`, derived solely from `control.db.topic_patient_routes` for `(chat.Id, message_thread_id)` where `route_status == 'active'`, verified against that user's `medical.db.patients`)
2. **Zero Identity Parameters in LLM Tool Schemas & Zero `Harness -> Storage` Coupling:**
   - `AiMedical.Harness` holds **no** project reference to `AiMedical.Storage`; `AiMedical.Bot.Host` wires `AiMedical.Domain` port interfaces closed over the turn's `IPatientClinicalScope` (`PatientExecutionScope`) or `ITrainerPatientScope` (§6.5).
   - No `AIFunction` / `Microsoft.Copilot.SDK` tool definition may accept `userId`, `accountUserId`, `patientId`, `topicPurpose`, `telegramUserId`, `chatId`, `messageThreadId`, `dbPath`, `blobId`, or `filePath` as an LLM-supplied argument.
   - Instead, tool delegates are instantiated **per turn / per capability scope** via closure injection:
     ```text
     // Conceptual wiring (no tenant/patient/path ID in LLM-visible parameters):
     // GetBiomarkerTrend(string loincCode, int? maxObservations)
     //   -> internally executes via AiMedical.Domain port bound to PatientExecutionScope(userId, patientId)
     ```
   - Inside `AiMedical.Storage`, every clinical query (`lab_observations`, `medications_and_supplements`, `clinical_documents`, `anthropometrics_timeseries`, `symptom_episodes`, `dietary_and_trigger_exposures`, allergies/conditions) goes through `PatientScopedRepository`, which binds `WHERE patient_id = @scoped_patient_id` from `IPatientClinicalScope` on **every** `SELECT`, `INSERT`, `UPDATE`, and `DELETE`.
3. **Isolated `CopilotSession` per `(UserId, PatientId, TopicPurpose)` (ADR-003, ADR-004, ADR-009 & ADR-010):**
   - `CopilotClient` in `AiMedical.Harness` runs in `CopilotClientMode.Empty` (disabling all built-in CLI, shell, file, and workspace tools).
   - Conversation memory and specialist sessions are keyed strictly by `(UserId, PatientId, TopicPurpose)` (persisted with `session_purpose` `'clinical' | 'personal_trainer'` under `UNIQUE (patient_id, session_purpose)` in `medical.db.copilot_sessions`). Switching Telegram forum topics between a parent and a child—or between a patient's Clinical Topic and their `🏋️ Personal Trainer` Forum Topic—switches both the `CopilotSession` and the underlying C# capability closure, preventing cross-patient and cross-capability context bleed.
4. **Deterministic Hard DOB Mismatch Block (ADR-003 & ADR-007):**
   - Before committing extracted lab values from a quarantined `{blob_id}.enc` upload into `medical.db`, deterministic C# header validation compares extracted document `PatientName` (normalized diacritics/token order) and `DateOfBirth` against the active `'clinical'` topic's `Patient` record.
   - When extracted PDF `DateOfBirth` conflicts with the active Topic's `Patient.DateOfBirth`, the system enforces a **Hard DOB Mismatch Block**—it **never** offers an `"Import Anyway"` override into the active patient. The user is presented **only** with `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]` (without leaking other profiles' clinical records into LLM context).

### 6.5 Personal Trainer Topic & Least-Privilege Capability Boundary (`ADR-009` & `ADR-010`: `ITrainerPatientScope`)
To give each household member a longitudinal strength/conditioning coach grounded in real clinical safety constraints without risking accidental or prompt-injected corruption of clinical records:
1. **Composite Topic Route & Session Isolation:**
   - `control.db.topic_patient_routes` enforces composite route isolation via `(telegram_chat_id, message_thread_id) -> (user_id, patient_id, topic_purpose)` where `topic_purpose IN ('clinical', 'personal_trainer')`, constrained by `CHECK (topic_purpose = 'clinical' OR message_thread_id > 0)`, `UNIQUE (telegram_chat_id, message_thread_id)`, and `UNIQUE (user_id, patient_id, topic_purpose)`.
   - The primary `self` clinical chat uses the General thread `message_thread_id = 0` (`topic_purpose = 'clinical'`), household dependants use dedicated clinical Forum Topics (`message_thread_id > 0`, `topic_purpose = 'clinical'`), and `/trainer start` **always** creates or focuses a dedicated Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`, titled `🏋️ Personal Trainer — <PatientName>`) in the same `ChatType.Private` bot chat.
   - `medical.db.copilot_sessions` enforces `UNIQUE (patient_id, session_purpose)` (`session_purpose IN ('clinical', 'personal_trainer')`), serialized by a per-`(UserId, PatientId, TopicPurpose)` `SemaphoreSlim(1, 1)` in `AiMedical.Harness`.
2. **Non-Substitutable C# Capability Closure (`ITrainerPatientScope`):**
   - `AiMedical.Domain` declares `ITrainerPatientScope` (`TrainerExecutionScope`) as a dedicated least-privilege port interface that **does not inherit from `IPatientClinicalScope`**.
   - `ITrainerPatientScope` exposes **exact** patient-scoped methods (`ADR-010`):
     - `GetActiveTrainingGoalAsync` — reads the active goal from `training_goals` (`goal_type IN ('hypertrophy', 'weight_gain_hypertrophy', 'strength', 'fat_loss', 'body_recomposition', 'endurance', 'rehab_mobility', 'general_fitness')`, `session_minutes BETWEEN 15 AND 240`).
     - `SetTrainingGoalAsync` — inserts/updates `training_goals` for the pinned `patient_id`.
     - `LogWorkoutSessionAsync` — inserts `workout_sessions` and `workout_sets` rows (`movement_pattern IN ('hinge', 'squat', 'horizontal_push', 'horizontal_pull', 'vertical_push', 'vertical_pull', 'lunge_single_leg', 'carry', 'core', 'isolation', 'cardio', 'mobility')`—always `'hinge'`, never `'hip_hinge'`—and structured pain columns `pain_flag INTEGER NOT NULL DEFAULT 0 CHECK (pain_flag IN (0, 1))`, `pain_location TEXT NULL`, `pain_severity INTEGER NULL CHECK (pain_severity IS NULL OR pain_severity BETWEEN 1 AND 10)`, `pain_notes TEXT NULL`).
     - `UpdateWorkoutSetAsync` — applies inline corrections (`[✏️ Edit Set]` / `[⚠️ Flag Pain]`) strictly to `workout_sets` owned by the pinned `patient_id`.
     - `GetTrainingDiaryAnalysisAsync` — returns deterministic diary progression analytics computed over `workout_sessions` / `workout_sets`.
     - `GetReadOnlyMedicalTrainingProfileAsync` — returns the curated, PII-scrubbed read-only clinical/orthopedic safety projection for the pinned `patient_id`.
     - `SaveTrainingRoutineAsync` — persists a validated `TrainingRoutineProposalDto` (`Guid GoalId`, `DateTimeOffset BasedOnDiaryThroughUtc`, `int AnalyzedSessionCount`, `bool ExertionalRedFlagStopTriggered`, `string? ExertionalRedFlagEscalationMessage`, `IReadOnlyList<string> AppliedMedicalConstraintNotes`) into `training_routines`.
   - `ITrainerPatientScope` exposes **zero** clinical write methods and **zero** blob store (`IEncryptedBlobStore` / `{blob_id}.enc`) methods. When `topic_purpose == 'personal_trainer'`, `AiMedical.Bot.Host` injects **only** `ITrainerPatientScope` (backed by a read-restricted/write-partitioned repository in `AiMedical.Storage` pinned to `WHERE patient_id = @scoped_patient_id`); `IPatientClinicalScope` and `IEncryptedBlobStore` are **never** instantiated or reachable in the trainer session's object graph.
3. **Strict Capability Matrix (`clinical` vs. `personal_trainer`):**

   | Resource / Capability in `medical.db` & `{DataRoot}` | `IPatientClinicalScope` (`topic_purpose = 'clinical'`) | `ITrainerPatientScope` (`topic_purpose = 'personal_trainer'`) |
   | :--- | :--- | :--- |
   | Musculoskeletal / orthopedic injuries & movement limitations | Read / Write (verified clinical intake) | **Read-Only Projection** (`GetReadOnlyMedicalTrainingProfileAsync`) |
   | Chronic conditions, diagnoses & documented allergies | Read / Write | **Read-Only Projection** (`GetReadOnlyMedicalTrainingProfileAsync`) |
   | Anthropometrics, bodyweight, BMI & pediatric growth trends (`anthropometrics_timeseries`) | Read / Write | **Read-Only Projection** (session bodyweight logged in `workout_sessions` via `LogWorkoutSessionAsync`) |
   | Laboratory biomarkers & deterministic flags (`lab_observations`) | Read / Write (verified ingestion) | **Read-Only Projection** (de-identified LOINC values, units & clinical flags) |
   | Active medications & supplements (`medications_and_supplements`) | Read / Write | **Read-Only Projection** (e.g., beta-blockers, hypoglycemics, tendon-risk meds) |
   | Chronological age, `SexAtBirth` & `ClinicalMode` (`Age < 18` youth bounds: no `1RM` or `< 6`-rep max testing; prescribed `reps >= 8` (`8..15` range) and `RPE <= 8.0` / `RIR >= 2`) | Read | **Read-Only Projection** (`GetReadOnlyMedicalTrainingProfileAsync`) |
   | Training diary tables (`training_goals`, `training_routines`, `workout_sessions`, `workout_sets`) | Read-Only summary (if clinically relevant) | **Read / Write** (`GetActiveTrainingGoalAsync`, `SetTrainingGoalAsync`, `LogWorkoutSessionAsync`, `UpdateWorkoutSetAsync`, `GetTrainingDiaryAnalysisAsync`, `SaveTrainingRoutineAsync`; `WHERE patient_id = @scoped_patient_id`) |
   | Clinical mutation tools (`clinical_documents`, `document_intake_staging`, lab/med/symptom writes) | Allowed via role-scoped clinical tools | **ZERO ACCESS** (no tools registered; zero clinical write methods on `ITrainerPatientScope`) |
   | Raw encrypted source uploads (`{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` / `K_blob(u)`) | Scoped ingestion/verification pipeline only | **ZERO ACCESS** (`IEncryptedBlobStore` absent; zero blob methods on `ITrainerPatientScope`; raw uploads never ingested or read) |

4. **Clinical Document Upload Refusal in `personal_trainer` Topics, `decimal` Math & Mandatory `OnAgentStop` Safety Gate:**
   - **Never Ingest or Store Clinical Uploads from Trainer Topics (`ADR-010`):** Clinical PDF/image (or DICOM/clinical document) uploads posted in a `personal_trainer` Topic are **never** ingested, parsed, or stored (`{blob_id}.enc` / `medical.db`) from the trainer thread (`IEncryptedBlobStore` and clinical ingestion pipelines are never invoked). `AiMedical.Bot.Host` refuses trainer ingestion, deletes the stray upload message from Telegram Cloud (`DeleteMessageAsync`, §7.2) to prevent lingering unencrypted PHI, and replies **in the user's language** (`ADR-005`) directing them to upload clinical documents in that patient's Clinical Topic (`message_thread_id = 0` for `self` clinical, or the dependant's clinical Forum Topic with `message_thread_id > 0`, where the Hard DOB Mismatch Block applies).
   - **Deterministic `decimal` Progression Math & Youth Bounds:** All progression math (tonnage `sets * reps * load_kg`, Epley/Brzycki `e1RM`, progressive overload deltas, weekly volume-spike / `acwr` ratios, stall/deload signals, and pain-flag regressions) runs strictly in deterministic C# (`TrainingAnalyticsCalculator` in `AiMedical.ClinicalEngine`) using **`decimal`** (never `double`) for all externally facing values (`load_kg`, `tonnage_kg`, `e1rm_kg`, `rpe`, `acwr`). For youth patients (`Age < 18`), deterministic C# safety checks prohibit `1RM` or `< 6`-rep max testing and require prescribed `reps >= 8` (`8..15` range) and `RPE <= 8.0` (`RIR >= 2`).
   - **Mandatory Pre-Prescription Safety Gate:** Before any `TrainingRoutineProposalDto` is delivered or persisted via `SaveTrainingRoutineAsync`, `OnAgentStop` deterministically verifies that both `GetTrainingDiaryAnalysisAsync` and `GetReadOnlyMedicalTrainingProfileAsync` were invoked in that turn (`BasedOnDiaryThroughUtc`, `AnalyzedSessionCount`, `AppliedMedicalConstraintNotes`, and `medical_constraints_snapshot_json` populated, with `ExertionalRedFlagStopTriggered` halting routine output on cardiopulmonary/red-flag symptoms); otherwise the turn fails closed.

---

## 7. Telegram Cloud, Pluggable Inference & External Egress PHI Mitigations

### 7.1 User & Corporate-Phone Hygiene Controls
Upon successful `/start <token>` redemption (at the start of the `self` profile onboarding wizard), `AiMedical.Bot.Host` delivers a localized security setup card instructing the user to apply four one-time Telegram mobile settings on their corporate phone:
1. **Set Chat Auto-Delete Timer** in this private chat (`24 hours` recommended; `7 days` maximum) so rendered summaries expire automatically from Telegram's cloud and mobile cache.
2. **Disable Lock-Screen Message Previews** (`Telegram Settings -> Notifications and Sounds -> Show Preview = Off`) so MDM/lock-screen observers cannot read lab summaries.
3. **Disable Auto-Save Media** (`Telegram Settings -> Data and Storage -> Save to Gallery = Off` for Private Chats) and enable **Telegram Passcode Lock / Biometric Unlock**.
4. **Upload PDFs as Documents, Not External Cloud Links.**

### 7.2 Automated Bot Message & Media Ephemeral Lifecycle
1. **Immediate `/start` Deletion:** Delete the incoming `/start <token>` message immediately after redemption (`DeleteMessageAsync`).
2. **Immediate Source Document Deletion from Telegram Cloud & In-Memory Charting:**
   - As soon as an uploaded PDF/image in a `'clinical'` topic is downloaded into memory, validated, parsed, and persisted into the encrypted local blob store (`{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`), `AiMedical.Bot.Host` immediately calls `DeleteMessageAsync(chatId, uploadMessage.MessageId)` to purge the raw clinical PDF/image (which typically contains full name, home address, and national ID `000000/0000`) from Telegram's cloud servers and the corporate phone's chat cache. Clinical PDF/image uploads posted in a `'personal_trainer'` Topic are **never** ingested or stored from the trainer thread: `AiMedical.Bot.Host` refuses trainer ingestion, immediately deletes the upload message from Telegram Cloud (`DeleteMessageAsync`), and replies in the user's language (`ADR-005`) directing them to upload clinical documents in that patient's Clinical Topic (`message_thread_id = 0` for `self` clinical, or the dependant's clinical Forum Topic; §6.5).
   - Replace verified clinical uploads with a minimal, identifier-redacted confirmation message in the patient's `'clinical'` topic (e.g., *"Encrypted & indexed lab report dated 2026-11-15 (14 analytes). Original attachment deleted from Telegram chat."*).
   - Longitudinal biomarker and training progression PNG charts are rendered strictly in-memory and streamed directly to Telegram—never written unencrypted to `{DataRoot}` or host filesystems.
3. **Transient Preview Cleanup:**
   - Any temporary status messages (*"Extracting biomarkers..."*) or DOB-mismatch routing prompts MUST be deleted via `DeleteMessageAsync` or scrubbed via `EditMessageTextAsync` immediately upon completion or 10-minute confirmation timeout.
4. **Content Forwarding Protection:**
   - Outbound clinical and personal-trainer messages set `ProtectContent = true` on `SendMessageAsync` to prevent accidental one-tap forwarding, saving, or client-side export on managed mobile devices.

### 7.3 `BOT_TOKEN`, Inference Credential & PHI Redaction in `HttpClient` and `ILogger`
Telegram Bot API URLs place `BOT_TOKEN` directly inside the URI path (`https://api.telegram.org/bot000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/getUpdates` and `https://api.telegram.org/file/bot000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/documents/file_1.pdf`), while `openai_compatible` and `azure_foundry` inference clients transmit bearer tokens or API keys in HTTP headers.
1. **Telegram `HttpClient` URI Scrubbing (Mandatory):**
   - Configure the DI-registered `"TelegramBotClient"` `IHttpClientBuilder` in `AiMedical.Bot.Host` with `.RemoveAllLoggers()` so `.NET`'s default `LoggingHttpMessageHandler` / `LoggingScopeHttpMessageHandler` **never** emits raw request/response URIs.
   - Register a custom `TelegramUriRedactingHandler` (`DelegatingHandler`) that:
     - Emits minimal structured metrics/logs with any `/bot[^/\s]+` segment rewritten to `/bot[REDACTED]`.
     - Catches `HttpRequestException`, `TaskCanceledException`, and `ApiRequestException`, scrubbing any occurrence of `BOT_TOKEN` or `[0-9]{8,10}:[A-Za-z0-9_-]{35}` from exception messages before rethrowing or logging.
2. **Inference `HttpClient` Header & Credential Scrubbing (`ADR-008`, Mandatory):**
   - Configure every inference/provider `HttpClient` and SDK diagnostics hook with `.RemoveAllLoggers()` plus `InferenceCredentialRedactingHandler`:
     - Unconditionally redact `Authorization` (`Bearer [REDACTED]`), `api-key` (`[REDACTED]`), and `ocp-apim-subscription-key` (`[REDACTED]`) request/response headers, as well as any `api-key=` query-string parameter, across `ILogger`, `Activity` / OpenTelemetry tags, and thrown `HttpRequestException` messages.
     - Never log HTTP request or response bodies on inference pipelines (which carry clinical context, biomarkers, and workout diaries).
3. **Structured Log Redaction:**
   - Enable `Microsoft.Extensions.Compliance.Redaction` across all `ILogger` providers (`System.Console` is banned outside `AiMedical.Cli`).
   - Classify `PatientData`, `ClinicalContent`, and `AuthSecret` data taxonomies; log only opaque UUIDv7 `user_id`, `patient_id`, `message_thread_id`, `topic_purpose`, LOINC count, provider mode, latency, and error codes—never patient names, DOBs, *Rodné číslo*, OCR text, static API keys, bearer tokens, or LLM prompts/completions.

### 7.4 Disabling Copilot SDK & Runtime Telemetry
1. **Startup Fail-Closed Guard:**
   - Before constructing `CopilotClient` in `AiMedical.Harness` (and during `aimed doctor` in `AiMedical.Cli`), `TelemetryHygieneGuard.VerifyOrThrow()` inspects `Environment.GetEnvironmentVariable("COPILOT_TELEMETRY_DISABLED")`.
   - `AiMedical.Bot.Host` MUST verify `string.Equals(val, "true", StringComparison.OrdinalIgnoreCase)`. If unset or not `"true"`, startup sets it in-process AND throws `SecurityConfigurationException` in `Production` if host service configuration omitted `COPILOT_TELEMETRY_DISABLED=true`, ensuring child SDK processes inherit `COPILOT_TELEMETRY_DISABLED=true` and `DOTNET_CLI_TELEMETRY_OPTOUT=1` from process creation.
2. **Deployment Unit Templates:**
   - Both `systemd` service units (`deploy/linux/aimed-bot.service` + `/etc/aimed/aimed.env`, e.g., protecting `--data-root /mnt/vault/aimed` or `/var/lib/aimed`) and Windows Service / launch configurations (e.g., `C:\ProgramData\AiMedical`) MUST explicitly declare `COPILOT_TELEMETRY_DISABLED=true` and `DOTNET_CLI_TELEMETRY_OPTOUT=1`.

### 7.5 De-Identification Gate Before External Clinical Literature Queries
Before any outbound request from `AiMedical.Grounding` (returning `EvidenceChunk` records to `AiMedical.Harness`) to MedlinePlus Connect, NCBI StatPearls / PubMed E-utilities, USPSTF/NICE guideline endpoints, OpenFDA, or DailyMed:
1. **Typed Ontology-First Tool Contract:**
   - Literature retrieval tools accept structured clinical inputs only: `LoincCode`, `RxCui`, `ConditionTermEnglish` (max 120 chars, ASCII/Latin medical terminology per ADR-005), and optional `AgeCategory` enum (`Neonate`, `Infant`, `Child`, `Adolescent`, `Adult`, `OlderAdult`) + `BiologicalSex` enum—**never** free-form raw PDF headers or exact `DateOfBirth`.
2. **Deterministic `LiteratureQuerySanitizer` (Pre-HTTP Egress Filter):**
   - Rejects or strips any outbound query parameter matching:
     - Any token (`>= 3` chars, diacritic-folded case-insensitive) appearing in active household patient display/full names for the scoped `UserId`.
     - Czech *Rodné číslo* patterns (with or without `/`, including `+20`/`+50`/`+70` month offsets) or 8–12 digit continuous numeric sequences (insurance/specimen/accession numbers).
     - Full or partial calendar dates (`YYYY-MM-DD`, `DD.MM.YYYY`, `DD/MM/YYYY`).
     - Email addresses, phone numbers, `@` handles, or URLs.
   - Outbound `HttpClient` for literature retrieval sets a generic `User-Agent: AiMedical-EvidenceClient/1.0` with zero per-user headers, cookies, or correlation IDs derived from `UserId` or `PatientId`.

### 7.6 Pluggable LLM Inference Provider Security (`ADR-008` & `ADR-010`: `LlmInferenceOptions`)
`AiMedical.Domain` declares `LlmInferenceOptions` bound to `AIMED__INFERENCE__*` with **snake_case enum binding** (`Mode`: `copilot` default | `openai_compatible` | `azure_foundry`; `WireApi`: `responses` | `completions`; `Auth`: `entra_id` | `api_key` | `none`) and `bool AllowLoopbackHttp = false` (`AIMED__INFERENCE__ALLOWLOOPBACKHTTP`), translated by `AiMedical.Harness` into `Microsoft.Copilot.SDK` v2 `CreateSessionOptions` across distinct `primary` and `verifier` named providers (`Inference.Providers`) for cross-model `OnAgentStop` entailment verification. All modes MUST satisfy five security controls:

1. **`Azure.Core` / `Azure.Identity` Assembly Boundary (`ADR-010`):**
   - `Azure.Core` and `Azure.Identity` (pinned in `Directory.Packages.props`) are permitted **only** in `AiMedical.Harness` (`BearerTokenProvider` runtime token acquisition), `AiMedical.Bot.Host` (DI composition root), and `AiMedical.Cli` (enabling `aimed doctor` to verify live Entra ID token acquisition on `https://ai.azure.com/.default` without referencing `AiMedical.Harness`).
   - `Azure.Core` and `Azure.Identity` are **strictly forbidden** in `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, and `AiMedical.Storage` (enforced by `AiMedical.Architecture.Tests`).
2. **Keyless Microsoft Entra ID First, Provider Route Mapping & Static Secret Hygiene:**
   - **`azure_foundry` (`Auth = entra_id`, Preferred Keyless Auth):** Authenticate via **keyless Microsoft Entra ID** using `Azure.Identity` `DefaultAzureCredential` wired into `BearerTokenProvider` requesting exact OAuth2 scope `https://ai.azure.com/.default`. Route selection maps `/openai/v1/` endpoints (`https://<resource>.openai.azure.com/openai/v1/`) and Foundry `/models` v1 routes to `NamedProviderConfig.Type = "openai"` (`WireApi = "responses" | "completions"`), and maps native Azure OpenAI resource roots (`https://<resource>.openai.azure.com`) and Foundry project endpoints (`https://<host>/api/projects/<project>`, optional `Azure.ApiVersion`) to `NamedProviderConfig.Type = "azure"`. Short-lived Entra bearer tokens stay strictly in memory and eliminate static key rotation risk.
   - **Static Fallback Keys (`Auth = api_key` / `AIMED__INFERENCE__APIKEY`):** When static credentials are required (e.g., remote `openai_compatible` gateways or `azure_foundry` `api_key` fallback; `Auth = none` is permitted only for `Mode = copilot` or verified loopback `AllowLoopbackHttp = true`), `AIMED__INFERENCE__APIKEY` (and per-role `AIMED__INFERENCE__PROVIDERS__PRIMARY__APIKEY` / `AIMED__INFERENCE__PROVIDERS__VERIFIER__APIKEY` / `BearerToken`) MUST be provisioned **exclusively** via OS secret stores (`systemd-creds`, Windows DPAPI / Credential Manager, `.NET` User Secrets in local dev) or an unversioned owner-ACL (`0600` / protected DACL) `.env` file—**never** hardcoded in `appsettings*.json`, passed on CLI command lines, or inherited by unrelated child processes. Tracked specs and tests MUST use `TEST_REDACTED_API_KEY_PLACEHOLDER` (never strings matching real provider key regexes) so `.gitleaks.toml` (`llm-inference-provider-secret`), `.githooks/pre-commit`, and `verify-repo-guards.ps1` remain strict with zero exceptions.
3. **Fail-Closed `BaseUrl` & Transport Security Validation (`InferenceEndpointValidator`):**
   - Executed at `AiMedical.Bot.Host` startup and by `aimed doctor` across every configured `BaseUrl` (`primary` and `verifier`) in `LlmInferenceOptions`:
     - Must parse as an absolute `Uri` with **no** userinfo credentials (`https://user:pass@...` rejected) and **no** custom TLS certificate validation bypasses (`ServerCertificateCustomValidationCallback` overrides prohibited; TLS 1.2+/1.3 required).
     - **Remote & LAN Hosts Require `https://`:** Any host outside local loopback—including public endpoints, cloud VMs, internal/self-hosted gateways (e.g., `https://vllm.internal.example/v1`), VPN/tailnet peers, and private LAN / RFC 1918 addresses (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`)—MUST use `https://`. Plaintext `http://` to any non-loopback host fails closed at startup (`SecurityConfigurationException`) even when `AllowLoopbackHttp = true`.
     - **Loopback-Only Opt-In (`LlmInferenceOptions.AllowLoopbackHttp = false` by default):** Plaintext `http://` is permitted **only** when `Uri.Host` is `127.0.0.1`, `[::1]`, or `localhost` (verified to resolve solely to loopback IPs) **AND** `LlmInferenceOptions.AllowLoopbackHttp == true` (`AIMED__INFERENCE__ALLOWLOOPBACKHTTP=true`, default `false`) to support co-located local runtimes such as Ollama (`http://127.0.0.1:11434/v1`) or Foundry Local on the same home server. Loopback HTTP clients MUST set `AllowAutoRedirect = false` so a local listener cannot `301`/`302`-redirect a prompt payload to a remote plaintext host.
4. **Mandatory Direct Patient PII Stripping from LLM Context (`LlmPromptPiiScrubber`):**
   - Regardless of inference backend (`copilot`, `openai_compatible`, or `azure_foundry`), direct civil and contact identifiers MUST be stripped in C# before assembling `CopilotSession` system prompts, patient clinical snapshots, `ITrainerPatientScope.GetReadOnlyMedicalTrainingProfileAsync` profiles, or post-header-validation PDF extraction text:
     - **Never** transmit `accounts.display_name`, patient legal/display names (`patients.display_name`, PDF header `PatientName`), exact `DateOfBirth` strings in conversational context, Czech *Rodné číslo* / national IDs / health insurance numbers, lab accession/specimen barcodes, home/clinic street addresses, phone numbers, email addresses, or Telegram `@username` / `telegram_user_id`.
     - Represent the active patient solely via an opaque role label (`"Active Patient"` / `"Pediatric Patient"`), chronological age in years/months computed deterministically in C# (`DateOfBirth` + `TimeProvider`), and `SexAtBirth`. Raw PDF header blocks used for deterministic Name+DOB mismatch verification (§6.4.4) are scrubbed before extracted clinical tables/text enter specialist or conversational LLM turns.
5. **Zero-Data-Retention (ZDR) & Data-Residency Operator Guidance (Aligned Across `specs/03`, `.env.example` & `README.md`):**
   - When routing clinical or trainer prompts beyond loopback (`127.0.0.1` / `localhost`) to external `azure_foundry` or `openai_compatible` endpoints, operators MUST enforce:
     - **Azure AI Foundry (`azure_foundry`):** Provision model deployments (`primary` and `verifier`) in an approved regional / EU Data Zone boundary (e.g., `swedencentral`, `germanywestcentral`, `westeurope`), enable **Abuse Monitoring / Human Review opt-out** (modified abuse monitoring / zero prompt-completion retention), and keep Azure Monitor / API Management HTTP body logging disabled.
     - **OpenAI-Compatible (`openai_compatible`):** Prefer self-hosted loopback inference (`Ollama`, `Foundry Local` on `127.0.0.1` with `AIMED__INFERENCE__ALLOWLOOPBACKHTTP=true`) or internal TLS-terminated gateways (`https://vllm.internal.example/v1`) yielding zero third-party PHI egress. If using an external `openai_compatible` provider (OpenAI API, enterprise LiteLLM gateway, etc.), require contractual **Zero Data Retention (ZDR)**, explicit opt-out from model training on API data, and regional data residency; free-tier or consumer aggregation proxies (e.g., prompt-logging OpenRouter community tiers) MUST NOT be used with real household health records. Configuring a non-loopback `openai_compatible` host requires explicit ZDR governance attestation checked by `aimed doctor`.

---

## 8. Security Verification & Acceptance Matrix

Implementation of this specification is gated on the following automated tests in `AiMedical.UnitTests` and `AiMedical.Architecture.Tests`:

| Test ID | Layer | Invariant Verified |
| :--- | :--- | :--- |
| **SEC-T01** | `AiMedical.UnitTests` | `OnboardingTokenService` generates lowercase 36-char UUIDv7 IDs (`Guid.CreateVersion7().ToString("D")`) and 43-char `[A-Za-z0-9_-]{43}` tokens from 32 CSPRNG bytes, persists only 32-byte `BLOB` `token_sha256` (`CHECK (length(token_sha256) = 32)`) in `control.db`, sets `accounts.status = 'pending_onboarding'`, and defers inserting `medical.db.patients` (`self`) until onboarding wizard completion (`date_of_birth` + `sex_at_birth` collected -> binds General thread `message_thread_id = 0` with `topic_purpose = 'clinical'` in `control.db.topic_patient_routes` and flips `accounts.status = 'active'`). |
| **SEC-T02** | `AiMedical.UnitTests` (Integration) | Concurrent `/start <token>` calls in a private chat against the same valid invite result in **exactly one** `redeemed` transition and binding; all losing racers and subsequent replays are silently dropped with zero outbound Bot API calls. |
| **SEC-T03** | `AiMedical.UnitTests` | Expired (`now >= expires_at_utc`), revoked (`status IN ('revoked', 'revoked_leaked_in_group')`), malformed, and unknown tokens are rejected via `CryptographicOperations.FixedTimeEquals` with zero outbound Bot API calls. |
| **SEC-T04** | `AiMedical.UnitTests` (Integration) | `TelegramAllowlistGate` in `AiMedical.Bot.Host` silently drops `ChatType.Group`, `ChatType.Supergroup`, `ChatType.Channel`, `From.IsBot == true`, `SenderChat != null`, `chat.Id != from.Id`, unbound `Message`/`CallbackQuery`, and `suspended`/`revoked` accounts (`MockTelegramBotClient.SentRequests.Count == 0`); AND when a non-private message contains an unconsumed `/start <token>`, it emits **zero** bot reply while atomically marking that invite `revoked_leaked_in_group` in `control.db` and writing a `security_audit_events` row. |
| **SEC-T05** | `AiMedical.UnitTests` (Integration) | `aimed user revoke --user-id <uuid> [--reason "<text>"]` updates `allowlist_revision`; within `<= 1s` (using fake `TimeProvider`), subsequent updates from the revoked `(telegram_user_id, telegram_chat_id)` are silently dropped and active `CopilotSession` instances are disposed. |
| **SEC-T06** | `AiMedical.UnitTests` (Integration) | `VaultAclVerifier` sets and validates `0700`/`0600` modes on Unix and protected owner-only DACLs on Windows, rejects non-UUIDv7 `user_id`/`blob_id` path segments, and SQLCipher (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`) rejects opening `medical.db` or `control.db` without the user's HKDF-derived key or with another user's HKDF key. |
| **SEC-T07** | `AiMedical.UnitTests` | `EncryptedBlobStore` encrypts uploads in memory to `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` with `AesGcm`, rejects decryption if `UserId`, `PatientId`, `BlobId`, or `sha256Plain` in AEAD associated data is altered, enforces the Hard DOB Mismatch Block (never offering `"Import Anyway"` when PDF `DateOfBirth` conflicts with active `Patient.DateOfBirth`), and renders longitudinal PNG charts strictly in-memory without writing unencrypted files to disk. |
| **SEC-T08** | `AiMedical.Architecture.Tests` (`NetArchTest` + Reflection) | Verifies exact ADR-007, ADR-010 & ADR-011 assembly DAG (`AiMedical.Harness` does not reference `AiMedical.Storage`; `AiMedical.ClinicalEngine` references only `AiMedical.Domain` and zero LLM/HTTP assemblies; `Azure.Core` and `Azure.Identity` are permitted only in `AiMedical.Harness`, `AiMedical.Bot.Host`, and `AiMedical.Cli`, and forbidden in `Domain`, `ClinicalEngine`, `Grounding`, and `Storage`; `System.CommandLine` `3.0.0` is permitted only in `AiMedical.Bot.Host` and `AiMedical.Cli`, and forbidden in `Domain`, `ClinicalEngine`, `Grounding`, `Storage`, and `Harness`), verifies `ITrainerPatientScope` is non-assignable to `IPatientClinicalScope` and exposes only `GetActiveTrainingGoalAsync`, `SetTrainingGoalAsync`, `LogWorkoutSessionAsync`, `UpdateWorkoutSetAsync`, `GetTrainingDiaryAnalysisAsync`, `GetReadOnlyMedicalTrainingProfileAsync`, and `SaveTrainingRoutineAsync` (zero clinical write or blob methods), verifies every clinical and trainer `AIFunction` / Copilot tool schema registered in `AiMedical.Harness` closes over `IPatientClinicalScope` or `ITrainerPatientScope` with **zero** user/account/patient/topic/chat/path/blob parameters, and verifies `System.Console` is absent outside `AiMedical.Cli`. |
| **SEC-T09** | `AiMedical.UnitTests` | `TelegramUriRedactingHandler` and `InferenceCredentialRedactingHandler` scrub synthetic `000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA` and `TEST_REDACTED_API_KEY_PLACEHOLDER` (`Authorization: Bearer ...`, `api-key`, and `ocp-apim-subscription-key`) values from all `ILogger` records, OpenTelemetry tags, and thrown `HttpRequestException` messages. |
| **SEC-T10** | `AiMedical.UnitTests` | `LiteratureQuerySanitizer` in `AiMedical.Grounding` blocks outbound literature queries containing patient names, calendar dates, accession IDs, or Czech *Rodné číslo* patterns (`000000/0000` and real valid date offsets including `+20`/`+50`/`+70`), and `TelemetryHygieneGuard` fails closed when `COPILOT_TELEMETRY_DISABLED != "true"`. |
| **SEC-T11** | `AiMedical.UnitTests` | `LlmInferenceOptions` defaults `AllowLoopbackHttp = false` (`AIMED__INFERENCE__ALLOWLOOPBACKHTTP`), binds snake_case enums (`copilot`, `openai_compatible`, `azure_foundry`; `responses`, `completions`; `entra_id`, `api_key`, `none`), and maps `/openai/v1/` or Foundry `/models` routes to `Type = "openai"` vs native Azure resource or `/api/projects/<project>` routes to `Type = "azure"`; `InferenceEndpointValidator` rejects plaintext `http://` for all remote and LAN/RFC 1918 hosts (requiring `https://`, e.g., `https://vllm.internal.example/v1`) even when `AllowLoopbackHttp = true`, rejects `http://127.0.0.1` and `http://localhost` when `AllowLoopbackHttp == false`, permits `http://127.0.0.1` / `http://[::1]` / `http://localhost` only when `AllowLoopbackHttp == true` with `AllowAutoRedirect = false`, and verifies keyless `azure_foundry` `BearerTokenProvider` and `aimed doctor` request exact scope `https://ai.azure.com/.default`. |
| **SEC-T12** | `AiMedical.UnitTests` | `LlmPromptPiiScrubber` strips `accounts.display_name`, patient legal/display names, Czech *Rodné číslo* (`000000/0000` and `+20`/`+50`/`+70` variants), accession barcodes, street addresses, phone numbers, and emails before prompt dispatch across `copilot`, `openai_compatible`, and `azure_foundry` modes. |
| **SEC-T13** | `AiMedical.UnitTests` (Integration) | `control.db.topic_patient_routes` enforces composite `(telegram_chat_id, message_thread_id) -> (user_id, patient_id, topic_purpose)` uniqueness (`CHECK (topic_purpose = 'clinical' OR message_thread_id > 0)`, `UNIQUE (telegram_chat_id, message_thread_id)`, and `UNIQUE (user_id, patient_id, topic_purpose)` with `message_thread_id = 0` reserved for `self` clinical and `/trainer start` creating `message_thread_id > 0`) and `medical.db.copilot_sessions` enforces `UNIQUE (patient_id, session_purpose)`; `personal_trainer` turns resolve solely `ITrainerPatientScope` (`GetActiveTrainingGoalAsync`, `SetTrainingGoalAsync`, `LogWorkoutSessionAsync`, `UpdateWorkoutSetAsync`, `GetTrainingDiaryAnalysisAsync`, `GetReadOnlyMedicalTrainingProfileAsync`, `SaveTrainingRoutineAsync`; **zero** clinical mutation tools; **zero** `IEncryptedBlobStore` / `{blob_id}.enc` access), refuse clinical PDF/image uploads in `personal_trainer` topics without ingesting or storing them while deleting the attachment from Telegram Cloud and replying in the user's language directing them to upload in that patient's Clinical Topic (`message_thread_id = 0` for `self` clinical, or the dependant's clinical Forum Topic), and fail closed in `OnAgentStop` if `TrainingRoutineProposalDto` omits `GetTrainingDiaryAnalysisAsync` or `GetReadOnlyMedicalTrainingProfileAsync`. |
| **SEC-T14** | `AiMedical.UnitTests` | Verifies `--data-root <path>` > `AIMED__DATAROOT` > platform-default (`/var/lib/aimed`, `%ProgramData%\AiMedical`, `./data`) resolution across both `AiMedical.Bot.Host` and `aimed`, and validates `deploy/linux/{aimed-bot.service,aimed-launcher.sh,install-or-update.sh}` security invariants (`User=aimed-svc`, `UMask=0077`, `0700`/`0600` owner-only permissions with zero `0770` group relaxation, `sudo -u aimed-svc` wrapper delegation, `NoNewPrivileges=true`, `ProtectSystem=strict`, and `ProtectHome=true`). |
