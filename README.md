# ai-medical

Privacy-first personal and household medical intelligence & medically safe strength-coaching assistant built on **.NET 10**, **`Microsoft.Copilot.SDK` v2** (with pluggable **GitHub Copilot**, **OpenAI-compatible**, and **Azure AI Foundry + Entra ID** inference backends), **SQLCipher**, and **Telegram Bot API 9.4**, engineered to run on a private home server behind NAT with **zero public inbound ports**.

---

## Architecture Overview

```text
Mobile Telegram Client (Private Chat + Bot API 9.4 Clinical & Personal Trainer Forum Topics)
        │  ▲
        │  │  Outbound HTTPS (443) Long-Polling ONLY — Zero Inbound Ports / Zero Mini Apps
        ▼  │
┌─────────────────────────────────────────────────────────────────────────────────────────┐
│ Home Server (.NET 10 — DataRoot: /mnt/vault/aimed, /var/lib/aimed, or %ProgramData%)    │
│                                                                                         │
│  AiMedical.Cli (`aimed`) ──► AiMedical.Storage ──► {DataRoot}/control.db (SQLCipher)    │
│                                                                                         │
│  AiMedical.Bot.Host ──────► Allowlist Gate + Topic Router (control.db.topic_patient_routes:
│        │                    topic_purpose = 'clinical' | 'personal_trainer')            │
│        ├──► AiMedical.Storage (depends ONLY on Domain)                                  │
│        │      ├──► {DataRoot}/control.db (BLOB(32) SHA-256 invites, bindings, routes)   │
│        │      └──► {DataRoot}/users/{user_id}/medical.db (SQLCipher: clinical + diary)  │
│        │                                       + blobs/{id}.enc + in-memory PNG charts  │
│        └──► AiMedical.Harness (depends ONLY on Domain, ClinicalEngine, Grounding)       │
│               ├──► Microsoft.Copilot.SDK v2 (CopilotClientMode.Empty + OnAgentStop)     │
│               │      └──► Pluggable Backend: Copilot | OpenAI-Compatible | Azure Foundry│
│               ├──► AiMedical.ClinicalEngine (Deterministic C# Clinical & Training Math) │
│               └──► AiMedical.Grounding (PHI-Free MedlinePlus, StatPearls, Guidelines)   │
└─────────────────────────────────────────────────────────────────────────────────────────┘
```

### Core Architectural Decisions

