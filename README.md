# ai-medical

Privacy-first personal and household medical intelligence assistant built on **.NET 10**, **`Microsoft.Copilot.SDK` v2**, **SQLCipher**, and **Telegram Bot API 9.4**, engineered to run on a private home server behind NAT with **zero public inbound ports**.

---

## Architecture Overview

```text
Mobile Telegram Client (Private Chat + Bot API 9.4 Forum Topics)
        │  ▲
        │  │  Outbound HTTPS (443) Long-Polling ONLY — Zero Inbound Ports / Zero Mini Apps
        ▼  │
┌─────────────────────────────────────────────────────────────────────────────────────────┐
│ Home Server (.NET 10 — DataRoot: /srv/aimed or C:\ProgramData\AiMedical)                │
│                                                                                         │
│  AiMedical.Cli (`aimed`) ──► AiMedical.Storage ──► {DataRoot}/control.db (SQLCipher)    │
│                                                                                         │
│  AiMedical.Bot.Host ──────► Allowlist Gate + Topic Router (control.db.topic_patient_routes)
│        │                                                                                │
│        ├──► AiMedical.Storage (depends ONLY on Domain)                                  │
│        │      ├──► {DataRoot}/control.db (BLOB(32) SHA-256 invites, bindings, routes)   │
│        │      └──► {DataRoot}/users/{user_id}/medical.db (SQLCipher) + blobs/{id}.enc   │
│        │                                                                                │
│        └──► AiMedical.Harness (depends ONLY on Domain, ClinicalEngine, Grounding)       │
│               ├──► Microsoft.Copilot.SDK v2 (CopilotClientMode.Empty + OnAgentStop)     │
│               ├──► AiMedical.ClinicalEngine (100% Deterministic, LLM-Free C# Math)      │
│               └──► AiMedical.Grounding (PHI-Free MedlinePlus, StatPearls, Guidelines)   │
└─────────────────────────────────────────────────────────────────────────────────────────┘
```

### Core Architectural Decisions

