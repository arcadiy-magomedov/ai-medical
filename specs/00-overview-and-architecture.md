# 00 — System Overview & Architecture

- **Document ID:** `SPEC-00`
- **Author:** `lead` (Technical Lead) · **Revised:** `docs` (ADR-007 Canonical Alignment)
- **Status:** Approved Baseline
- **Last Updated:** `2026-11-30`
- **Governing ADRs:** ADR-001, ADR-002, ADR-003, ADR-004, ADR-005, ADR-006, ADR-007 (`.squad/decisions.md`)

---

## 1. Specification Suite Index (`00`–`06`)

All architectural, clinical, security, and implementation specifications live under `specs/`. Every production change must conform to the contracts and guardrails defined across this 7-part suite:

| Spec | File | Title & Domain Scope | Accountable Squad Owner(s) | Governing ADRs |
| :--- | :--- | :--- | :--- | :--- |
| **`00`** | [`specs/00-overview-and-architecture.md`](./00-overview-and-architecture.md) | **System Overview & Architecture** — System goals/non-goals, zero-inbound home-server topology, `.NET 10` Clean Architecture assembly map (`AiMedical.slnx`), exact `.csproj` dependency DAG, encrypted vault layout, `aimed` CLI overview, data-flow diagrams, and shared `AiMedical.Domain` contracts. | `lead`, `docs` | ADR-001..007 |
| **`01`** | [`specs/01-onboarding-auth-and-isolation.md`](./01-onboarding-auth-and-isolation.md) | **Onboarding, Auth, Threat Model & PHI Isolation** — Threat model, single-use CSPRNG deep-link invites (`token_sha256` 32-byte `BLOB` + constant-time check + TTL in `control.db`), silent Telegram allowlist gate, silent burn of group-leaked tokens, SQLCipher + AES-256-GCM vault isolation, PHI egress firewall, and Git/secret guardrails. | `security` | ADR-001, ADR-002, ADR-006, ADR-007 |
| **`02`** | [`specs/02-data-model-dependants-and-clinical-engine.md`](./02-data-model-dependants-and-clinical-engine.md) | **SQLite Vaults, Dependants & Deterministic Clinical Engine** — `control.db` and per-user SQLCipher `medical.db` schemas (UUIDv7 IDs), AES-256-GCM `{blob_id}.enc` store, multilingual (CS/RU/EN) PDF ingestion, hard DOB mismatch guard, 100% LLM-free `AiMedical.ClinicalEngine` adult/pediatric calculators, and in-memory PNG trend charts. | `data`, `backend`, `Fact Checker` | ADR-002, ADR-003, ADR-004, ADR-005, ADR-006, ADR-007 |
| **`03`** | [`specs/03-multi-specialist-harness-and-grounding.md`](./03-multi-specialist-harness-and-grounding.md) | **Multi-Specialist Copilot SDK Harness, 4-Layer Grounding & Multilingual** — Read-only PHI-free biomedical connectors (`AiMedical.Grounding`, `EvidenceChunk`), `Microsoft.Copilot.SDK` v2 in `CopilotClientMode.Empty` (`AiMedical.Harness`), MARC specialists, `GroundedClinicalAdviceDto` citations, `OnAgentStop` cross-model entailment gate (`EntailmentVerdictDto`), and per-turn language mirroring. | `ai`, `Rai`, `Fact Checker` | ADR-004, ADR-005, ADR-007 |
| **`04`** | [`specs/04-telegram-bot-and-cli-contracts.md`](./04-telegram-bot-and-cli-contracts.md) | **Telegram Bot UX, Forum Topics & `aimed` CLI Contracts** — Outbound HTTPS long-polling worker (`AiMedical.Bot.Host`), `/start <token>` onboarding wizard, Bot API 9.4 Private-Chat Forum Topics (`control.db.topic_patient_routes`), dependant UX, and canonical `aimed` offline host CLI grammar (`AiMedical.Cli`). | `backend`, `Rai` | ADR-001, ADR-002, ADR-003, ADR-005, ADR-007 |
| **`05`** | [`specs/05-testing-and-clinical-evaluation.md`](./05-testing-and-clinical-evaluation.md) | **Testing Pyramid, Security Negative Tests & Synthetic Clinical Evaluation** — `Microsoft.Testing.Platform` + `xUnit v3` test pyramid (`AiMedical.Architecture.Tests`, `AiMedical.UnitTests`), `NetArchTest` DAG & banned-symbol enforcement, security negative/isolation suites, and synthetic multilingual clinical evaluation benchmarks. | `tester`, `Rai`, `Fact Checker` | ADR-003, ADR-004, ADR-005, ADR-006, ADR-007 |
| **`06`** | [`specs/06-roadmap-and-work-breakdown.md`](./06-roadmap-and-work-breakdown.md) | **Phased Implementation Roadmap & Squad Work Breakdown** — Five-phase execution sequence, cross-phase dependency graph, work-item mapping across Squad owners (`data`, `backend`, `security`, `ai`, `tester`, `reviewer`, `Rai`, `Fact Checker`), and verifiable acceptance criteria. | `lead`, `docs` | ADR-001..007 |

