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

## Governance

- All meaningful changes require team consensus
- Document architectural decisions here
- Keep history focused on work, decisions focused on direction