- **Zero-Inbound-Port Topology (ADR-001):** Pure outbound HTTPS long-polling worker (`AiMedical.Bot.Host`); operates from corporate-managed mobile devices without VPNs, tunnels, webhooks, or cloud Mini Apps.
- **Offline CLI Onboarding, SQLCipher Vaults & Leak Protection (ADR-002 & ADR-007):** `aimed user create` creates `{DataRoot}/users/{user_id}/` and `{DataRoot}/users/{user_id}/blobs/` (using lowercase 36-char **UUIDv7** identifiers via `Guid.CreateVersion7().ToString("D")`), initializes the SQLCipher-encrypted `medical.db` schema (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`), and records `accounts` (`'pending_onboarding'`) + `onboarding_invites` (`token_sha256 BLOB(32)` verified via `CryptographicOperations.FixedTimeEquals`) in `control.db`. The primary `self` row in `medical.db.patients` (`date_of_birth` and `sex_at_birth` `NOT NULL`) is inserted only when the user completes the `/start <token>` onboarding wizard in Telegram (flipping `accounts.status` to `'active'`). Non-private chat updates emit **zero bot reply** (silent drop) and atomically burn any unconsumed `/start <token>` as `'revoked_leaked_in_group'` in `control.db` (`security_audit_events`).
- **Household Dependants & Hard DOB Mismatch Guard via Private-Chat Topics (ADR-003 & ADR-007):** Each patient (`self` + children/dependants) maps `1:1` to a Telegram Private-Chat Forum Topic routed solely through `control.db.topic_patient_routes` (`(telegram_chat_id, message_thread_id) -> patient_id` via `createForumTopic`), isolating `CopilotSession` memory and server-injected `IPatientClinicalScope` / `PatientExecutionScope`. An explicit PDF `DateOfBirth` conflict against the active Topic's `Patient.DateOfBirth` **hard-blocks** import into the active patient (no `"Import Anyway"` override) and offers only `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`. Pediatric mode (`Age < 18`) automatically enforces pediatric reference intervals, Bedside Schwartz eGFR, WHO/CDC growth Z-scores, and `mg/kg` bounds.
- **Multi-Specialist Harness & 4-Layer Medical Grounding (ADR-004):** Runs `Microsoft.Copilot.SDK` v2 in `CopilotClientMode.Empty` (all shell/filesystem tools disabled) backed by (1) deterministic C# clinical math + LOINC/RxNorm/UCUM normalization, (2) consensus biomedical retrieval (`EvidenceChunk`), (3) strict `ResponseSchema` citation IDs (`GroundedClinicalAdviceDto`), and (4) an independent `OnAgentStop` entailment and emergency red-flag verifier (`EntailmentVerdictDto`).
- **Multilingual Clinical Ingestion & Language Mirroring (ADR-005):** Parses multilingual lab PDFs (e.g., Czech, Russian, English), executes ontology/evidence retrieval in canonical English/LOINC/RxNorm, renders longitudinal PNG trend charts strictly in-memory, and responds in the exact language spoken by the user.

### Solution Layout & Strict Dependency DAG (`AiMedical.slnx`)

Per **ADR-007**, `AiMedical.Architecture.Tests` enforces the exact unidirectional project reference DAG below (`Harness` **never** references `Storage`; `Storage` references **only** `Domain`):

| Project | Allowed Project References | Responsibility |
|---|---|---|
| `src/AiMedical.Domain` | *(none)* | Lowercase 36-char UUIDv7 IDs, clinical value objects, repository/cache port interfaces, and shared contracts (`IPatientClinicalScope` / `PatientExecutionScope`, `GroundedClinicalAdviceDto`, `EvidenceChunk`, `EntailmentVerdictDto`). |
| `src/AiMedical.ClinicalEngine` | `Domain` | Pure, deterministic, **LLM-free** C# unit conversion (UCUM/LOINC), CKD-EPI / Bedside Schwartz eGFR, BMI/growth Z-scores, reference intervals, `mg/kg` bounds, and PDF Name+DOB matching. |
| `src/AiMedical.Grounding` | `Domain` | Read-only, PHI-free medical evidence connectors (MedlinePlus Connect, NCBI StatPearls, Practice Guidelines/PubMed, OpenFDA/DailyMed). |
| `src/AiMedical.Storage` | `Domain` | SQLCipher WAL repositories (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`) for `control.db` and per-user `medical.db`, AES-256-GCM `{blob_id}.enc` vault, provisioning, and in-memory PNG chart rendering. |
| `src/AiMedical.Harness` | `Domain`, `ClinicalEngine`, `Grounding` | `Microsoft.Copilot.SDK` v2 multi-specialist orchestration in `CopilotClientMode.Empty`, closure-bound `IPatientClinicalScope` tools, `ResponseSchema` citation enforcement, and `OnAgentStop` verifier. **Zero reference to `Storage`.** |
| `src/AiMedical.Bot.Host` | `Domain`, `Harness`, `Storage` | `.NET 10` `BackgroundService` Telegram long-polling composition root, allowlist/group-leak gate, Topic router, `OnElicitationRequest` inline-wizard bridge, and PDF mismatch workflow. |
| `src/AiMedical.Cli` | `Domain`, `Storage` | Local operator CLI (`AssemblyName=aimed`) for user vault provisioning, invite rotation, revocation, and `doctor` operational validation. Only `AiMedical.Cli` may reference `System.Console`. |
| `tests/AiMedical.Architecture.Tests` | All `src/` projects | `NetArchTest` rules enforcing the exact project DAG, banned API boundaries, tool-schema isolation, and keeping `AiMedical.ClinicalEngine` strictly LLM- and IO-free. |
| `tests/AiMedical.UnitTests` | All `src/` projects | Deterministic `xunit.v3` (`Microsoft.Testing.Platform`) unit and integration validation tests across clinical math, SQLCipher storage, harness, and bot/CLI contracts. |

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
   - `AIMED__DATAROOT` (e.g., `/srv/aimed` on Linux or `C:\ProgramData\AiMedical` on Windows — always outside the git working tree)
   - `COPILOT_TELEMETRY_DISABLED=true`