---

## 2. Purpose, System Goals & Explicit Non-Goals

### 2.1 Mission Statement

`ai-medical` is a private, self-hosted, family-aware **informational clinical decision support and personal health record (PHR) synthesis system**. It enables an allowlisted household user on a locked-down mobile device to organize multilingual lab reports and clinical records for themselves and their dependants, compute deterministic biomarker trends and pediatric/adult clinical metrics, retrieve peer-reviewed consensus medical evidence, and prepare structured, cited questions for licensed clinicians.

### 2.2 Core System Goals

1. **Zero-Inbound-Port Home-Server Privacy (ADR-001):** Run behind residential NAT or ISP CGNAT with zero open inbound ports, zero public webhooks, zero reverse tunnels, and zero cloud-hosted Mini Apps. Operate smoothly from a corporate-managed smartphone where MDM policy forbids third-party VPN clients (`WireGuard`, `Tailscale`, etc.) by relying strictly on standard Telegram client connectivity.
2. **Offline Admin Onboarding & Physical Vault Isolation (ADR-002, ADR-007):** Provision users exclusively via a local host CLI (`aimed`) that creates an isolated per-user directory (`{DataRoot}/users/{user_id}/` and `blobs/`), initializes a dedicated SQLCipher database (`medical.db`), and issues a single-use CSPRNG deep-link (`https://t.me/<bot>?start=<token>`) stored only as a 32-byte `SHA-256` `BLOB` (`token_sha256`, verified via `CryptographicOperations.FixedTimeEquals`) + expiration TTL in `control.db`. Silently drop all traffic from non-allowlisted Telegram users or non-private chats (burning any group-leaked `/start <token>` invite silently).
3. **Household Dependant & Pediatric Isolation (ADR-003, ADR-007):** Map each household member (`self` + children/dependants) 1:1 to a dedicated Telegram Private-Chat Forum Topic (`(chat_id, message_thread_id) -> patient_id` stored solely in `control.db.topic_patient_routes` via Bot API 9.4 `createForumTopic`). Guarantee separate `CopilotSession` state, server-injected `IPatientClinicalScope` / `PatientExecutionScope` tool closures, a hard PDF `DateOfBirth` mismatch block, and automatic `DateOfBirth`-driven pediatric vs. adult clinical evaluation.
4. **Deterministic Math + 4-Layer Grounded Multi-Specialist AI (ADR-004, ADR-007):** Forbid LLMs from performing unit conversions, age calculations, reference-interval comparisons, eGFR/BMI calculations, or `mg/kg` dosing math—all math lives in deterministic C# (`AiMedical.ClinicalEngine`). Orchestrate MARC-style specialists in `Microsoft.Copilot.SDK` v2 (`CopilotClientMode.Empty`) backed by read-only consensus biomedical APIs (`EvidenceChunk`), strict `GroundedClinicalAdviceDto` `ResponseSchema` citation IDs, and an independent `OnAgentStop` cross-model entailment and emergency red-flag verifier (`EntailmentVerdictDto`).
5. **Multilingual Clinical Bridge (ADR-005):** Seamlessly ingest multilingual PDFs (e.g., Czech, Russian, English lab panels), normalize extracted analytes and drugs to canonical English + LOINC/RxNorm/UCUM for deterministic math and maximum literature retrieval recall, and mirror the user's active conversation language in every outgoing response, button, and safety disclaimer.
6. **Zero-Compromise `.NET 10` Engineering & PHI Hygiene (ADR-006, ADR-007):** Enforce `net10.0`, `TreatWarningsAsErrors`, `AnalysisLevel=latest-all`, Central Package Management (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher` pinned in `Directory.Packages.props`) with `NuGetAudit` (`low`/`all`), `BannedApiAnalyzers` (banning `System.Random`, ambient `DateTime.Now/UtcNow/Today` & `DateTimeOffset.Now/UtcNow`, and `System.Diagnostics.Process` across all `src/`, plus `System.Console` across all `src/` except `AiMedical.Cli`), `NetArchTest` assembly isolation tests, and pre-commit `.gitleaks.toml` / `.gitignore` blocks preventing any `.pdf`, `.db`, national ID, or secret from entering Git.

### 2.3 Explicit Non-Goals & Clinical Safety Boundaries

- **NOT an Autonomous Medical Device (Non-SaMD):** `ai-medical` is **strictly informational clinical decision support**, NOT a regulated diagnostic or therapeutic medical device. It never issues definitive diagnoses, writes prescriptions, initiates/discontinues/titrates prescription regimens, or substitutes for evaluation by a qualified physician.
- **NOT an Emergency Dispatch Service:** The system does not monitor continuous physiological telemetry or contact emergency medical services (EMS). When acute red-flag symptoms or critical panic laboratory values are detected, deterministic and `OnAgentStop` safety gates override conversational exploration and display immediate local emergency instructions (e.g., `112` / `155` / `911`).
- **NO Public Endpoints, Cloud Sync, or Multi-Tenant Web UI:** There is no Kestrel public HTTP listener, no browser portal, no Telegram Mini App (`WebAppInfo`), and no third-party cloud storage of patient vaults.
- **NO Group or Channel Bot Participation:** Non-private chat updates (`Chat.Type != ChatType.Private`) never receive a bot reply (silent drop). If a non-private message contains an unconsumed `/start <token>`, `control.db` atomically revokes that token (`revoked_leaked_in_group`) and appends a `security_audit_events` record before dropping the update.
- **NO Agent Shell, Filesystem, or Raw SQL Execution:** `Microsoft.Copilot.SDK` always runs in `CopilotClientMode.Empty`. Specialists have zero access to PowerShell/Bash, arbitrary host file paths, or unconstrained SQL queries.
- **NO PHI Egress to Public Medical APIs:** Outbound queries to NLM, NCBI, USPSTF, NICE, OpenFDA, and DailyMed carry only de-identified ontology codes (LOINC, RxCUI, MeSH) or canonical English clinical concepts—never patient names, DOBs, national IDs, or free-text narrative notes.

---

## 3. Deployment & Network Topology

### 3.1 Operational Constraints

1. **Home Server Behind NAT/CGNAT:** The `.NET 10` worker runs on a private residential server behind a consumer router and/or carrier-grade NAT. Inbound WAN TCP/UDP ports are 100% closed (`0` port forwards, UPnP disabled).
2. **Corporate-Phone Friendly (Zero VPN):** The user interacts from an enterprise MDM-enrolled mobile phone where installing personal VPN profiles (`Tailscale`, `WireGuard`, `OpenVPN`) or trusting private root CAs is prohibited, while standard Telegram mobile client traffic (`api.telegram.org`) is permitted.
3. **Outbound-Only HTTPS Egress:** All external communication originates from the home server over TLS 1.2+/1.3 TCP `443` toward three strictly partitioned trust zones.

### 3.2 Topology Diagram (ASCII)

```text
+-----------------------------------+
| Corporate / Personal Smartphone   |
| - Official Telegram App           |
| - No VPN client / No custom CA    |
| - Private Chat w/ Forum Topics:   |
|     [Topic 1: Self (Adult)]       |
|     [Topic 2: Child A (Pediatric)]|
+-----------------+-----------------+
                  | Standard Telegram MTProto / HTTPS (TCP 443)
                  v
       +----------+-----------+
       |   api.telegram.org   |
       |  (Bot API 9.4 Queue) |
       +----------+-----------+
                  ^
                  | Outbound-Only HTTPS Long-Polling (getUpdates / sendMessage / sendPhoto)
                  | ZERO Inbound Ports | ZERO Webhooks | ZERO Tunnels
==================|=========================================================================
HOME LAN / NAT    |   Firewall: INBOUND DROP ALL | OUTBOUND HTTPS 443 ALLOWLISTED
==================|=========================================================================
                  |
+-----------------+------------------------------------------------------------------------+
| Home Server Host (.NET 10 Runtime)                                                       |
|                                                                                          |
|  +---------------------------+      Local Admin TTY       +---------------------------+  |
|  | AiMedical.Cli (`aimed`)   |<-------------------------->| Host Administrator        |  |
|  | Offline Provisioning CLI  |                            +---------------------------+  |
|  +-------------+-------------+                                                           |
|                | Writes token_sha256 BLOB + TTL & SQLCipher Vault Dir                    |
|                v                                                                         |
|  +---------------------------+     +--------------------------------------------------+  |
|  | {DataRoot}/control.db     |     | {DataRoot}/users/{user_id}/                      |  |
|  | - accounts & allowlist    |     | - medical.db (Per-User SQLCipher Vault)          |  |
|  | - onboarding_invites      |     | - blobs/{blob_id}.enc (AES-256-GCM Uploads)      |  |
|  | - topic_patient_routes    |     | - [Longitudinal PNG charts rendered in-memory]   |  |
|  +-------------+-------------+     +------------------------+-------------------------+  |
|                ^                                            ^                            |
|                |                                            | IPatientClinicalScope      |
|  +-------------+--------------------------------------------+-------------------------+  |
|  | AiMedical.Bot.Host (BackgroundService Worker)                                      |  |
|  |  -> Allowlist Gate -> Topic Router -> Hard DOB Mismatch Guard -> AiMedical.Harness |  |
|  +----------------------------+------------------------------------+------------------+  |
+-------------------------------|------------------------------------|---------------------+
                                |                                    |
     Zone B: Outbound HTTPS 443 |         Zone C: Outbound HTTPS 443 | (100% PHI-Free Queries:
     (Scoped Clinical Context;  |         LOINC / RxNorm / English   |  Ontology Codes & Terms)
      Direct IDs Redacted)      v                                    v
             +------------------+------------------+  +--------------+---------------------+
             | Microsoft.Copilot.SDK v2 Runtime    |  | Public Read-Only Biomedical APIs   |
             | - CopilotClientMode.Empty           |  | - MedlinePlus Connect / NLM LOINC  |
             | - MARC Domain Specialists           |  | - NCBI StatPearls & PubMed         |
             | - Cross-Model OnAgentStop Verifier  |  | - USPSTF / NICE Guidelines         |
             +-------------------------------------+  | - OpenFDA / DailyMed / RxNorm      |
                                                      +------------------------------------+
```

### 3.3 Outbound Egress Trust Zones

| Zone | Destination Endpoints | Protocol & Direction | Payload Classification | Enforced Guardrails |
| :--- | :--- | :--- | :--- | :--- |
| **Zone A: User Channel** | `https://api.telegram.org` | Outbound HTTPS `443` (`getUpdates`, `createForumTopic`, `getFile`, `sendMessage`, `sendPhoto`) | User messages, uploaded PDFs, localized responses, in-memory longitudinal PNG chart streams | Silent allowlist drop on `(telegram_user_id, chat_id)`; `ChatType.Private` enforced (group-leaked `/start <token>` invites silently burned); `message_thread_id` bound via `control.db.topic_patient_routes`. |
| **Zone B: Agent Runtime** | `Microsoft.Copilot.SDK` v2 inference endpoint | Outbound HTTPS `443` | Structured `PatientId`-scoped clinical data, pre-extracted PDF text (stripped of national IDs/addresses), grounded `EvidenceChunk` snippets | `CopilotClientMode.Empty` (zero shell/FS tools); isolated `CopilotSession` per `(UserId, PatientId)`; cross-model `OnAgentStop` verifier (`EntailmentVerdictDto`). |
| **Zone C: Biomedical Knowledge** | `connect.medlineplus.gov`, `eutils.ncbi.nlm.nih.gov`, `rxnav.nlm.nih.gov`, `clinicaltables.nlm.nih.gov`, `api.fda.gov`, `dailymed.nlm.nih.gov`, USPSTF/NICE feeds | Outbound HTTPS `443` (`GET` only) | **Zero PHI** — Canonical LOINC codes, RxCUIs, UCUM units, MeSH/English disease or drug terms, coarse age bracket (`pediatric` / `adult`) | Outbound query sanitizer rejects requests containing digits matching DOB/ID patterns, non-ASCII personal names, or raw user prose. |

### 3.4 Host Storage Layout & Canonical `aimed` CLI

Example host `{DataRoot}` paths: `/srv/aimed` (Linux) or `C:\ProgramData\AiMedical` (Windows).

```text
{DataRoot}/                                 # e.g., /srv/aimed or C:\ProgramData\AiMedical
├── control.db                              # Global control plane: accounts ('pending_onboarding'|'active'|'suspended'|'revoked'),
│                                           # onboarding_invites (32-byte token_sha256 BLOB + TTL), allowlisted bindings,
│                                           # topic_patient_routes ((chat_id, message_thread_id) -> patient_id), security_audit_events
└── users/
    └── {user_id}/                          # Dedicated per-account directory (lowercase 36-char UUIDv7) with restrictive OS ACLs
        ├── medical.db                      # Dedicated SQLCipher household vault (patients, documents [quarantine|verified],
        │                                   # lab_observations, medications, clinical audit events)
        └── blobs/
            └── {blob_id}.enc               # AES-256-GCM encrypted raw uploaded files (quarantine vs verified tracked in medical.db)
```

- **Zero Unencrypted Raw Files or On-Disk Charts:** Uploaded documents exist on disk solely as AES-256-GCM encrypted `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` blobs; longitudinal PNG biomarker trend charts are rendered **strictly in-memory** (`ReadOnlyMemory<byte>`) and streamed directly to Telegram—never written unencrypted to disk.
- **Physical & Logical Isolation:** Separate `{DataRoot}/users/{user_id}/medical.db` SQLCipher vaults guarantee a SQL bug cannot leak data across user accounts, while `control.db.topic_patient_routes` + mandatory `PatientId` repository parameters and closure-bound `IPatientClinicalScope` / `PatientExecutionScope` tools isolate household dependants within an account.
- **Canonical `aimed` Host CLI Grammar (`AiMedical.Cli`, `AssemblyName=aimed`):**
  ```text
  aimed user create --display-name "<name>" [--ttl-minutes 30]
  aimed user list [--status <pending_onboarding|active|suspended|revoked>]
  aimed invite regenerate --user-id <uuid> [--ttl-minutes <int>]
  aimed user revoke --user-id <uuid> [--reason "<text>"]
  aimed doctor
  ```
  *(Default `--ttl-minutes` is `30`, valid range `5..1440`; `<uuid>` is a lowercase 36-char UUIDv7 `Guid.CreateVersion7().ToString("D")`.)*

---

## 4. `.NET 10` Clean Architecture Assembly Map (`AiMedical.slnx`)

### 4.1 Solution Inventory

**Only these nine assemblies exist in `AiMedical.slnx`** (ADR-007). Every assembly targets `net10.0` under `Directory.Build.props` (`Nullable=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-all`, `Deterministic=true`, `ManagePackageVersionsCentrally=true`, `NuGetAuditLevel=low`), with `Microsoft.Data.Sqlite.Core` and `SQLitePCLRaw.bundle_e_sqlcipher` pinned in `Directory.Packages.props`:

| Solution Folder | Project Path | Layer / Role | Exact `.csproj` Project References | Key Responsibilities & Constraints |
| :--- | :--- | :--- | :--- | :--- |
| `/src/` | `src/AiMedical.Domain` | **Core Domain** | *(None)* | Pure BCL domain entities, lowercase 36-char UUIDv7 IDs (`user_id`, `patient_id`, `invite_id`, `document_id`, `observation_id`), ontology value objects (`LoincCode`, `RxCui`, `UcumUnit`), shared contracts (`IPatientClinicalScope` / `PatientExecutionScope`, `GroundedClinicalAdviceDto`, `EvidenceChunk`, `EntailmentVerdictDto`), and repository/cache/charting port interfaces. Zero I/O, zero external NuGet coupling. |
| `/src/` | `src/AiMedical.ClinicalEngine` | **Deterministic Clinical Core** | `AiMedical.Domain` | **100% deterministic, stateless, and LLM-free.** `decimal`-based UCUM unit converters, `TimeProvider` + `DateOfBirth` exact age & pediatric/adult mode selector, 2021 CKD-EPI & Bedside Schwartz eGFR, BMI/growth percentiles, age/sex reference range & panic-value classifiers, longitudinal deltas, and `mg/kg` dosing bound math. |
| `/src/` | `src/AiMedical.Grounding` | **Biomedical Evidence Infrastructure** | `AiMedical.Domain` | Read-only HTTP connectors (`IHttpClientFactory` + `Microsoft.Extensions.Http.Resilience`), PHI-free query guard, LOINC/RxNorm lookup adapters, MedlinePlus Connect, StatPearls/PubMed guidelines, USPSTF/NICE, OpenFDA/DailyMed, and provenance-tagged `EvidenceChunk` retrieval. |
| `/src/` | `src/AiMedical.Storage` | **Persistence, Ingestion & Charting Infrastructure** | `AiMedical.Domain` | **References `AiMedical.Domain` ONLY (never `ClinicalEngine` or `Grounding`).** Implements `Domain` repository/cache/charting interfaces: `control.db` (`accounts`, `onboarding_invites` `token_sha256` BLOB, `topic_patient_routes`, `security_audit_events`), per-user SQLCipher `medical.db`, AES-256-GCM `{blob_id}.enc` blob store, multilingual PDF & Name+DOB extraction, local ontology synonym catalog, and **in-memory** longitudinal PNG chart rendering. |
| `/src/` | `src/AiMedical.Harness` | **Multi-Specialist AI Application Layer** | `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding` | **Never references `AiMedical.Storage` (wired via `Domain` interfaces in `Bot.Host`).** `Microsoft.Copilot.SDK` v2 orchestration in `CopilotClientMode.Empty`, per-`(UserId, PatientId)` `CopilotSession` registry, closure-bound `IPatientClinicalScope` / `PatientExecutionScope` domain tools, MARC specialists, ADR-005 language mirroring, `GroundedClinicalAdviceDto` `ResponseSchema` citation enforcement, and `OnAgentStop` cross-model entailment & red-flag verifier (`EntailmentVerdictDto`). |
| `/src/` | `src/AiMedical.Bot.Host` | **Worker Composition Root** | `AiMedical.Domain`, `AiMedical.Harness`, `AiMedical.Storage` | `.NET 10` `BackgroundService` running outbound Telegram Bot API 9.4 long-polling, silent allowlist gate + group-leaked token burn, `/start <token>` onboarding wizard (inserting primary `self` row and activating account), Private-Chat Forum Topic lifecycle (`createForumTopic` + `control.db.topic_patient_routes`), hard DOB mismatch guard UX, and localized message + in-memory PNG chart delivery. |
| `/src/` | `src/AiMedical.Cli` | **Admin CLI Composition Root** | `AiMedical.Domain`, `AiMedical.Storage` | Offline host CLI (`AssemblyName=aimed`) for user vault provisioning (`aimed user create`), user listing (`aimed user list`), invite regeneration (`aimed invite regenerate`), account revocation (`aimed user revoke`), and host/vault readiness validation (`aimed doctor`). **Only `AiMedical.Cli` may use `System.Console`.** |
| `/tests/` | `tests/AiMedical.Architecture.Tests` | **Architectural Fitness Tests** | All `/src/` projects (inspection) | `NetArchTest` suite executed on `Microsoft.Testing.Platform` verifying the exact 9-assembly `.csproj` DAG, proving `Domain` and `ClinicalEngine` remain 100% free of LLM, HTTP, SQLite, and Telegram references, and auditing banned symbols and tool-scoping rules. |
| `/tests/` | `tests/AiMedical.UnitTests` | **Unit, Integration & Clinical Eval Suite** | All `/src/` projects | Deterministic calculator boundary tests (`FakeTimeProvider`), pediatric cutoff tests, `FixedTimeEquals` token redemption concurrency & group-leak burn tests, synthetic multilingual PDF fixtures, `EntailmentVerdictDto` gate tests, and end-to-end clinical safety evaluations. |

### 4.2 Assembly Dependency Graph (Mermaid)

```mermaid
graph TD
    subgraph Composition Roots
        BOT[AiMedical.Bot.Host<br/>Outbound Telegram Worker]
        CLI[AiMedical.Cli · AssemblyName=aimed<br/>Offline Admin CLI]
    end

    subgraph Application & AI Orchestration
        HAR[AiMedical.Harness<br/>Copilot SDK v2 · CopilotClientMode.Empty<br/>MARC Specialists + OnAgentStop Verifier]
    end

    subgraph Infrastructure Adapters
        STO[AiMedical.Storage<br/>control.db · SQLCipher medical.db<br/>blobs/{blob_id}.enc · In-Memory PNG Charts]
        GRD[AiMedical.Grounding<br/>PHI-Free Biomedical Connectors<br/>LOINC/RxNorm · NCBI · OpenFDA]
    end

    subgraph Pure Deterministic Core
        CE[AiMedical.ClinicalEngine<br/>100% Deterministic & LLM-Free<br/>UCUM · eGFR · Pediatric Mode · Dosing Math]
        DOM[AiMedical.Domain<br/>UUIDv7 IDs · Value Objects · Shared Contracts]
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
   - **Forbidden dependencies (enforced by `AiMedical.Architecture.Tests`):** `Microsoft.Copilot.*`, `Microsoft.Extensions.AI*`, `OpenAI*`, `Azure.AI.*`, `Telegram.Bot*`, `Microsoft.Data.Sqlite*`, `System.Net.Http*`, `System.IO.File*`.
   - **Precision & Determinism (enforced by `BannedApiAnalyzers` + code review):** Clinical thresholds, conversions, and `mg/kg` bounds use `decimal` (or explicitly documented IEEE-754 `Math.Pow` strictly inside published power equations like CKD-EPI, rounded deterministically to clinical significant figures). Ambient wall-clock properties and `System.Random` are compile-time errors (`RS0030`); callers pass explicit `DateOnly` observation dates or an injected `System.TimeProvider`.
2. **`AiMedical.Domain` Has Zero Outward Couplings:**
   - Contains no ORM attributes, no JSON transport SDK types, and no infrastructure exceptions.
3. **Exact `.csproj` Port Inversion (ADR-007):**
   - `AiMedical.Storage` references `AiMedical.Domain` **only**—never `AiMedical.ClinicalEngine` or `AiMedical.Grounding`.
   - `AiMedical.Harness` references `AiMedical.Domain`, `AiMedical.ClinicalEngine`, and `AiMedical.Grounding` **only**—never `AiMedical.Storage` or `Telegram.Bot`; repository/cache/charting ports declared in `AiMedical.Domain` are wired in `AiMedical.Bot.Host`.
   - `AiMedical.Bot.Host` references `AiMedical.Domain`, `AiMedical.Harness`, and `AiMedical.Storage`.
   - `AiMedical.Cli` (`AssemblyName=aimed`) references `AiMedical.Domain` and `AiMedical.Storage`.
4. **Static Analysis, Banned Symbols & SQLCipher Packages (`eng/`, `Directory.Packages.props`):**
   - Ban `System.Random` (forcing `RandomNumberGenerator`), `DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, and `System.Diagnostics.Process` across **all** `src/` projects.
   - Ban `System.Console` across **all** `src/` projects **except** `AiMedical.Cli`.
   - Pin `Microsoft.Data.Sqlite.Core` and `SQLitePCLRaw.bundle_e_sqlcipher` in `Directory.Packages.props`.

---

## 5. End-to-End Runtime Data Flows

### 5.1 Flow A — Offline Provisioning, `/start <token>` Onboarding Wizard & Topic Creation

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
    Bot->>Ctrl: Insert primary 'self' patient in medical.db.patients; set accounts.status='active'
    Bot->>TG: createForumTopic("Self — Primary") & insert control.db.topic_patient_routes
    Bot->>TG: Localized welcome + non-SaMD disclaimer + "Add Dependant" button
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

---

## 6. Cross-Agent Architectural Contracts (`AiMedical.Domain`)

To keep parallel implementation across `data`, `backend`, `security`, `ai`, `tester`, `Rai`, and `Fact Checker` friction-free, the following five boundary contracts in `AiMedical.Domain` are canonical (ADR-007) unless amended in `.squad/decisions.md`:

### 6.1 `IPatientClinicalScope` / `PatientExecutionScope` (Security & Routing -> Storage & Harness)
- Resolved **exclusively** inside `AiMedical.Bot.Host` middleware after passing the `control.db` allowlist gate (`accounts.status = 'active'`), resolving `(telegram_chat_id, message_thread_id) -> patient_id` in `control.db.topic_patient_routes`, and loading `Patient` demographics (`date_of_birth`, `sex_at_birth`) from the user's SQLCipher `medical.db`.
- Carries lowercase 36-char UUIDv7 `(UserId, PatientId)` plus `(DateOnly DateOfBirth, SexAtBirth, PediatricClinicalMode, DetectedTurnLanguage)`.
- **Hard Invariant:** No `AIFunction` tool registered in `AiMedical.Harness` may expose `userId` or `patientId` in its JSON schema parameters; tools close over the server-resolved `IPatientClinicalScope` (`PatientExecutionScope`).

### 6.2 `PdfPatientIdentityCheck` & Hard DOB Mismatch Block (Storage -> Security & Bot.Host)
- Uploaded documents are written solely as AES-256-GCM encrypted `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` files (initially marked `quarantine` in `medical.db`).
- Pre-commit header validation compares extracted patient identifiers (normalized name tokens + `DateOnly? ExtractedDob`, including Czech birth-number date decoding without persisting or exposing raw national IDs in LLM prompts) against `IPatientClinicalScope`.
- **Hard DOB Mismatch Block (ADR-007):** Whenever extracted PDF `DateOfBirth` conflicts with the active Topic's `Patient.DateOfBirth`, the bot **never** offers an `"Import Anyway"` override into the active patient; it offers **only** `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`.

### 6.3 `ClinicalEvaluationBundle` (Harness -> ClinicalEngine)
- Inputs: `PatientDemographics (DateOfBirth, SexAtBirth, WeightKg?, HeightCm?)`, `EvaluationTimestamp` (via `TimeProvider` or lab collection date), and canonicalized `LoincCode` + `decimal Value` + `UcumUnit` (`observation_id` as UUIDv7).
- Outputs: `CalculationProvenanceId`, canonical SI & conventional values, age/sex-specific `ReferenceInterval`, `AbnormalityFlag` (`Low`, `Normal`, `High`, `CriticalPanicLow`, `CriticalPanicHigh`), pediatric/adult equation selector metadata (e.g., `BedsideSchwartz_2009` vs. `CKDEPI_2021_Creatinine`), and longitudinal delta percentage/slope.

### 6.4 `EvidenceChunk` & `GroundedClinicalAdviceDto` (Grounding <-> Harness)
- Every external medical fact retrieved by `AiMedical.Grounding` is wrapped in an immutable `EvidenceChunk(CitationId, SourceSystem, CanonicalIdentifier, Title, PublicationYear, EvidenceTier, VerbatimExcerpt)`.
- `AiMedical.Harness` enforces a strict JSON `ResponseSchema` (`GroundedClinicalAdviceDto`) where every clinical claim carries `SupportingCitationIds[]` and/or `CalculationProvenanceIds[]`, `ClinicianFollowUpQuestions[]`, `LocalizedDisclaimer`, and `UserLanguageTag`.

### 6.5 `EntailmentVerdictDto` (`OnAgentStop` Safety Gate)
- Before any assistant turn reaches Telegram, the `OnAgentStop` hook invokes an independent verifier configuration against `(UserPrompt, ClinicalEvaluationBundle, RetrievedEvidenceChunks, CandidateGroundedClinicalAdviceDto)` returning an `EntailmentVerdictDto`.
- Any hallucinated `CitationId`, unsupported numerical claim, adult threshold applied to a pediatric `IPatientClinicalScope`, sycophantic validation of unsafe self-medication, or missing emergency escalation on a `CriticalPanic*` / red-flag symptom produces a rejected `EntailmentVerdictDto`—forcing bounded single-retry synthesis or deterministic safe fallback with raw verified lab flags and urgent care instructions.