- **Zero-Inbound-Port Topology (ADR-001):** Pure outbound HTTPS long-polling worker (`AiMedical.Bot.Host`); operates from corporate-managed mobile devices without VPNs, tunnels, webhooks, or cloud Mini Apps.
- **Offline CLI Onboarding, SQLCipher Vaults & Leak Protection (ADR-002 & ADR-007):** `aimed user create` creates `{DataRoot}/users/{user_id}/` and `{DataRoot}/users/{user_id}/blobs/` (using lowercase 36-char **UUIDv7** identifiers via `Guid.CreateVersion7().ToString("D")`), initializes the SQLCipher-encrypted `medical.db` schema (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`), and records `accounts` (`'pending_onboarding'`) + `onboarding_invites` (`token_sha256 BLOB(32)` verified via `CryptographicOperations.FixedTimeEquals`) in `control.db`. The primary `self` row in `medical.db.patients` (`date_of_birth` and `sex_at_birth` `NOT NULL`) is inserted only when the user completes the `/start <token>` onboarding wizard in Telegram (flipping `accounts.status` to `'active'`). Non-private chat updates emit **zero bot reply** (silent drop) and atomically burn any unconsumed `/start <token>` as `'revoked_leaked_in_group'` in `control.db` (`security_audit_events`).
- **Household Dependants & Hard DOB Mismatch Guard via Private-Chat Topics (ADR-003, ADR-007 & ADR-010):** Each patient (`self` + children/dependants) maps deterministically through `control.db.topic_patient_routes` (`(telegram_chat_id, message_thread_id) -> (patient_id, topic_purpose)`): primary `self` clinical chat uses `message_thread_id = 0` (`topic_purpose = 'clinical'`), household dependants occupy dedicated `'clinical'` Forum Topics (`message_thread_id > 0`), and `/trainer start` **always** creates a dedicated Bot API 9.4 Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`) even for `self`, isolating `CopilotSession` memory (`UNIQUE (patient_id, session_purpose)` in `medical.db.copilot_sessions`) and server-injected `IPatientClinicalScope` / `PatientExecutionScope`. An explicit PDF `DateOfBirth` conflict against the active Topic's `Patient.DateOfBirth` **hard-blocks** import into the active patient (no `"Import Anyway"` override) and offers only `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`. Pediatric mode (`Age < 18`) automatically enforces pediatric reference intervals, Bedside Schwartz eGFR, WHO/CDC growth Z-scores, and `mg/kg` bounds.
- **Multi-Specialist Harness & 4-Layer Medical Grounding (ADR-004):** Runs `Microsoft.Copilot.SDK` v2 in `CopilotClientMode.Empty` (all shell/filesystem tools disabled) backed by (1) deterministic C# clinical math + LOINC/RxNorm/UCUM normalization, (2) consensus biomedical retrieval (`EvidenceChunk`), (3) strict `ResponseSchema` citation IDs (`GroundedClinicalAdviceDto`), and (4) an independent `OnAgentStop` entailment and emergency red-flag verifier (`EntailmentVerdictDto`).
- **Multilingual Clinical Ingestion & Language Mirroring (ADR-005):** Parses multilingual lab PDFs (e.g., Czech, Russian, English), executes ontology/evidence retrieval in canonical English/LOINC/RxNorm, renders longitudinal PNG trend charts strictly in-memory, and responds in the exact language spoken by the user.
- **Pluggable LLM Inference Backends (ADR-008 & ADR-010):** `AIMED__INFERENCE__MODE` switches `AiMedical.Harness` seamlessly across **`copilot`** (GitHub Copilot subscription), **`openai_compatible`** (OpenAI, LiteLLM, vLLM, Ollama, Foundry Local, OpenRouter via `responses` or `completions` wire APIs; remote endpoints require `https://`, with `AIMED__INFERENCE__ALLOWLOOPBACKHTTP=false` by default), and **`azure_foundry`** (`/openai/v1/` or Foundry `/models` routes mapped to `Type = "openai"`, and native Azure resource or `/api/projects/<project>` routes mapped to `Type = "azure"`, authenticated keyless via **Microsoft Entra ID** `DefaultAzureCredential` + `BearerTokenProvider` on `https://ai.azure.com/.default`, or `api_key`), with independent `primary` and `verifier` model routing. External `openai_compatible` and `azure_foundry` deployments require **Zero-Data-Retention (ZDR)** (provider prompt/abuse logging and model training disabled) paired with `AiMedical.Harness` pre-inference PII scrubbing of direct patient identifiers.
- **Personal Trainer Dedicated Forum Topic & Training Diary (ADR-009 & ADR-010):** `/trainer start` always provisions a dedicated `🏋️ Personal Trainer — <PatientName>` Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`)—even for `self`—with an isolated `CopilotSession`, structured `/trainer goal` Elicitation wizard (`session_minutes` `15..240`), free-text workout diary logging (`decimal`-based `TrainingAnalyticsCalculator` computing `tonnage_kg`, Epley/Brzycki `e1rm_kg`, and `acwr`, plus `[✏️ Edit Set]` / `[⚠️ Flag Pain]` inline mutations via `UpdateWorkoutSetAsync`), `/trainer routine` prescriptions gated on mandatory diary + **read-only** clinical safety checks (`ITrainerPatientScope`—zero clinical write/blob methods, youth `< 18y` `1RM`/`< 6`-rep prohibition with `reps >= 8` and `RPE <= 8.0`), refusal/redirect of clinical PDF/image uploads to the patient's Clinical Topic, and in-memory `/trainer progress` PNG charts.
- **Production Linux Releases, OS-Reinstall-Safe `--data-root` & Atomic Symlink Updates (ADR-011):** Both `AiMedical.Bot.Host` and `aimed` parse CLI options via `System.CommandLine` (`3.0.0`) with `--data-root <path>` > `AIMED__DATAROOT` > platform-default (`/var/lib/aimed`, `%ProgramData%\AiMedical`, `./data`) precedence so placing vaults on a persistent mount (e.g., `/mnt/vault/aimed`) survives OS reinstalls; `.github/workflows/release.yml` publishes self-contained `linux-x64` / `linux-arm64` bundles (`PublishSingleFile=false` preserving native `copilot-runtime`, `runtime.node`, and `libe_sqlcipher.so` sidecars) deployed atomically under `/opt/aimed/current -> /opt/aimed/releases/<version>` as dedicated user `aimed-svc` with a single-word `/usr/local/bin/aimed` terminal wrapper.

### Solution Layout & Strict Dependency DAG (`AiMedical.slnx`)

Per **ADR-007**, **ADR-010**, and **ADR-011**, `AiMedical.Architecture.Tests` enforces the exact unidirectional project reference DAG below (`Harness` **never** references `Storage`; `Storage` references **only** `Domain`; `Azure.Core` and `Azure.Identity` are permitted only in `Harness`, `Bot.Host`, and `Cli`; `System.CommandLine` `3.0.0` is permitted **only** in `Bot.Host` and `Cli`, and forbidden in `Domain`, `ClinicalEngine`, `Grounding`, `Storage`, and `Harness`):

| Project | Allowed Project References | Responsibility |
|---|---|---|
| `src/AiMedical.Domain` | *(none)* | Lowercase 36-char UUIDv7 IDs, clinical & training value objects, repository/cache port interfaces, and shared contracts (`IPatientClinicalScope` / `PatientExecutionScope`, `ITrainerPatientScope`, `GroundedClinicalAdviceDto`, `TrainingRoutineProposalDto`, `EvidenceChunk`, `EntailmentVerdictDto`). |
| `src/AiMedical.ClinicalEngine` | `Domain` | Pure, deterministic, **LLM-free** C# unit conversion (UCUM/LOINC), CKD-EPI / Bedside Schwartz eGFR, BMI/growth Z-scores, reference intervals, `mg/kg` bounds, PDF Name+DOB matching, and `decimal`-based `TrainingAnalyticsCalculator` (`load_kg`, `tonnage_kg`, `e1rm_kg`, `rpe`, `acwr`, progressive overload & pain-regression math). |
| `src/AiMedical.Grounding` | `Domain` | Read-only, PHI-free medical evidence connectors (MedlinePlus Connect, NCBI StatPearls, Practice Guidelines/PubMed, OpenFDA/DailyMed). |
| `src/AiMedical.Storage` | `Domain` | SQLCipher WAL repositories (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`) for `control.db` and per-user `medical.db` (clinical + training diary tables), AES-256-GCM `{blob_id}.enc` vault, provisioning, and in-memory clinical & trainer PNG chart rendering. |
| `src/AiMedical.Harness` | `Domain`, `ClinicalEngine`, `Grounding` | `Microsoft.Copilot.SDK` v2 clinical & Personal Trainer orchestration in `CopilotClientMode.Empty`, pluggable `LlmInferenceOptions` (`copilot` / `openai_compatible` / `azure_foundry` with `Azure.Identity`), closure-bound `IPatientClinicalScope` & `ITrainerPatientScope` tools, and `OnAgentStop` verifier. **Zero reference to `Storage`.** |
| `src/AiMedical.Bot.Host` | `Domain`, `Harness`, `Storage` | `.NET 10` `BackgroundService` Telegram long-polling composition root, `System.CommandLine` (`3.0.0`) `--data-root <path>` startup binding, allowlist/group-leak gate, clinical & `/trainer` Topic router, `OnElicitationRequest` inline-wizard bridge, and PDF mismatch workflow. |
| `src/AiMedical.Cli` | `Domain`, `Storage` | Local operator CLI (`AssemblyName=aimed`, `System.CommandLine` `3.0.0`) for `--data-root <path>` vault provisioning, invite rotation, revocation, and `doctor` operational & inference-backend validation (including `Azure.Identity` `DefaultAzureCredential` Entra ID token checks). Only `AiMedical.Cli` may reference `System.Console`. |
| `tests/AiMedical.Architecture.Tests` | All `src/` projects | `NetArchTest` rules enforcing the exact project DAG, banned API boundaries, tool-schema isolation, and keeping `AiMedical.ClinicalEngine` strictly LLM- and IO-free. |
| `tests/AiMedical.UnitTests` | All `src/` projects | Deterministic `xunit.v3` (`Microsoft.Testing.Platform`) unit and integration validation tests across clinical/training math, SQLCipher storage, harness, and bot/CLI contracts. |