2. Run operational readiness validation and manage accounts via `aimed` (`AiMedical.Cli`):
   ```powershell
   # Validate SQLCipher vaults, OS ACLs, root keyring, Copilot SDK, and Bot API Topics mode
   dotnet run --project src/AiMedical.Cli -- doctor

   # Provision encrypted vault + pending_onboarding account + single-use deep link (TTL 5..1440 min)
   dotnet run --project src/AiMedical.Cli -- user create --display-name "Alex" --ttl-minutes 30

   # Inspect accounts (pending_onboarding | active | suspended | revoked)
   dotnet run --project src/AiMedical.Cli -- user list --status pending_onboarding

   # Rotate an expired or group-burned invite, or revoke access
   dotnet run --project src/AiMedical.Cli -- invite regenerate --user-id 01937b6c-8e4f-7a12-90b3-c4d5e6f70819 --ttl-minutes 30
   dotnet run --project src/AiMedical.Cli -- user revoke --user-id 01937b6c-8e4f-7a12-90b3-c4d5e6f70819 --reason "Device replaced"
   ```
3. Start `AiMedical.Bot.Host`, open the single-use `https://t.me/<bot>?start=<token>` link in a **1:1 private Telegram chat** on your phone, and complete the onboarding wizard to create your primary `self` patient profile and flip the account to `'active'`.

---

## Specifications (`specs/`)

Detailed architecture and subsystem contracts live in [`specs/`](./specs/) (reconciled under **ADR-007**):

- [`specs/00-overview-and-architecture.md`](./specs/00-overview-and-architecture.md) — System goals/non-goals, zero-inbound home-server topology, `.NET 10` assembly DAG, and shared `AiMedical.Domain` boundary contracts.
- [`specs/01-onboarding-auth-and-isolation.md`](./specs/01-onboarding-auth-and-isolation.md) — STRIDE threat model, CSPRNG `/start <token>` `BLOB(32)` `FixedTimeEquals` verification, non-private leak burn, SQLCipher/AEAD encryption, OS ACLs, and PHI egress sanitization.
- [`specs/02-data-model-dependants-and-clinical-engine.md`](./specs/02-data-model-dependants-and-clinical-engine.md) — `control.db` (`topic_patient_routes`) and per-user `medical.db` schemas, composite-FK patient isolation, hard PDF DOB mismatch guard, and deterministic `AiMedical.ClinicalEngine` calculators.
- [`specs/03-multi-specialist-harness-and-grounding.md`](./specs/03-multi-specialist-harness-and-grounding.md) — `Microsoft.Copilot.SDK` v2 in `CopilotClientMode.Empty`, MARC specialists, 4-layer biomedical grounding, language mirroring, and `OnAgentStop` entailment/safety verification.
- [`specs/04-telegram-bot-and-cli-contracts.md`](./specs/04-telegram-bot-and-cli-contracts.md) — Canonical `aimed` CLI grammar & exit codes, `AiMedical.Bot.Host` long-polling resiliency, `/start` onboarding wizard, Bot API 9.4 Private-Chat Forum Topics, `OnElicitationRequest` inline wizards, encrypted blob streaming, and in-memory PNG charting.
- [`specs/05-testing-and-clinical-evaluation.md`](./specs/05-testing-and-clinical-evaluation.md) — `Microsoft.Testing.Platform` + `xunit.v3` test pyramid, `NetArchTest` fitness gates, security isolation tests, and clinical safety evaluation suite.
- [`specs/06-roadmap-and-work-breakdown.md`](./specs/06-roadmap-and-work-breakdown.md) — Phased implementation sequence, dependency graph, Squad ownership, and acceptance criteria.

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
- **Sandboxed AI Runtime:** `Microsoft.Copilot.SDK` runs exclusively in `CopilotClientMode.Empty` with `COPILOT_TELEMETRY_DISABLED=true`; patient scope (`IPatientClinicalScope`) is injected server-side from verified `control.db.topic_patient_routes` bindings, never chosen by the model.
- **Deterministic Clinical Math:** `AiMedical.ClinicalEngine` has zero LLM/SDK/IO references (enforced by `AiMedical.Architecture.Tests`) and bans `System.Random` and ambient `DateTime`/`DateTimeOffset` clocks.