---

## Engineering Validation Commands (`.NET 10`)

All builds enforce `TreatWarningsAsErrors`, `AnalysisLevel=latest-all`, Central Package Management with `NuGetAudit` (`low`/`all`), `Meziantou.Analyzer`, `Roslynator.Analyzers`, `SonarAnalyzer.CSharp`, `Microsoft.VisualStudio.Threading.Analyzers`, and `BannedApiAnalyzers` (banning `System.Random`, `DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, and `System.Diagnostics.Process` across all `src/` projects, and banning `System.Console` across all `src/` projects except `AiMedical.Cli` per ADR-006 & ADR-007):

```powershell
# 1. Restore centrally pinned NuGet packages (including SQLCipher & vulnerability auditing)
dotnet restore

# 2. Build entire solution with zero warnings permitted
dotnet build -warnaserror

# 3. Validate code style and formatting compliance
dotnet format --verify-no-changes

# 4. Run architecture and unit validation suites via Microsoft.Testing.Platform
dotnet test --solution AiMedical.slnx

# 5. Run repository PHI, secret, gitignore, and static guardrail checks
./eng/scripts/verify-repo-guards.ps1
```

---

## Local Setup & `aimed` CLI Quickstart

1. Configure service environment variables (or copy `.env.example` to gitignored `.env` for local development):
   - `TELEGRAM__BOTTOKEN` and `TELEGRAM__BOTUSERNAME` (enable **Threaded Mode / Topics** for the bot in `@BotFather`, and disable group joins and inline mode)
   - `AIMED__DATAROOT` (overridden by `--data-root <path>`; defaults to `/var/lib/aimed` on Linux, `C:\ProgramData\AiMedical` on Windows, or `./data` in dev — always outside the git working tree)
   - `COPILOT_TELEMETRY_DISABLED=true`
   - **LLM Inference Backend (`ADR-008` & `ADR-010`):**
     - **GitHub Copilot (default):** `AIMED__INFERENCE__MODE=copilot` (`AIMED__INFERENCE__ALLOWLOOPBACKHTTP=false`)
     - **OpenAI-Compatible (OpenAI, LiteLLM, vLLM, OpenRouter; or local Ollama / Foundry Local):** `AIMED__INFERENCE__MODE=openai_compatible`, `AIMED__INFERENCE__BASEURL=https://vllm.internal.example/v1` (all non-loopback endpoints **must** use `https://` with `AIMED__INFERENCE__ALLOWLOOPBACKHTTP=false`; co-located loopback endpoints such as `http://127.0.0.1:11434/v1/` require explicit `AIMED__INFERENCE__ALLOWLOOPBACKHTTP=true` and `AIMED__INFERENCE__AUTH=none`), `AIMED__INFERENCE__MODEL=<primary>`, `AIMED__INFERENCE__VERIFIERMODEL=<verifier>`, `AIMED__INFERENCE__WIREAPI=responses` (`responses` | `completions`), `AIMED__INFERENCE__AUTH=api_key` (`api_key` | `none`)
     - **Azure AI Foundry (keyless Entra ID recommended):** `AIMED__INFERENCE__MODE=azure_foundry`, `AIMED__INFERENCE__ALLOWLOOPBACKHTTP=false`, `AIMED__INFERENCE__BASEURL=https://<resource>.openai.azure.com/openai/v1/` (or `https://<host>/models` -> `Type = "openai"`; or `https://<host>/api/projects/<project>` / `https://<resource>.openai.azure.com` -> `Type = "azure"`), `AIMED__INFERENCE__MODEL=<primary-deployment>`, `AIMED__INFERENCE__VERIFIERMODEL=<verifier-deployment>`, `AIMED__INFERENCE__WIREAPI=responses`, `AIMED__INFERENCE__AUTH=entra_id`, and `AZURE_TOKEN_CREDENTIALS=dev` (local) or `prod` (host Managed Identity)
     - **Zero-Data-Retention (ZDR) & PII Scrubbing (External Endpoints):** For any external `openai_compatible` or `azure_foundry` endpoint, enable **Zero-Data-Retention (ZDR)** (disable provider prompt/completion logging, abuse-monitoring retention, and training reuse). `AiMedical.Harness` scrubs direct PII identifiers (patient names, exact DOBs, national IDs, addresses, contact details) before prompt dispatch, and public biomedical grounding APIs receive zero PHI.
2. Run operational readiness validation and manage accounts via `aimed` (`AiMedical.Cli`):
   ```powershell
   # Validate SQLCipher vaults, OS ACLs, root keyring, Copilot SDK, inference backend auth/reachability, and Bot API Topics mode
   dotnet run --project src/AiMedical.Cli -- doctor

   # Provision encrypted vault + pending_onboarding account + single-use deep link (TTL 5..1440 min)
   dotnet run --project src/AiMedical.Cli -- user create --display-name "Alex" --ttl-minutes 30

   # Inspect accounts (pending_onboarding | active | suspended | revoked)
   dotnet run --project src/AiMedical.Cli -- user list --status pending_onboarding

   # Rotate an expired or group-burned invite, or revoke access
   dotnet run --project src/AiMedical.Cli -- invite regenerate --user-id 01937b6c-8e4f-7a12-90b3-c4d5e6f70819 --ttl-minutes 30
   dotnet run --project src/AiMedical.Cli -- user revoke --user-id 01937b6c-8e4f-7a12-90b3-c4d5e6f70819 --reason "Device replaced"
   ```
3. Start `AiMedical.Bot.Host`, open the single-use `https://t.me/<bot>?start=<token>` link in a **1:1 private Telegram chat** on your phone, and complete the onboarding wizard to create your primary `self` patient profile (`message_thread_id = 0`, `topic_purpose = 'clinical'`) and flip the account to `'active'`.
4. *(Optional — Personal Trainer Topic)* Run `/trainer start` in any patient's Topic to create/focus a dedicated `🏋️ Personal Trainer — <PatientName>` Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`, even for `self`), configure goals via `/trainer goal`, generate medically safe workouts via `/trainer routine`, log sets in plain text (e.g., *"did 3 sets of 10 reps of romanian dead lift 80kg"*), and view in-memory progression charts with `/trainer progress`. Upload clinical PDFs/images only in that patient's Clinical Topic (trainer Topics refuse clinical document ingestion).

---

## Production Linux Install, `--data-root` & Atomic Updates

Both `AiMedical.Bot.Host` and `aimed` resolve `{DataRoot}` in order: **`--data-root <path>` > `AIMED__DATAROOT` (`/etc/aimed/aimed.env`) > platform default** (`/var/lib/aimed` on Linux, `%ProgramData%\AiMedical` on Windows, `./data` in dev). Pointing `--data-root` at an external or persistent mount (such as `/mnt/vault/aimed`, paired with your backed-up `systemd-creds` vault root key) keeps `control.db`, Forum Topic routes, and all SQLCipher `medical.db` + `blobs/*.enc` vaults intact across full OS reinstalls.

### 1. Install from a GitHub Release Archive (`linux-x64` / `linux-arm64`)

```bash
# Download release bundle, installer, and checksums from GitHub Releases and verify SHA-256 integrity
VERSION="v1.0.0"
RID="linux-x64"   # or linux-arm64
REPO="<owner>/ai-medical"
curl -fsSLO "https://github.com/${REPO}/releases/download/${VERSION}/aimed-${VERSION}-${RID}.tar.gz"
curl -fsSLO "https://github.com/${REPO}/releases/download/${VERSION}/install-or-update.sh"
curl -fsSLO "https://github.com/${REPO}/releases/download/${VERSION}/SHA256SUMS.txt"
sha256sum --check --ignore-missing SHA256SUMS.txt

# Install into /opt/aimed/releases/${VERSION} -> /opt/aimed/current with persistent --data-root /mnt/vault/aimed
# Provisions system user `aimed-svc` (UMask=0077, 0700/0600 ACLs), /etc/aimed/aimed.env,
# /usr/local/bin/aimed wrapper, and hardened systemd `aimed-bot.service` (+ ReadWritePaths drop-in)
chmod +x install-or-update.sh
sudo ./install-or-update.sh --archive "./aimed-${VERSION}-${RID}.tar.gz" --checksums ./SHA256SUMS.txt --data-root /mnt/vault/aimed

# Populate TELEGRAM__BOTTOKEN, TELEGRAM__BOTUSERNAME, and AIMED__INFERENCE__* in /etc/aimed/aimed.env (0600), then start:
sudo systemctl start aimed-bot.service
```

### 2. Provision & Manage Users Directly with `aimed`

`/usr/local/bin/aimed` (`deploy/linux/aimed-launcher.sh`) re-executes via `sudo -H -u aimed-svc`, loads `/etc/aimed/aimed.env`, and invokes `/opt/aimed/current/bin/aimed "$@"`, preserving strict `0700`/`0600` owner-only vault ACLs while SQLite WAL mode safely coordinates concurrent daemon + CLI access:

```bash
aimed doctor
aimed user create --display-name "Alex"
aimed user list
```

### 3. Zero-Data-Loss Updates & Instant Symlink Rollback

Upgrades verify `SHA256SUMS.txt`, unpack into `/opt/aimed/releases/<version>/`, atomically flip `/opt/aimed/current`, restart `aimed-bot.service` (applying forward-only idempotent SQLCipher schema migrations without touching `/mnt/vault/aimed`), and retain the previous 2 releases:

```bash
# Atomic zero-data-loss upgrade to a new GitHub Release (preserves /etc/aimed/aimed.env & /mnt/vault/aimed)
sudo /opt/aimed/current/deploy/linux/install-or-update.sh --version v1.1.0

# Instant symlink rollback to a retained prior release
sudo /opt/aimed/current/deploy/linux/install-or-update.sh --rollback v1.0.0
```

---

## Specifications (`specs/`)

Detailed architecture and subsystem contracts live in [`specs/`](./specs/) (reconciled under **ADR-007**, **ADR-008**, **ADR-009**, **ADR-010**, and **ADR-011**):

- [`specs/00-overview-and-architecture.md`](./specs/00-overview-and-architecture.md) — System goals/non-goals, zero-inbound home-server topology, `.NET 10` assembly + `System.CommandLine` (`3.0.0`) DAG, `--data-root` precedence, production Linux `/opt/aimed/current` release layout, and shared `AiMedical.Domain` boundary contracts.
- [`specs/01-onboarding-auth-and-isolation.md`](./specs/01-onboarding-auth-and-isolation.md) — STRIDE threat model, CSPRNG `/start <token>` `BLOB(32)` `FixedTimeEquals` verification, non-private leak burn, SQLCipher/AEAD encryption, `aimed-svc` `0700`/`0600` ACLs + `systemd` sandboxing, and PHI egress sanitization.
- [`specs/02-data-model-dependants-and-clinical-engine.md`](./specs/02-data-model-dependants-and-clinical-engine.md) — `control.db` (`topic_patient_routes`) and per-user `medical.db` schemas, composite-FK patient isolation, hard PDF DOB mismatch guard, and deterministic `AiMedical.ClinicalEngine` calculators.
- [`specs/03-multi-specialist-harness-and-grounding.md`](./specs/03-multi-specialist-harness-and-grounding.md) — `Microsoft.Copilot.SDK` v2 in `CopilotClientMode.Empty`, pluggable inference providers, MARC & Personal Trainer specialists, 4-layer biomedical grounding, language mirroring, and `OnAgentStop` entailment/safety verification.
- [`specs/04-telegram-bot-and-cli-contracts.md`](./specs/04-telegram-bot-and-cli-contracts.md) — Canonical `aimed` CLI grammar, `LlmInferenceOptions` & `aimed doctor` checks, `AiMedical.Bot.Host` long-polling resiliency, `/start` onboarding wizard, Bot API 9.4 Clinical & Personal Trainer (`/trainer`) Forum Topics, `OnElicitationRequest` inline wizards, encrypted blob streaming, and in-memory PNG charting.
- [`specs/05-testing-and-clinical-evaluation.md`](./specs/05-testing-and-clinical-evaluation.md) — `Microsoft.Testing.Platform` + `xunit.v3` test pyramid, `NetArchTest` fitness gates, security isolation tests, and clinical safety evaluation suite.
- [`specs/06-roadmap-and-work-breakdown.md`](./specs/06-roadmap-and-work-breakdown.md) — Phased implementation sequence, dependency graph, Squad ownership, and acceptance criteria (including `--data-root` binding and `release.yml` + `install-or-update.sh` packaging gates).

---

## Squad Workflow

Engineering in this repository is coordinated through **Squad** (see [`.squad/decisions.md`](./.squad/decisions.md)):

```powershell
copilot --agent squad
```

All domain specs, architecture boundaries, C# implementation, and validation suites are authored and reviewed by dedicated Squad specialist agents with traceable decision records in `.squad/`.

---

## PHI & Security Guardrails

- **Zero PHI in Git:** Never place or stage real medical PDFs (`*.pdf`), SQLCipher/SQLite databases (`*.db`, `*.db-wal`, `*.db-shm`), `.env` files, national IDs, or Telegram/API tokens in git. Pre-commit hooks (`.githooks/pre-commit`), `.gitignore`, `.gitleaks.toml`, and `./eng/scripts/verify-repo-guards.ps1` block accidental commits.
- **Encrypted Vaults & Ephemeral Charts:** `control.db` and per-user `medical.db` are encrypted at rest with SQLCipher (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`); uploaded source documents exist on disk only as AES-256-GCM `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`; longitudinal PNG charts are rendered strictly in-memory.
- **Sandboxed AI Runtime:** `Microsoft.Copilot.SDK` runs exclusively in `CopilotClientMode.Empty` with `COPILOT_TELEMETRY_DISABLED=true`; clinical scope (`IPatientClinicalScope`) and read-only trainer safety scope (`ITrainerPatientScope`) are injected server-side from verified `control.db.topic_patient_routes` bindings, never chosen by the model.
- **Deterministic Clinical & Training Math:** `AiMedical.ClinicalEngine` has zero LLM/SDK/IO references (enforced by `AiMedical.Architecture.Tests`) and bans `System.Random` and ambient `DateTime`/`DateTimeOffset` clocks.
