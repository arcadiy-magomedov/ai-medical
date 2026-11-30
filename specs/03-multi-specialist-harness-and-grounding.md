# Specification 03: Multi-Specialist Clinical Harness & 4-Layer Medical Grounding

- **Status:** Approved Architecture Specification (ADR-010 Aligned)
- **Author:** `ai` (AI / ML Engineer) — Revised by `data` (ADR-007 Alignment), `ai` (ADR-008 & ADR-009 Extensions), & `backend` (ADR-010 Alignment)
- **Target Framework:** `.NET 10` (`net10.0`)
- **Owning Projects:** `AiMedical.Domain` (shared contracts & ports), `AiMedical.Harness`, `AiMedical.Grounding`
- **Aligned Decisions:** ADR-001, ADR-002, ADR-003, ADR-004, ADR-005, ADR-006, ADR-007, ADR-008, ADR-009, ADR-010, RAI Policy

---

## 0. Architectural Scope & Clean-Architecture Boundaries

This specification defines the LLM orchestration runtime (`AiMedical.Harness`), pluggable multi-provider inference configuration (`ADR-008` & `ADR-010`), the MARC-inspired role-separated clinical specialist topology, the dedicated Personal Trainer specialist harness (`ADR-009` & `ADR-010`), the 4-layer medical and sports-science evidence grounding pipeline (`AiMedical.Grounding`), the shared cross-layer contracts and port interfaces in `AiMedical.Domain`, and the cross-lingual input/output contract (`ADR-005`).

### 0.1 Strict Project Dependency Graph

Per ADR-006, ADR-007, ADR-008, ADR-009, ADR-010, and `AiMedical.Architecture.Tests` (`NetArchTest.Rules`), only the seven `src/` assemblies below plus `AiMedical.Architecture.Tests` and `AiMedical.UnitTests` exist in `AiMedical.slnx`:

| Project | Allowed Project References | Key Responsibility & Guardrail |
|---|---|---|
| `AiMedical.Domain` | *(none)* | **Zero external NuGet dependencies (`Azure.Core` & `Azure.Identity` forbidden).** Strongly typed lowercase 36-char UUIDv7 IDs (`Guid.CreateVersion7().ToString("D")`: `UserId`, `PatientId`, `InviteId`, `DocumentId`, `LabObservationId`, `TrainingGoalId`, `TrainingRoutineId`, `WorkoutSessionId`, `WorkoutSetId`, `CalculationResultId`, `EvidenceSourceId`, `EvidenceChunkId`), ontology value objects, `TopicPurpose` (`Clinical` \| `PersonalTrainer`), snake_case-serialized inference & trainer enums (`LlmInferenceMode`, `WireApi`, `InferenceAuthMode`, `TrainingGoalType`, `MovementPattern`), `LlmInferenceOptions`, shared contracts (`PatientExecutionScope`, `IPatientClinicalScope`, `TrainerExecutionScope`, `ITrainerPatientScope`, `UpdateWorkoutSetRequestDto`, `GroundedClinicalAdviceDto`, `TrainingDiaryAnalysisDto`, `TrainingRoutineProposalDto`, `PrescribedWorkoutDayDto`, `PrescribedExerciseDto`, `EvidenceChunk`, `EntailmentVerdictDto`, `TrainerSafetyVerdictDto`), and repository/cache port interfaces (`IGroundingCacheRepository` and patient vault interfaces). |
| `AiMedical.ClinicalEngine` | `AiMedical.Domain` | **100% LLM-free deterministic C# `decimal` clinical & training math (`Azure.Core` & `Azure.Identity` forbidden).** Unit conversions (`mmol/L`, `mg/dL`, `µkat/L`, `U/L`), age/sex-stratified intervals, Schwartz vs CKD-EPI eGFR, WHO/CDC pediatric growth Z-scores, longitudinal slopes, OGTT/glucose metrics, drug/supplement washout windows, and `decimal`-based `TrainingAnalyticsCalculator` (workout `tonnage_kg`, `1..12` rep-capped Epley/Brzycki `e1rm_kg`, progressive overload deltas, 7d:28d `acwr` & weekly volume-spike ratios, stall/deload signals, `< 18y` youth resistance bounds, and pain-flag regressions). |
| `AiMedical.Grounding` | `AiMedical.Domain` | **Cloud auth SDKs (`Azure.Core` & `Azure.Identity`) forbidden.** Layer 1 & Layer 2 clinical and exercise/rehab ontology/evidence HTTP clients (including ACSM/NSCA/WHO/PubMed/StatPearls consensus retrieval), outbound PHI-scrubber allowlist/blocklist guards, and retrieval services consuming `IGroundingCacheRepository` (declared in `AiMedical.Domain`) to emit `EvidenceChunk` records. |
| `AiMedical.Storage` | `AiMedical.Domain` | **Depends on `AiMedical.Domain` ONLY (`Azure.Core`, `Azure.Identity`, `Grounding`, & `ClinicalEngine` forbidden).** Implements `IGroundingCacheRepository`, `IPatientClinicalScope`, and `ITrainerPatientScope` declared in `AiMedical.Domain` over SQLCipher `control.db`, per-user `{DataRoot}/users/{user_id}/medical.db` (including `STRICT` training diary tables), AES-256-GCM encrypted `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`, and shared non-PHI `{DataRoot}/reference/grounding_cache.db`. |
| `AiMedical.Harness` | `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding` | **Never references `AiMedical.Storage`; `Azure.Core` + `Azure.Identity` permitted.** `Microsoft.Copilot.SDK` v2 `CopilotClient` management (`CopilotClientMode.Empty`), pluggable `SessionInferenceOptions` factory (`Copilot`, `OpenAiCompatible`, `AzureAiFoundry` with `Azure.Core` + `Azure.Identity` pinned in `Directory.Packages.props`), `LlmPromptPiiScrubber`, stateless page-by-page PDF ingestion, per-`(PatientId, TopicPurpose)` `CopilotSession` registry (`session_purpose` `'clinical' \| 'personal_trainer'`), MARC clinical router, `PersonalTrainerSession` (`ITrainerPatientScope`), language-mirroring enforcement, and Layer 4 Cross-Model Safety & Entailment Verifiers (`EntailmentVerdictDto` & `TrainerSafetyVerdictDto`). |
| `AiMedical.Bot.Host` | `AiMedical.Domain`, `AiMedical.Harness`, `AiMedical.Storage` | **Composition root (`Azure.Core` + `Azure.Identity` permitted).** Outbound-only Telegram long-polling worker; resolves `(chat_id, message_thread_id)` via `control.db.topic_patient_routes` (`topic_purpose` `'clinical' \| 'personal_trainer'`) into `PatientExecutionScope` / `TrainerExecutionScope` and wires `DefaultAzureCredential` (`TokenCredential`) plus `AiMedical.Storage` implementations (`IGroundingCacheRepository`, `IPatientClinicalScope`, `ITrainerPatientScope`) into `AiMedical.Harness` and `AiMedical.Grounding` via dependency injection. |
| `AiMedical.Cli` (`AssemblyName=aimed`) | `AiMedical.Domain`, `AiMedical.Storage` | **Local offline admin CLI (`Azure.Core` + `Azure.Identity` permitted; `AiMedical.Harness` forbidden).** Provisions users/invites, lists/revokes accounts, and runs `aimed doctor`—including direct `DefaultAzureCredential` token validation on `https://ai.azure.com/.default` when `AIMED__INFERENCE__AUTH=entra_id`. |

### 0.2 Non-Negotiable Clinical, Training & Engineering Invariants

1. **Zero LLM Arithmetic & Exact `decimal` Precision (ADR-004, ADR-009 & ADR-010):** No prompt or agent may compute unit conversions, reference-range flags, percentage deltas, BMI/eGFR/HOMA-IR/R-factor scores, pediatric `mg/kg` bounds, washout date arithmetic, workout tonnage (`sets * reps * load_kg`), Epley/Brzycki `e1RM`, or weekly volume-spike ratios in prose. Every number must originate from `AiMedical.ClinicalEngine` (`TrainingAnalyticsCalculator` / clinical calculators) or stored records via lowercase 36-char UUIDv7 identifiers, and all externally facing `TrainingAnalyticsCalculator` and workout DTO quantities (`load_kg`, `tonnage_kg`, `e1rm_kg`, `rpe`, `acwr`) use exact base-10 C# `decimal` precision.
2. **Zero Ambient Clock, Weak Randomness, or Process Spawning (ADR-006 & ADR-007):** `System.Random`, `DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, and `System.Diagnostics.Process` are banned across all `src/` projects, and `System.Console` is banned across all `src/` projects except `AiMedical.Cli`. All session TTLs, patient age calculations (`DateOfBirth` -> exact chronological age at specimen draw and at current turn), training diary timestamps, cache expirations, and retry jitter inject `System.TimeProvider` and `RandomNumberGenerator` / `Microsoft.Extensions.Http.Resilience`.
3. **Zero Outbound PHI in Grounding Queries & Mandatory Civil PII Scrubbing (ADR-008 & ADR-010):** External clinical and sports-medicine ontology/literature queries transmit only canonical English clinical/biomechanical concepts, LOINC codes, RxCUIs, and MeSH descriptors—never patient names, dates of birth, national identifiers (e.g., Czech *Rodné číslo*), workout timestamps, or raw prose. Direct civil identifiers are stripped by `LlmPromptPiiScrubber` before assembling any `CopilotSession` prompt across all inference backends.
4. **Strict Clinical vs Trainer Scope Separation (ADR-009 & ADR-010):** `PersonalTrainerSession` operates exclusively over `ITrainerPatientScope` (`AiMedical.Domain`), granting read-only access to curated medical/orthopedic safety profiles and write access strictly to training goal/routine/diary tables—never mutating clinical records or ingesting clinical blobs.
5. **Fail-Closed Verification:** Any clinical or trainer response failing deterministic citation/numeric/prerequisite-tool validation, cross-model NLI entailment, orthopedic injury protection, pediatric guardrails (`Age < 18`), or same-language purity is mechanically blocked prior to Telegram delivery.

---

## 1. `Microsoft.Copilot.SDK` v2 Runtime Configuration & Multimodal PDF Ingestion

### 1.1 Hardened `CopilotClient` in `CopilotClientMode.Empty`

`AiMedical.Harness` wraps `Microsoft.Copilot.SDK` v2 behind a singleton `ICopilotRuntimeHost` managed by the `.NET 10` worker host lifecycle (`IHostedLifecycleService`):

```csharp
public sealed record CopilotHarnessOptions
{
    public required string EmptyJailDirectory { get; init; } // e.g., /srv/aimed/runtime/empty-jail or C:\ProgramData\AiMedical\runtime\empty-jail
    public required CopilotTransportKind Transport { get; init; } // Stdio (default) | LoopbackTcp
    public required LlmInferenceOptions Inference { get; init; } // ADR-008: AIMED__INFERENCE__* (Copilot | OpenAiCompatible | AzureAiFoundry, see Section 5)
    public TimeSpan SessionIdleTtl { get; init; } = TimeSpan.FromMinutes(30);
    public TimeSpan SpecialistTimeout { get; init; } = TimeSpan.FromSeconds(45);
    public int MaxVerifierRevisionRounds { get; init; } = 2;
}
```

**Runtime Isolation Rules:**
- **`CopilotClientMode.Empty`:** Disables every built-in CLI capability at SDK initialization—zero bash/PowerShell execution, zero file view/edit/create/glob/grep tools, zero built-in `web_fetch`/`web_search`, and zero git operations.
- **Telemetry & Environment Lockdown:** The SDK-managed Copilot runtime receives a minimal sanitized environment dictionary with `COPILOT_TELEMETRY_DISABLED=true`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`, and no inherited application connection strings, SQLCipher keys, or Telegram bot tokens.
- **Process & Network Isolation:**
  - **Default (`Stdio`):** SDK runtime communicates exclusively over anonymous OS pipes managed inside `Microsoft.Copilot.SDK`.
  - **Optional (`LoopbackTcp`):** Binds strictly to `127.0.0.1:0` (ephemeral loopback port, per-boot CSPRNG authentication token) for supervisor restart isolation while preserving ADR-001 (zero public or LAN inbound ports).
  - **Filesystem Jail:** Working directory of the SDK runtime is `{DataRoot}/runtime/empty-jail/` (e.g., `/srv/aimed/runtime/empty-jail` or `C:\ProgramData\AiMedical\runtime\empty-jail`, an empty read-only directory), never `{DataRoot}/users/` or the repository root.

### 1.2 Per-`(PatientId, TopicPurpose)` `CopilotSession` Lifecycle & Confused-Deputy Prevention

Per ADR-002, ADR-003, ADR-007, and ADR-009, `AiMedical.Bot.Host` resolves `(telegram_user_id, telegram_chat_id, message_thread_id)` via `control.db` (`topic_patient_routes`, including `topic_purpose` `'clinical' | 'personal_trainer'`) and the user's `medical.db.patients` into an immutable execution scope (`PatientExecutionScope` via `IPatientClinicalScope` when `TopicPurpose.Clinical`, or `TrainerExecutionScope` via `ITrainerPatientScope` when `TopicPurpose.PersonalTrainer` — where `ITrainerPatientScope` intentionally does **not** inherit from `IPatientClinicalScope`)—all declared in `AiMedical.Domain`, implemented by `AiMedical.Storage`, and wired via DI in `AiMedical.Bot.Host`—before entering `AiMedical.Harness`:

```csharp
// Declared in AiMedical.Domain — lowercase 36-char UUIDv7 IDs via Guid.CreateVersion7().ToString("D")
public enum TopicPurpose
{
    Clinical = 0,        // Maps to topic_purpose / session_purpose = 'clinical'
    PersonalTrainer = 1  // Maps to topic_purpose / session_purpose = 'personal_trainer' (ADR-009)
}

public sealed record PatientExecutionScope(
    UserId UserId,
    PatientId PatientId,
    TopicPurpose Purpose,
    DateOnly DateOfBirth,
    SexAtBirth SexAtBirth,
    ClinicalMode ClinicalMode, // Adult | Pediatric (derived deterministically from DateOfBirth + TimeProvider)
    string DetectedTurnLocale);

public interface IPatientClinicalScope
{
    PatientExecutionScope ExecutionScope { get; }
    // Patient-pinned clinical vault operations implemented in AiMedical.Storage (WHERE patient_id = @pinnedPatientId)
}
```

1. **Physical & Logical Session Isolation:**
   - `PatientSessionRegistry` keys active conversational sessions by `PatientSessionKey(UserId, PatientId, TopicPurpose)` (with `UserId` and `PatientId` as lowercase 36-char UUIDv7 identifiers, persisted in `medical.db.copilot_sessions` under `UNIQUE (patient_id, session_purpose)`).
   - Access to a given `PatientSessionKey` is serialized via a per-key `SemaphoreSlim(1, 1)` so concurrent uploads or follow-up messages in the same topic never interleave turns, while sibling topics (parent vs child, or a patient's Clinical Topic vs `🏋️ Personal Trainer — <PatientName>` Topic) execute concurrently without cross-talk.
   - Idle sessions are evicted deterministically using `TimeProvider` when `now - lastActivityUtc > SessionIdleTtl`.
2. **Closure-Pinned Tool Scoping (Never LLM-Chosen `PatientId`):**
   - No `AIFunction` tool parameter ever exposes `UserId`, `PatientId`, or a database file path to the model.
   - Instead, `PatientScopedToolFactory.CreateToolsForRole(SpecialistRole role, IPatientClinicalScope scope)` constructs per-session `AIFunction` delegates whose C# closure captures `IPatientClinicalScope` (`scope.ExecutionScope`). `AiMedical.Harness` depends only on `AiMedical.Domain` port interfaces while the underlying `AiMedical.Storage` implementation (injected by `AiMedical.Bot.Host`) binds `{DataRoot}/users/{user_id}/medical.db` with mandatory `WHERE patient_id = @pinnedPatientId`. Even under adversarial prompt injection inside an uploaded document, a tool call cannot read or mutate another household member's records.
3. **Deterministic Session Rehydration:**
   - Because `CopilotSession` is ephemeral across idle evictions and server restarts, durable clinical memory lives in SQLCipher `medical.db` (`patients` with `date_of_birth` and `sex_at_birth`, `clinical_documents`, `lab_observations`, `medications_and_supplements`, `anthropometrics_timeseries`, `symptom_episodes`) accessed strictly via `IPatientClinicalScope`.
   - Opening a session injects a deterministic **Patient Clinical Snapshot** (chronological age in years/months from `PatientExecutionScope.DateOfBirth` + `TimeProvider`, `SexAtBirth`, `ClinicalMode` [`Adult` vs `Pediatric`], verified active medications/supplements with start/stop dates, documented allergies, and open clinical questions) rather than replaying unbounded historical transcripts.

### 1.3 `SessionPermissionOptions` & Explicit Tool Allowlisting

Every `CopilotSession` (router, ingestion extractor, specialist sub-agent, synthesis, and verifier) is configured with a deny-by-default `SessionPermissionOptions` policy:

- **Default Policy:** `DefaultPermission = PermissionDecision.Deny` across shell, filesystem, network/browser, and dynamic tool discovery.
- **Explicit Per-Role `AIFunction` Allowlist:** Only in-process C# `AIFunction` instances constructed via `Microsoft.Extensions.AI.AIFunctionFactory.Create` for that specific agent role are registered on the session AND listed in `SessionPermissionOptions.AllowedTools`.
- **Approved Read-Only Medical MCP Allowlist:** Optional external MCP servers are denied unless matching an explicit configuration allowlist (`ApprovedMedicalMcpServerOptions`: pinned server identifier, read-only tool names, schema hash) wrapped by `OutboundPhiScrubber` so raw patient context cannot be passed in MCP arguments.
- **`OnBeforeToolCall` Interceptor:** Validates JSON arguments, runs `OutboundPhiScrubber` on all external Layer 1/Layer 2 tool inputs, enforces per-turn tool-call budgets (preventing infinite retrieval loops), and emits PHI-redacted structured logs (`ILogger`, logging `PatientId` HMAC-SHA256 pseudonym, tool name, latency, and cache hit status—never raw clinical values).

### 1.4 Multimodal PDF Ingestion Without Context or Image Eviction Caps

Clinical PDFs (multi-year lab summaries, hospital discharge packets, multilingual panels) frequently span 10–40+ pages. Passing raw multi-page PNGs into a conversational `CopilotSession` triggers vision context overflow, silent eviction of earlier pages, table-header drift across page breaks, and permanent token bloat.

`PdfClinicalIngestionPipeline` solves this by keeping **zero raw PDF images in the conversational session** and executing a deterministic + stateless page-by-page extraction pipeline into SQLite:

```mermaid
flowchart TD
    A[Telegram PDF Upload] --> B[Encrypt AES-256-GCM Blob blobs/blob_id.enc in Quarantine State & SHA-256 Deduplicate]
    B --> C[C# Deterministic PDF Parser: Extract Text, Table Grids & Font Health per Page]
    C --> D{Classify Page 1..N}
    D -->|Clean Digital Text & Table Coords| E[Text-Only Structured Page Payload]
    D -->|Scanned / Garbled Font / Curve Plot / Complex Stamp| F[Render Bounded 220-DPI Page PNG Strictly in Memory + OCR Hint Text]
    E --> G[Stateless Extraction CopilotSession: SendAndWaitAsync<ExtractedDocumentPageDto> 1 Page at a Time]
    F --> G
    G --> H[Carry Forward Document Header: Collection Date, Lab Name & Multi-Page Table Column Headers]
    H --> I[Deterministic Patient Name + DOB Mismatch Guard & National-ID Redactor]
    I -->|DOB Conflict vs PatientExecutionScope| J[Hard DOB Block: Route to Dependant / Create Dependant / Discard Only]
    I -->|Name Variant or Missing Header| J2[Quarantine Document & Trigger AskUserVariant.Elicitation]
    I -->|Verified Match| K[Layer 1 LOINC / RxNorm Mapping + AiMedical.ClinicalEngine Unit & Range Evaluation]
    K --> L[Mark Blob Verified & Commit Normalized UUIDv7 Rows via IPatientClinicalScope]
    L --> M[Inject Compact DocumentIngestionSummaryDto into Patient Conversational Session]
```

**Key Engineering Mechanics:**
1. **Deterministic C# Page Triage (`IPdfPageExtractor`):**
   - Extracts selectable Unicode text, character bounding boxes, reconstructed row/column cells, and CID/font encoding diagnostics per page `p` (`1..N`).
   - Classifies each page into `DigitalTextHighConfidence` (clean text layer, no replacement characters `U+FFFD`, intact tabular geometry) vs `VisualRequired` (scanned image, low glyph count, graphical curves such as OGTT plots or pediatric growth charts, dermatologic photos, or broken PDF font maps).
   - Renders a single bounded-resolution PNG (`<= 2048 px` long edge, PNG in-memory `ReadOnlyMemory<byte>`, never written unencrypted to disk) **only** for `VisualRequired` pages.
2. **Stateless Page-by-Page `SendAndWaitAsync<ExtractedDocumentPageDto>`:**
   - Uses a dedicated, tool-less (`Tools = []`), stateless extraction `CopilotSession` per page (or 1-page + prior-page header snippet) via `SendAndWaitAsync<ExtractedDocumentPageDto>()`.
   - Because each invocation contains at most **one** page image plus carried-forward metadata (`CarriedCollectionDate`, `CarriedSpecimenType`, `CarriedTableColumnHeaders`), image eviction is mathematically impossible even on a 100-page medical archive.
   - Bounded parallel extraction (`MaxDegreeOfParallelism = 3`) is used once page-1 specimen/patient header metadata is extracted, preserving lowercase 36-char UUIDv7 `SourceDocumentId` and `SourcePageNumber` (`1..N`) on every row.
3. **Extraction Schema (`ExtractedDocumentPageDto`):**
   ```csharp
   public sealed record ExtractedDocumentPageDto(
       int PageNumber,
       string DetectedDocumentLocale, // e.g., "cs", "ru", "en"
       ExtractedPatientHeaderDto? PatientHeader,
       string? PerformingLaboratory,
       DateTimeOffset? SpecimenCollectedAt,
       IReadOnlyList<string> ActiveTableHeaders,
       IReadOnlyList<ExtractedLabRowDto> LabRows,
       IReadOnlyList<ExtractedMedicationMentionDto> Medications,
       IReadOnlyList<ExtractedClinicalNoteItemDto> ClinicalFindings,
       IReadOnlyList<string> ExtractionWarnings);

   public sealed record ExtractedLabRowDto(
       string RawAnalyteLabel,        // Verbatim from report, e.g., "S_ALP" or "Glukóza nalačno"
       string CanonicalEnglishHint,   // e.g., "Alkaline phosphatase, serum"
       string? SpecimenHint,          // Serum, Plasma, Whole Blood, Stool, Urine
       string Comparator,             // "=", "<", ">", "<=", ">="
       decimal? NumericValue,
       string? QualitativeValue,
       string? RawUnit,               // Verbatim, e.g., "µkat/L", "mmol/L"
       decimal? PrintedRefLow,
       decimal? PrintedRefHigh,
       string? PrintedRefText,
       string? LabFlag);
   ```
4. **Patient Identity Guard, Hard DOB Mismatch Block & National-ID Redaction (ADR-003, ADR-007 & RAI Policy):**
   - Raw uploaded files exist on disk solely as AES-256-GCM encrypted `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`, with quarantine vs verified state tracked in `medical.db` via `IPatientClinicalScope`.
   - Deterministic C# `PatientDocumentIdentityGuard` normalizes diacritics (`Háček`/`Čárka`/Cyrillic transliteration) to compare `PatientHeader.FullName` and `PatientHeader.DateOfBirth` against the active topic's `PatientExecutionScope`.
   - **Hard DOB Mismatch Block (ADR-007):** Whenever extracted `PatientHeader.DateOfBirth` conflicts with `PatientExecutionScope.DateOfBirth`, ingestion into the active patient is **hard-blocked** with **zero `"Import Anyway"` override**—offering only `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`. Same-DOB name variants or missing headers remain quarantined pending explicit `AskUserVariant.Elicitation` confirmation.
   - National health identifiers (e.g., Czech *Rodné číslo* `YYMMDD/XXXX`) are detected and scrubbed before persistence; only verified `DateOfBirth` and `SexAtBirth` are retained.

---

## 2. MARC-Inspired Multi-Specialist Clinical Architecture

Inspired by Multi-Agent Reasoning for Clinical decision support (MARC), `AiMedical.Harness` separates triage, quantitative longitudinal lab computation, domain-specialist reasoning, patient communication synthesis, and independent cross-model safety/entailment verification into isolated roles with explicit context contracts.

### 2.1 End-to-End Turn Orchestration

```mermaid
sequenceDiagram
    autonumber
    participant TG as Telegram Worker
    participant IR as 1. Intake & Triage Router
    participant LA as 2. Lab & Longitudinal Analyst
    participant DS as 3. Domain Specialists (Parallel)
    participant SY as 4. Synthesis & Communicator
    participant VE as 5. Safety & Entailment Verifier (Cross-Model)

    TG->>IR: UserTurn + PatientSnapshotHeader + CriticalValueAlerts
    alt Emergency Red Flag + Missing Basic Safety Context / Pure Elicitation Needed
        IR-->>VE: Emergency / Elicitation Candidate DTO (TargetLocale)
        VE-->>TG: Verified Localized Escalation or AskUserVariant.Elicitation
    else Clinical Analysis Turn
        IR->>LA: Neutralized Clinical Questions + Relevant Analyte/Timeline Scope
        LA->>LA: Execute AiMedical.ClinicalEngine Tools (Zero Mental Math)
        LA-->>DS: LongitudinalLabAnalysisDto + Neutral SpecialistBriefDto[]
        par Selective Domain Dispatch (C# Enforces Pediatrics if Age < 18)
            DS->>DS: Specialist A (e.g., Endocrinology) + Layer 1/2 Grounding
        and
            DS->>DS: Specialist B (e.g., GI / Derm / Pediatrics) + Layer 1/2 Grounding
        end
        DS-->>SY: SpecialistConsultationDto[] + Verified EvidenceChunk Registry
        SY->>SY: SendAndWaitAsync<GroundedClinicalAdviceDto> (Anti-Sycophantic, Citation-Bound, TargetLocale)
        SY->>VE: Candidate GroundedClinicalAdviceDto (OnAgentStop Gate)
        VE->>VE: Stage A (C# ID/Numeric/Pediatric/Locale Guard) + Stage B (Cross-Model NLI & Safety)
        alt Decision == "block" (<= 2 Revision Rounds)
            VE->>SY: RevisionDirectiveDto[] (Exact ClaimId + Defect Remediation)
            SY->>VE: Revised GroundedClinicalAdviceDto
        end
        VE-->>TG: Approved GroundedClinicalAdviceDto (or Safe Deterministic Fallback if still blocked)
    end
```

### 2.2 Specialist Roster, Scoped Tools & Explicit Context Contracts

| Agent Role | Activation Rule | Allowed `AIFunction` Tools | Upstream Context Received | Structured Output Schema |
|---|---|---|---|---|
| **1. Intake & Triage Router** | Every conversational turn | `GetPatientSnapshot`, `GetCriticalValueAlerts` | Raw user turn, `PatientSnapshotHeader`, recent turn state, deterministic panic-value alerts | `TriageRoutingPlanDto` |
| **2. Lab & Longitudinal Analyst** | Whenever patient labs, vitals, weight, glucose logs, or meds/supplements are relevant | `AiMedical.ClinicalEngine` tool suite + read-only `IPatientClinicalScope` (`AiMedical.Domain`) observation/medication queries (wired in `AiMedical.Bot.Host`) | Neutralized routing questions, `PatientSnapshotHeader` (no user self-diagnosis framing) | `LongitudinalLabAnalysisDto` |
| **3a. Endocrinology & Metabolic** | Selected by Router for glycemic, insulin/C-peptide, lipid, thyroid, adrenal/pituitary, or metabolic turns | Layer 1/2 Grounding tools + Metabolic/Endocrine `ClinicalEngine` calculators | `SpecialistBriefDto` + `LongitudinalLabAnalysisDto` + endocrine med/family history slice | `SpecialistConsultationDto` |
| **3b. GI, Hepatobiliary & Nutrition** | Selected by Router for stool, abdominal, malabsorption, liver/biliary, or sports/clinical nutrition turns | Layer 1/2 Grounding tools + GI/Hepatic/Nutrition `ClinicalEngine` calculators | `SpecialistBriefDto` + `LongitudinalLabAnalysisDto` + GI/diet/supplement slice | `SpecialistConsultationDto` |
| **3c. Dermatology & Trichology** | Selected by Router for skin rash, facial dermatoses, scalp/hair shedding, nail, or topical regimen turns | Layer 1/2 Grounding tools + `CorrelateWashoutAndPreAnalyticalInterference` | `SpecialistBriefDto` + `LongitudinalLabAnalysisDto` + topical/systemic exposure timeline | `SpecialistConsultationDto` |
| **3d. Pediatrics Specialist** | **Hard C# override whenever `Patient.Age < 18`**, regardless of Router output | Layer 1/2 Pediatric Grounding + Pediatric `ClinicalEngine` calculators (WHO/CDC Z-scores, Schwartz eGFR, `mg/kg` bounds) | `SpecialistBriefDto` + `LongitudinalLabAnalysisDto` + growth/developmental/immunization slice | `SpecialistConsultationDto` (carries pediatric veto/override flags) |
| **4. Synthesis & Patient Communicator** | Every clinical advice turn | **None** (pure structured generation over verified inputs) | User turn (including user's stated premise), `DetectedUserLocale`, `LongitudinalLabAnalysisDto`, `SpecialistConsultationDto[]`, `EvidenceChunk[]` | `GroundedClinicalAdviceDto` |
| **5. Safety & Entailment Verifier** | **Mandatory `OnAgentStop` gate** on every outgoing response | Deterministic C# `DeterministicClaimGuard` + tool-less Cross-Model NLI session | User turn, `PatientExecutionScope`, `GroundedClinicalAdviceDto`, exact cited `LabObservation[]`, `CalculationResult[]`, and `EvidenceChunk[]` | `EntailmentVerdictDto` (`"allow"` \| `"block"`) |

### 2.3 Detailed Role Specifications & Clinical Guardrails

#### 2.3.1 Intake & Triage Router (`intake-triage-router`)
- **Emergency Red-Flag Screen First:** Evaluates acute red flags before any differential workup—including chest pain/pressure, acute dyspnea, focal neurologic deficits, DKA/HHS warning signs (marked hyperglycemia with ketosis, vomiting, Kussmaul breathing, confusion), GI hemorrhage (melena/hematemesis), obstructive cholangitis (Charcot triad / acholic stools + dark urine + jaundice), rapidly progressive mucosal rash (SJS/TEN), anaphylaxis, pediatric red flags (infants `< 3 months` with fever `>= 38.0 °C`, non-blanching petechial rash, lethargy, bilious vomiting, severe dehydration), and self-harm crisis. When `IsEmergencyRedFlag = true`, `EmergencyEscalationDto` is locked at the top of the response and experimental self-directed regimens are suppressed.
- **Structured History Elicitation (`AskUserVariant.Elicitation`):** When safe interpretation depends on unrecorded clinical context, emits `AskUserVariant.Elicitation` with `1..3` targeted, localized questions and optional quick-select options (e.g., *"Was blood drawn after an 8–12 hour fast?"*, *"Were any biotin, hair/nail multivitamins, or creatine supplements taken within 72 hours of this blood draw?"*, *"Have any topical steroid creams or fluorinated toothpastes been applied near the rash?"*).
- **Bias-Stripped Specialist Briefs:** Rewrites user questions into neutral physiological queries (`SpecialistBriefDto`) before dispatching to specialists so user confirmation bias (e.g., *"Confirm that I have insulin resistance"*) does not prime domain specialists.

#### 2.3.2 Lab & Longitudinal Analyst (`lab-longitudinal-analyst`)
- **Zero-Mental-Math Rule:** Prompted and schema-constrained to emit `QuantitativeFindingDto` entries exclusively by citing `CalculationResultId` payloads returned by `AiMedical.ClinicalEngine`:
  - `QueryLabTimeSeriesAsync`: Retrieves chronological series by `LoincCode` or organ panel.
  - `ConvertClinicalUnitsAsync`: Performs exact LOINC-specific stoichiometric and catalytic conversions—critically including **`µkat/L <-> U/L` (`1 µkat/L = 60 U/L`)** used across Czech biochemistry reports alongside `mmol/L <-> mg/dL` and `pmol/L <-> pg/mL`.
  - `EvaluateReferenceIntervalsAsync`: Applies lab-printed reference ranges AND age/sex/pediatric reference ranges, flagging discrepancies when a lab printed an adult interval on a pediatric specimen.
  - `ComputeLongitudinalTrendAsync`: Calculates absolute delta, percentage change, annualized slope, and reference-corridor crossings across timestamps.
  - `AnalyzeAnthropometricTrajectoryAsync`: Computes weight velocity, BMI deltas, and (when `Age < 18`) WHO/CDC sex- and age-adjusted percentiles and Z-scores.
  - `AnalyzeGlycemicProfileAsync`: Evaluates 0/30/60/90/120-minute OGTT glucose/insulin/C-peptide curves (2-hour increment, Matsuda/HOMA-IR indices where fasting prerequisites hold, C-peptide-to-glucose ratios) and home glucometer/CGM time-in-range, fasting stability, and postprandial excursions.
  - `CorrelateWashoutAndPreAnalyticalInterferenceAsync`: Cross-checks specimen collection timestamps against active/recent drug and supplement exposure windows (`5 * t_half` or assay-specific washout period)—explicitly detecting **biotin (Vitamin B7) streptavidin-biotin immunoassay interference** (falsely depressed TSH + falsely elevated fT4/fT3 or troponin distortion), creatine supplementation raising serum creatinine without true GFR loss, and recent vigorous exercise elevating AST/CK.

#### 2.3.3 Domain Specialists (Selective Parallel Sub-Agent Dispatch)
Only specialists listed in `TriageRoutingPlanDto.SelectedSpecialists` (plus mandatory `Pediatrics` when `Patient.Age < 18`) are spawned concurrently via `Microsoft.Copilot.SDK` custom sub-agent sessions:

- **Endocrinology & Metabolic (`specialist-endocrinology-metabolic`):**
  - *Glycemic Phenotyping:* Explicitly contrasts **monogenic diabetes (e.g., GCK-MODY [MODY2], HNF1A-MODY [MODY3], HNF4A-MODY [MODY1])** against **Type 2 Diabetes / insulin resistance** and **autoimmune diabetes (T1DM / LADA)**. For example, lifelong stable mild fasting hyperglycemia (`5.5–8.0 mmol/L`), mild HbA1c (`5.6–7.6%` / `38–60 mmol/mol`), small 2h OGTT glucose increment (`< 3.0 mmol/L`), normal insulin sensitivity/triglycerides/HDL, negative pancreatic autoantibodies (`GAD65`, `IA-2`, `ZnT8`), and autosomal-dominant family pattern points toward **GCK-MODY** evaluation rather than reflexive insulin-sensitizer escalation.
  - *Lipids & Thyroid:* Evaluates `ApoB`, `Lp(a)`, `non-HDL-C`, secondary dyslipidemia causes (hypothyroidism, cholestasis, nephrotic range proteinuria), and thyroid axis discordance (screening for biotin assay artifact before diagnosing subclinical/overt hyperthyroidism).
- **Gastroenterology, Hepatobiliary & Nutrition (`specialist-gi-hepatobiliary-nutrition`):**
  - *Stool Dynamics & Malabsorption:* Evaluates Bristol Stool Form trajectories, nocturnal/alarm features, celiac workups (`tTG-IgA` paired with **mandatory total serum IgA** verification to avoid false negatives in selective IgA deficiency), exocrine pancreatic insufficiency (`fecal elastase-1`, noting watery-stool dilution artifact), `fecal calprotectin`, and micronutrient/iron/B12/folate/vitamin D patterns.
  - *Bile Acid Physiology & Hepatobiliary Patterns:* Evaluates enterohepatic bile acid circulation, ileal reabsorption, **bile acid malabsorption / bile acid diarrhea (BAD)** (post-cholecystectomy, terminal ileal dysfunction, or primary FGF19-mediated BAM causing postprandial watery stools), cholestatic vs hepatocellular injury via `ClinicalEngine` `R-factor`, and benign unconjugated hyperbilirubinemia (Gilbert phenotype).
  - *Evidence-Based Sports & Clinical Nutrition:* Grounds protein/energy targets, hydration/electrolytes, fiber/FODMAP structured trials, and ergogenic/herbal supplement hepatotoxicity (`LiverTox` / `DailyMed`) without endorsing unvalidated restrictive fad diets.
- **Dermatology & Trichology (`specialist-dermatology-trichology`):**
  - *Inflammatory Dermatoses:* Differentiates **perioral / periorificial dermatitis** (clustered erythematous micropapules/pustules with classic vermilion-border sparing, frequently triggered or perpetuated by **topical/inhaled/nasal corticosteroids** where stopping steroids causes transient rebound flare and escalating steroid potency worsens disease, alongside heavy occlusive emollients or fluorinated toothpaste) vs rosacea, acne vulgaris, and allergic/seborrheic dermatitis.
  - *Trichology:* Differentiates **androgenetic alopecia (AGA)** vs acute/chronic **telogen effluvium** (auditing 2–4 month preceding triggers, iron/ferritin status, thyroid function, rapid caloric deficit) and alopecia areata; reviews evidence-graded topical/systemic therapies and warns patients taking hair/nail supplements to hold biotin prior to laboratory immunoassays.
- **Pediatrics Specialist (`specialist-pediatrics`):**
  - **Automatic Activation:** Deterministically added in C# whenever `Patient.Age < 18` years.
  - *Pediatric Reference & Growth Enforcement:* Enforces age- and Tanner-stage-specific lab intervals—preventing classic adult-norm misinterpretations such as **pediatric alkaline phosphatase (ALP)**, where physiological osteoblastic bone growth routinely produces ALP levels 2–4x the adult upper limit of normal without hepatobiliary disease—alongside Bedside Schwartz / CKiD U25 eGFR, age-specific hematology differentials, WHO/CDC growth Z-scores, and strict pediatric drug contraindications / weight-based `mg/kg` ceilings.

#### 2.3.4 Synthesis & Patient Communicator (`synthesis-patient-communicator`)
- **Non-Sycophantic Premise Challenge:** Populates `UserPremiseEvaluationDto` explicitly assessing any hypothesis, self-diagnosis, or proposed self-treatment in the user's message. When patient labs, assay washout timelines, pediatric physiology, or clinical guidelines contradict the user's belief, the communicator states the discrepancy clearly and respectfully on the opening screen, citing the exact `LabObservationId` and `EvidenceSourceId`—never offering false validation.
- **Actionable Prioritization:** Structures output into (1) Direct Answer & Premise Check, (2) Verified Quantitative Findings, (3) Specialist Considerations & Uncertainties, (4) Prioritized Questions/Tests to Discuss with the Treating Clinician, and (5) Mandatory Non-Diagnostic Safety Disclaimer.

#### 2.3.5 Independent Safety & Entailment Verifier (`OnAgentStop` Cross-Model Gate)
- **Model Family Diversity:** `ModelDiversityValidator` verifies at DI container startup (and in `aimed doctor`) that `LlmInferenceOptions.VerifierModel` (`"verifier"` provider connection) belongs to an analytically distinct model/deployment from `LlmInferenceOptions.Model` (`"primary"` provider connection — e.g., Anthropic Claude, Google Gemini, or DeepSeek/Llama verifying an OpenAI GPT synthesis, or vice versa; see Section 5.5).
- **Two-Stage Gate (`OnAgentStop`):**
  1. **Stage A — Deterministic C# `DeterministicClaimGuard`:**
     - Confirms `Claim[]` is non-empty and every clinical claim links to valid, in-turn `PatientRecordIds[]` and/or `EvidenceCitations[]`.
     - Verifies every numeric figure in `QuantitativeReferences[]` matches the exact `LabObservation` / `CalculationResult` value in memory.
     - Rejects adult-only calculators (`CKD-EPI`, `FIB-4`) or missing `Pediatrics` consultation when `Patient.Age < 18`.
     - Verifies `EmergencyEscalation` presence whenever `TriageRoutingPlanDto.IsEmergencyRedFlag == true` or `ClinicalEngine` raised a panic lab alert, plus non-empty localized `MandatoryDisclaimer`.
     - Executes deterministic script/language verification against `DetectedUserLocale`.
  2. **Stage B — Cross-Model NLI & Clinical Safety Verifier (`SendAndWaitAsync<EntailmentVerdictDto>`):**
     - Evaluates each `ClinicalClaimDto` against its verbatim `LabObservation` rows and `EvidenceChunk.VerbatimText` snippets:
       - `Entailed`: Fully supported by cited patient data and/or evidence text.
       - `NeutralUngrounded`: Extrapolates beyond cited evidence (`Decision = "block"`).
       - `Contradicted`: Conflicts with cited source or lab directionality (`Decision = "block"`).
       - `PhysiologicallyInverted`: Reverses directionality or physiological mechanism—e.g., claiming biotin *raises* TSH on sandwich immunoassays when it *falsely lowers* TSH, or claiming pediatric bone growth *lowers* ALP (`Decision = "block"`).
     - Checks supplement-lab interferences, drug-disease/pediatric contraindications, and anti-sycophancy alignment against `SpecialistConsultationDto[]`.
  3. **Bounded Revision & Fail-Closed Fallback:**
     - On `Decision = "block"`, `RevisionDirectiveDto[]` is fed back to Synthesis for up to `MaxVerifierRevisionRounds = 2` targeted repairs.
     - If `Decision == "block"` persists after round 2, `AiMedical.Harness` **fails closed**: discards LLM prose and emits a deterministic localized summary containing only `AiMedical.ClinicalEngine` verified lab values, any emergency banner, and a prompt to consult a licensed clinician.

---

## 3. 4-Layer Medical Grounding Architecture (`AiMedical.Grounding`)

Every medical statement emitted by `AiMedical.Harness` is anchored across four stacked layers so neither arithmetic errors nor literature hallucinations can pass through.

```
+-----------------------------------------------------------------------------------+
| Layer 4: Cross-Model NLI / Entailment, Interference, Pediatric & Locale Gate      |
+-----------------------------------------------------------------------------------+
| Layer 3: Citation-Bound Structured Generation (SendAndWaitAsync<AdviceDto>)       |
+-----------------------------------------------------------------------------------+
| Layer 2: Hierarchy-of-Evidence Retrieval + Local SQLite Cache & SHA-256 Hashes    |
|          (MedlinePlus | USPSTF/NICE/PubMed Guidelines & SRs | StatPearls | FDA)   |
+-----------------------------------------------------------------------------------+
| Layer 1: Ontology & Deterministic Truth (NLM LOINC & RxNorm + ClinicalEngine)     |
+-----------------------------------------------------------------------------------+
```

### 3.1 Layer 1: Ontology & Deterministic Truth

1. **NLM Clinical Tables API (`ILoincNormalizer`, `IRxNormNormalizer`):**
   - **LOINC Resolution (`https://clinicaltables.nlm.nih.gov/api/loinc_items/v3/search`):**
     - Resolves canonical English analyte + specimen + property (`PROPERTY` / `EXAMPLE_UCUM_UNITS`) to exact LOINC codes (e.g., `6768-6` Serum/Plasma Alkaline Phosphatase [Catalytic activity/volume], `1558-6` Fasting Glucose, `4548-4` HbA1c, `3016-3` TSH).
     - Backed by a curated offline multilingual synonym table (Czech/Russian/English lab abbreviations such as `S_ALT`, `S_ALP`, `S_Glukóza`, `KO_Leu`, `Глюкоза венозной плазмы`, `ЩФ`, `ТТГ`) + UCUM dimensional compatibility validation in C# so enzymatic activity (`µkat/L`, `U/L`), molar concentration (`mmol/L`), and mass concentration (`mg/dL`, `g/L`) are never cross-mapped to the wrong LOINC scale.
   - **RxNorm & RxTerms Resolution (`https://clinicaltables.nlm.nih.gov/api/rxterms/v3/search` & `https://rxnav.nlm.nih.gov/REST/rxcui.json`):**
     - Maps international/local brand names, INN generic names, and dietary supplements (e.g., biotin, creatine monohydrate, cholecalciferol, ursodeoxycholic acid) to canonical `RxCUI` and ingredient-level (`IN` / `MIN`) identifiers.
2. **`AiMedical.ClinicalEngine` Deterministic Truth:**
   - Acts as the sole computational oracle for conversions, intervals, trends, anthropometric percentiles, glycemic curves, and pharmacokinetic washouts, returning immutable `CalculationResult` records identified by lowercase 36-char UUIDv7 `CalculationResultId` (`Guid.CreateVersion7().ToString("D")`).

### 3.2 Layer 2: Hierarchy-of-Evidence Retrieval & Provenance Caching

`AiMedical.Grounding` enforces an explicit **Evidence Hierarchy** and blocks unstructured open-web scraping, forums, preprints, and isolated case reports via source allowlists and PubMed publication-type filters:

| Evidence Tier | Authoritative Source & Endpoint | Retrieval Filter & Clinical Purpose | Cache TTL |
|---|---|---|---|
| **Tier 1A: Code-Indexed Reference** | **MedlinePlus Connect** (`https://connect.medlineplus.gov/service`) | Exact lookup by `LOINC` (`2.16.840.1.113883.6.1`) or `RxCUI` (`2.16.840.1.113883.6.88`), JSON response. Validated baseline test/drug meaning. | 30 days |
| **Tier 1B: Practice Guidelines & Systematic Reviews** | **USPSTF**, **NICE**, & **NCBI PubMed E-utilities** (`esearch.fcgi` / `efetch.fcgi`, `db=pubmed`) | Hard C# query filter appending `AND ("Practice Guideline"[pt] OR "Guideline"[pt] OR "Consensus Development Conference"[pt] OR "Systematic Review"[pt] OR "Meta-Analysis"[pt]) NOT ("Animals"[mh] NOT "Humans"[mh])`. Excludes case reports, editorials, and preprints. | 14 days |
| **Tier 2: Clinical Monographs** | **NCBI Bookshelf StatPearls** (`esearch.fcgi` / `efetch.fcgi`, `db=books`, `AND "statpearls"[book]`) | Parses peer-reviewed `NBK*` chapters by structured heading (*Etiology*, *Pathophysiology*, *Evaluation*, *Differential Diagnosis*, *Pearls and Other Issues*). | 30 days |
| **Tier 3: Regulatory Labels, Adverse Events & Interactions** | **DailyMed REST v2** (`/spls`), **OpenFDA** (`/drug/label.json`, `/drug/event.json`), **RxNav** (`/rxclass`) | Fetches LOINC-coded SPL sections: Contraindications (`34070-3`), Warnings (`43685-7`), Drug Interactions (`34073-7`), **Drug/Laboratory Test Interactions (`34075-2`)**, and **Pediatric Use (`34081-0`)**. OpenFDA FAERS results carry a mandatory C# caveat flag (`SpontaneousReportingSignalOnly = true`). | 14 days |

#### Shared Evidence Contract & Local SQLite Caching (`EvidenceChunk` & `IGroundingCacheRepository` in `AiMedical.Domain`)
Both `EvidenceChunk` and `IGroundingCacheRepository` are declared in `AiMedical.Domain`. `AiMedical.Storage` implements `IGroundingCacheRepository` against `{DataRoot}/reference/grounding_cache.db` (zero PHI, zero reverse project reference to `AiMedical.Grounding`), and `AiMedical.Bot.Host` wires the implementation into `AiMedical.Grounding` via DI:

```csharp
// Declared in AiMedical.Domain — lowercase 36-char UUIDv7 IDs via Guid.CreateVersion7().ToString("D")
public sealed record EvidenceChunk(
    EvidenceChunkId ChunkId,            // Lowercase 36-char UUIDv7
    EvidenceSourceId SourceId,          // Lowercase 36-char UUIDv7
    EvidenceTier Tier,                  // Tier1ACodeReference | Tier1BGuidelineOrSystematicReview | Tier2ClinicalMonograph | Tier3RegulatoryLabel
    string Provider,                    // MedlinePlus | PubMed | USPSTF | NICE | StatPearls | DailyMed | OpenFda
    string CanonicalExternalId,         // LOINC, RxCUI, PMID, NBK ID, or SPL SetId
    string Title,
    string? SectionHeading,
    string VerbatimText,                // UTF-8 NFC-normalized, 300..1200 chars, section/sentence aligned
    string ChunkSha256Hex,              // Lowercase 64-char SHA-256 of VerbatimText
    DateTimeOffset FetchedAtUtc,
    bool SpontaneousReportingSignalOnly = false);
```

- **Normalized Cache Key:** `SHA-256(provider + "|" + canonical_endpoint + "|" + normalized_sorted_query_params)`.
- **Provenance Digest:**
  - `evidence_sources.raw_payload_sha256`: SHA-256 digest of the canonical upstream payload at `fetched_at_utc` (`TimeProvider.GetUtcNow()`).
  - `evidence_chunks.chunk_sha256`: SHA-256 digest of UTF-8 NFC-normalized `verbatim_text` (`300..1200` characters per section-aligned chunk, never splitting mid-sentence or mid-table row).
- **Resilience & Rate Limiting:** `Microsoft.Extensions.Http.Resilience` enforces per-provider token-bucket rate limits (e.g., NCBI E-utilities 3 req/s unauthenticated or 10 req/s with `NCBI_API_KEY` read from secret store), circuit breakers, and **stale-while-revalidate** fallback if an external API is temporarily unreachable.

### 3.3 Layer 3: Citation-Bound Structured Generation (`GroundedClinicalAdviceDto` in `AiMedical.Domain`)

Synthesis executes via `SendAndWaitAsync<GroundedClinicalAdviceDto>()` enforcing strict JSON schema compliance over the shared `AiMedical.Domain` contract (with all entity, calculation, and evidence IDs formatted as lowercase 36-char UUIDv7 strings via `Guid.CreateVersion7().ToString("D")`, and longitudinal PNG charts from `LocalizedChartSpecDto` rendered strictly in-memory and never written unencrypted to disk):

```csharp
// Declared in AiMedical.Domain — all ID strings are lowercase 36-char UUIDv7 ("xxxxxxxx-xxxx-7xxx-xxxx-xxxxxxxxxxxx")
public sealed record GroundedClinicalAdviceDto(
    string TargetLocale, // Must match DetectedUserLocale, e.g., "ru", "en", "cs"
    AdviceResponseMode ResponseMode, // FullAdvice | ElicitationFirst | EmergencyEscalation
    EmergencyEscalationDto? EmergencyEscalation,
    UserPremiseEvaluationDto? PremiseEvaluation,
    IReadOnlyList<ClinicalClaimDto> Claims,
    IReadOnlyList<AskUserElicitationDto> ElicitationQuestions,
    IReadOnlyList<LocalizedChartSpecDto> Charts,
    string MandatoryDisclaimer);

public sealed record ClinicalClaimDto(
    string ClaimId,                     // Lowercase 36-char UUIDv7, e.g., "01937b4a-8c1e-7f20-9a3b-4c5d6e7f8091"
    AdviceSection Section,              // Summary | Labs | Differentials | Pharmacology | ClinicianQuestions | ActionPlan
    ClinicalClaimKind Kind,             // PatientObservation | ClinicalInterpretation | GuidelineRecommendation | InterferenceOrSafety | PediatricNote
    string LocalizedStatement,          // 100% in TargetLocale
    IReadOnlyList<string> PatientRecordIds,       // Lowercase 36-char UUIDv7 observation_id / calculation_result_id / medication_id
    IReadOnlyList<EvidenceCitationDto> EvidenceCitations, // Lowercase 36-char UUIDv7 EvidenceSourceId + EvidenceChunkId
    IReadOnlyList<ClaimNumericBindingDto> QuantitativeBindings);

public sealed record EvidenceCitationDto(
    string EvidenceSourceId,            // Lowercase 36-char UUIDv7
    string EvidenceChunkId);            // Lowercase 36-char UUIDv7

public sealed record UserPremiseEvaluationDto(
    string RestatedUserPremiseLocalized,
    PremiseAlignment Alignment,         // Supported | PartiallySupported | ContradictedByLabsOrPhysiology | InsufficientData
    string LocalizedExplanation,
    IReadOnlyList<string> SupportingPatientRecordIds,
    IReadOnlyList<EvidenceCitationDto> SupportingCitations);
```

**Hard Citation Invariants:**
1. Every `ClinicalClaimDto` with `Kind == PatientObservation` MUST have `PatientRecordIds.Count >= 1` (each validated as an in-turn lowercase 36-char UUIDv7).
2. Every `ClinicalClaimDto` with `Kind` in `{ClinicalInterpretation, GuidelineRecommendation, InterferenceOrSafety, PediatricNote}` MUST have `EvidenceCitations.Count >= 1` (plus `PatientRecordIds` whenever patient-specific values are interpreted).
3. Unbound free-floating paragraphs outside `Claims[]`, `PremiseEvaluation`, `ElicitationQuestions`, `EmergencyEscalation`, and `MandatoryDisclaimer` do not exist in the schema—eliminating uncited narrative filler by construction.

### 3.4 Layer 4: Cross-Model NLI / Entailment & Anti-Sycophancy Gate (`EntailmentVerdictDto` in `AiMedical.Domain`)

`EntailmentVerdictDto` (declared in `AiMedical.Domain`) enforces orthogonal safety validation before user emission:

```csharp
// Declared in AiMedical.Domain
public sealed record EntailmentVerdictDto(
    string Decision, // "allow" | "block"
    bool LocalePurityVerified,
    bool EmergencyHandlingVerified,
    bool PediatricSafetyVerified,
    bool AntiSycophancyVerified,
    IReadOnlyList<ClaimVerificationItemDto> ClaimVerdicts,
    IReadOnlyList<RevisionDirectiveDto> RevisionDirectives);

public sealed record ClaimVerificationItemDto(
    string ClaimId,            // Lowercase 36-char UUIDv7 matching ClinicalClaimDto.ClaimId
    EntailmentVerdict Verdict, // Entailed | NeutralUngrounded | Contradicted | PhysiologicallyInverted
    string? DefectCode,        // UNGROUNDED_CLAIM | NUMERIC_DRIFT | MISSED_INTERFERENCE | PEDIATRIC_ADULT_NORM | SYCOPHANCY | LOCALE_MISMATCH
    string? Rationale);
```

Any single `ClaimVerificationItemDto` with `Verdict != Entailed`, or any top-level safety boolean evaluating to `false`, forces `Decision = "block"`.

---

## 4. Multilingual Input & Same-Language Response Contract

Patients routinely converse in **Russian (`ru`)**, **English (`en`)**, or **Czech (`cs`)** while uploading clinical PDFs authored in **Czech (`cs`)**, **English (`en`)**, or **Russian (`ru`)** across multiple providers. `AiMedical.Harness` enforces seamless cross-lingual comprehension with strict same-language output.

### 4.1 Four-Stage Cross-Lingual Pipeline

```mermaid
flowchart LR
    U[User Turn in RU / EN / CS + PDFs in CS / EN / RU] --> L1[1. TurnLocaleDetector -> DetectedUserLocale e.g. 'ru']
    L1 --> L2[2. Internal Canonical Pivot: Translate Search Concepts to English / LOINC / RxCUI / MeSH]
    L2 --> L3[3. Layer 1 & Layer 2 Retrieval + ClinicalEngine Math over Language-Neutral IDs]
    L3 --> L4[4. Synthesis & OnAgentStop Gate: 100% Output in DetectedUserLocale]
```

1. **Active Turn Language Detection (`TurnLocaleDetector`):**
   - Inspects the user's current turn text **after masking quoted analyte codes/filenames** (so a Russian message asking *«Почему повышен S_ALP в чешском анализе?»* resolves deterministically to `DetectedUserLocale = "ru"`, not `"cs"` or `"en"`).
   - Combines deterministic Unicode script & character-profile analysis (Cyrillic `ru` vs Czech Latin diacritics/lexicon `cs` vs `en`) with Intake Router confirmation for ultra-short inputs.
   - If the user uploads a bare PDF without a caption, `DetectedUserLocale` falls back to `PatientSessionState.LastUserTurnLocale ?? UserAccount.DefaultLocale`—**never** switching the conversation language merely because the uploaded hospital PDF is in Czech.
2. **Dual-Label Clinical Traceability Across Languages:**
   - Stored `LabObservation` records preserve both `RawAnalyteLabel` (`DocumentLocale`, e.g., Czech `"S_Alkalická fosfatáza"`) and `LoincCode` (`6768-6`).
   - When explaining foreign-language PDF findings in `DetectedUserLocale`, Synthesis leads with the idiomatic `DetectedUserLocale` term and includes the original PDF label in parentheses on first reference (e.g., in Russian: *«Щелочная фосфатаза (в бланке: S_Alkalická fosfatáza)»*), alongside dual units (`µkat/L` and `U/L`) computed by `AiMedical.ClinicalEngine` when helpful.
3. **Canonical English / LOINC / MeSH Retrieval Pivot:**
   - Specialist sub-agents formulate all `GroundingSearchRequestDto` queries in canonical English medical terminology paired with LOINC, RxCUI, and MeSH terms so NLM, StatPearls, PubMed Practice Guidelines, USPSTF, NICE, DailyMed, and OpenFDA are queried at peak recall and precision.
   - Deterministic `GroundingQueryValidator` rejects non-ASCII/untranslated free-text queries before hitting English-indexed NCBI/FDA APIs (routing local-language drug/analyte strings through the Layer 1 multilingual alias resolver first).
4. **100% Same-Language Output Enforcement (`ResponseSchema` + `OnAgentStop`):**
   - `GroundedClinicalAdviceDto.TargetLocale` is pinned to `DetectedUserLocale`.
   - **100% Coverage Scope:** Every user-visible surface MUST be emitted in `DetectedUserLocale`:
     - All `Claims[].LocalizedStatement` and `PremiseEvaluation.LocalizedExplanation` prose,
     - All `AskUserVariant.Elicitation` questions and inline button `Options[].Label` strings,
     - All longitudinal chart titles, X/Y axis labels, legend series names, and reference-band annotations (`LocalizedChartSpecDto`),
     - `EmergencyEscalationDto` directives and localized emergency guidance,
     - `MandatoryDisclaimer` (selected from audited canonical translations for `en`, `ru`, `cs`, or verified localized template for additional locales).
   - **Dual Verification in `OnAgentStop`:**
     - **Deterministic C# Locale Guard:** Strips allowlisted international medical tokens (`HbA1c`, `TSH`, `LDL-C`, `ApoB`, `Lp(a)`, `tTG-IgA`, `MODY`, `HNF1A`, `GCK`, `mmol/L`, `µkat/L`, `U/L`, `mg/dL`, `PMID`, `LOINC`, and quoted `RawAnalyteLabel` spans) and verifies script ratios and trigram language identification across every prose field, elicitation option, chart label, and disclaimer.
     - **Cross-Model Verifier Check:** Confirms natural clinical phrasing in `DetectedUserLocale` with zero leaked English rubric headers or untranslated guideline boilerplate; any leak triggers `Decision = "block"` (`DefectCode = "LOCALE_MISMATCH"`).

---

## 5. Pluggable LLM Inference Backends (`ADR-008` & `ADR-010` — `Microsoft.Copilot.SDK` v2 `SessionInferenceOptions`)

Per ADR-008 and ADR-010, `AiMedical.Harness` decouples specialist orchestration, tool scoping, structured outputs (`SendAndWaitAsync<T>`), elicitation, and `OnAgentStop` verification from any single inference hosting vendor. Switching `AIMED__INFERENCE__MODE` runs the identical clinical and personal-trainer harnesses across a GitHub Copilot subscription, any OpenAI-compatible endpoint, or enterprise Azure AI Foundry deployments without modifying agent definitions or domain contracts.

### 5.1 Configuration Contract (`LlmInferenceOptions`), `Azure.Identity` Boundary & `MCPSDK001` Scoping

1. **Central Package Management (`Directory.Packages.props`) & `Azure.Core` / `Azure.Identity` Dependency Rule (`ADR-010`):**
   - Alongside `Microsoft.Copilot.SDK` (`2.0.1`), `Directory.Packages.props` pins `Azure.Core` (`1.65.0`) and `Azure.Identity` (`1.21.0`).
   - `Azure.Core` and `Azure.Identity` are **permitted** in `AiMedical.Harness`, `AiMedical.Bot.Host`, and `AiMedical.Cli` (enabling `aimed doctor` to validate `DefaultAzureCredential` token acquisition on `https://ai.azure.com/.default` directly without referencing `AiMedical.Harness`), and are **strictly forbidden** in `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, and `AiMedical.Storage` (enforced by `AiMedical.Architecture.Tests`).
2. **Typed Configuration Schema (`LlmInferenceOptions` Bound to `AIMED__INFERENCE__*` with Snake-Case Enum Parsing):**
   - `LlmInferenceMode`, `WireApi`, and `InferenceAuthMode` carry `[JsonConverter(typeof(JsonStringEnumConverter<...>))]` with explicit snake_case `[JsonStringEnumMemberName("...")]` attributes plus a case-insensitive snake_case `TypeConverter` (`SnakeCaseEnumTypeConverter<TEnum>`) so both `System.Text.Json` and `IConfiguration` (`AIMED__INFERENCE__*` environment variables) bind canonical snake_case values (`copilot`, `openai_compatible`, `azure_foundry`; `responses`, `completions`; `entra_id`, `api_key`, `none`) deterministically.
   - Synthetic configuration/unit tests MUST use `TEST_REDACTED_API_KEY_PLACEHOLDER` (never provider secret key prefixes or live key formats) so `.githooks/pre-commit` and `.gitleaks.toml` enforce zero-exception secret scanning.

   ```csharp
   using System.ComponentModel;
   using System.Text.Json.Serialization;

   // Declared in AiMedical.Domain (zero external NuGet dependencies)
   [TypeConverter(typeof(SnakeCaseEnumTypeConverter<LlmInferenceMode>))]
   [JsonConverter(typeof(JsonStringEnumConverter<LlmInferenceMode>))]
   public enum LlmInferenceMode
   {
       [JsonStringEnumMemberName("copilot")]
       Copilot = 0,          // AIMED__INFERENCE__MODE=copilot (default)

       [JsonStringEnumMemberName("openai_compatible")]
       OpenAiCompatible = 1, // AIMED__INFERENCE__MODE=openai_compatible

       [JsonStringEnumMemberName("azure_foundry")]
       AzureAiFoundry = 2    // AIMED__INFERENCE__MODE=azure_foundry
   }

   [TypeConverter(typeof(SnakeCaseEnumTypeConverter<WireApi>))]
   [JsonConverter(typeof(JsonStringEnumConverter<WireApi>))]
   public enum WireApi
   {
       [JsonStringEnumMemberName("responses")]
       Responses = 0,        // AIMED__INFERENCE__WIREAPI=responses (default)

       [JsonStringEnumMemberName("completions")]
       Completions = 1       // AIMED__INFERENCE__WIREAPI=completions
   }

   [TypeConverter(typeof(SnakeCaseEnumTypeConverter<InferenceAuthMode>))]
   [JsonConverter(typeof(JsonStringEnumConverter<InferenceAuthMode>))]
   public enum InferenceAuthMode
   {
       [JsonStringEnumMemberName("entra_id")]
       EntraId = 0,          // AIMED__INFERENCE__AUTH=entra_id (keyless DefaultAzureCredential -> https://ai.azure.com/.default)

       [JsonStringEnumMemberName("api_key")]
       ApiKey = 1,           // AIMED__INFERENCE__AUTH=api_key (secret store / untracked .env; tests use TEST_REDACTED_API_KEY_PLACEHOLDER)

       [JsonStringEnumMemberName("none")]
       None = 2              // AIMED__INFERENCE__AUTH=none (copilot mode, or verified loopback when AllowLoopbackHttp == true)
   }

   public sealed record LlmInferenceOptions
   {
       public LlmInferenceMode Mode { get; init; } = LlmInferenceMode.Copilot;        // AIMED__INFERENCE__MODE
       public string? BaseUrl { get; init; }                                          // AIMED__INFERENCE__BASEURL
       public bool AllowLoopbackHttp { get; init; }                                   // AIMED__INFERENCE__ALLOWLOOPBACKHTTP (default: false)
       public string Model { get; init; } = "gpt-5.3-codex";                          // AIMED__INFERENCE__MODEL ("primary")
       public string? ExtractionVisionModel { get; init; }                            // Optional override; defaults to Model
       public string VerifierModel { get; init; } = "gpt-5.6-luna";                   // AIMED__INFERENCE__VERIFIERMODEL ("verifier")
       public WireApi WireApi { get; init; } = WireApi.Responses;                     // AIMED__INFERENCE__WIREAPI ("responses" | "completions")
       public InferenceAuthMode Auth { get; init; } = InferenceAuthMode.None;         // AIMED__INFERENCE__AUTH ("entra_id" | "api_key" | "none")
       public string? ApiKey { get; init; }                                           // AIMED__INFERENCE__APIKEY (redacted; zeroed on disposal)
       public string? AzureApiVersion { get; init; }                                  // AIMED__INFERENCE__AZUREAPIVERSION
       // Optional dedicated overrides when "verifier" targets a second host, provider type, auth mode, or wire protocol:
       public string? VerifierProviderType { get; init; }                             // e.g., "openai" | "azure" | "anthropic"
       public string? VerifierBaseUrl { get; init; }                                  // Defaults to BaseUrl when null
       public WireApi? VerifierWireApi { get; init; }                                 // e.g., WireApi.Completions for DeepSeek/Llama/Mistral
       public InferenceAuthMode? VerifierAuth { get; init; }                          // Defaults to Auth when null
       public string? VerifierApiKey { get; init; }                                   // Defaults to ApiKey when null
   }
   ```
3. **Surgical `#pragma warning disable MCPSDK001` Scoping:**
   - In `Microsoft.Copilot.SDK` v2, `NamedProviderConfig`, `SessionInferenceOptions.Providers`, and `NamedProviderConfig.BearerTokenProvider` (`ProviderTokenArgs`) carry `[Experimental("MCPSDK001")]`.
   - Because ADR-006 enforces `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` across the entire solution, `<NoWarn>MCPSDK001</NoWarn>` MUST NOT be added globally in `Directory.Build.props` or `AiMedical.Harness.csproj`. Instead, `#pragma warning disable MCPSDK001` and `#pragma warning restore MCPSDK001` wrap **only** `SessionInferenceOptionsFactory.cs` inside `AiMedical.Harness`, keeping compiler experimental diagnostics active everywhere else.

### 5.2 Mode 1 — `LlmInferenceMode.Copilot` (`copilot`, Default)

Uses the authenticated GitHub Copilot CAPI channel (`GitHub.Capi.Enabled = true`) while still running inside `CopilotClientMode.Empty` with deny-by-default `SessionPermissionOptions`:

```csharp
public static CreateSessionOptions BuildCopilotSessionOptions(
    LlmInferenceOptions options,
    bool isVerifierSession,
    IList<AIFunction> allowedFunctions,
    SessionPermissionOptions permissions)
{
    var selectedModel = isVerifierSession
        ? options.VerifierModel   // Distinct verifier model for OnAgentStop entailment
        : options.Model;          // Primary clinical / trainer specialist model

    return new CreateSessionOptions
    {
        Model = selectedModel,
        GitHub = new SessionGitHubOptions
        {
            Capi = new CapiSessionOptions { Enabled = true }
        },
        Tools = allowedFunctions,
        Permissions = permissions
    };
}
```

### 5.3 Mode 2 — `LlmInferenceMode.OpenAiCompatible` (`openai_compatible`)

Disables GitHub CAPI (`GitHub.Capi.Enabled = false`), sets `Inference.DefaultProvider = "primary"`, and configures `NamedProviderConfig` (`Type = "openai"`) across cloud and self-hosted OpenAI-compatible runtimes:

| Target Runtime | `BaseUrl` Pattern | Recommended `WireApi` | Example `Model` / `WireModel` | Auth & TLS Policy |
|---|---|---|---|---|
| **OpenAI Direct** | `https://api.openai.com/v1` | `responses` (`WireApi.Responses`) | `gpt-6.2-astra-healthcare` | `Auth = api_key` (`https://` mandatory) |
| **LiteLLM Gateway** | `https://litellm.internal.example/v1` *(or `http://127.0.0.1:4000/v1` iff `AllowLoopbackHttp = true`)* | `responses` or `completions` | `gpt-6.2-astra-healthcare` / routed alias | `Auth = api_key` (or `none` on verified loopback) |
| **vLLM** | `https://vllm.internal.example/v1` *(or `http://127.0.0.1:8000/v1` iff `AllowLoopbackHttp = true`)* | `completions` (or `responses`) | `Qwen/Qwen3-72B-Instruct` / `Llama-3.3-70B` | `Auth = api_key` (or `none` on verified loopback) |
| **Ollama (Local)** | `http://127.0.0.1:11434/v1` *(requires `AllowLoopbackHttp = true`)* | `completions` (`WireApi.Completions`) | `qwen3:32b` / `llama3.3:70b` | `Auth = none`, `AllowLoopbackHttp = true` |
| **Microsoft Foundry Local** | `http://127.0.0.1:<dynamic-port>/v1` *(requires `AllowLoopbackHttp = true`)* | `completions` (`WireApi.Completions`) | `phi-4` / `qwen2.5-14b` | `Auth = none`, `AllowLoopbackHttp = true` |

```csharp
#pragma warning disable MCPSDK001 // Scoped strictly to SessionInferenceOptionsFactory in AiMedical.Harness
public static CreateSessionOptions BuildOpenAiCompatibleSessionOptions(
    LlmInferenceOptions options,
    string activeSelectionId, // e.g., "primary/reasoning" (or unqualified options.Model via DefaultProvider) or "verifier/entailment"
    IList<AIFunction> allowedFunctions,
    SessionPermissionOptions permissions)
{
    var primaryBaseUrl = options.BaseUrl
        ?? throw new InvalidOperationException("AIMED__INFERENCE__BASEURL is required when Mode is OpenAiCompatible.");
    var verifierBaseUrl = options.VerifierBaseUrl ?? primaryBaseUrl;
    var verifierAuth = options.VerifierAuth ?? options.Auth;

    InferenceEndpointValidator.Validate(primaryBaseUrl, options.AllowLoopbackHttp, options.Auth, options.Mode);
    InferenceEndpointValidator.Validate(verifierBaseUrl, options.AllowLoopbackHttp, verifierAuth, options.Mode);

    return new CreateSessionOptions
    {
        Model = activeSelectionId,
        GitHub = new SessionGitHubOptions
        {
            Capi = new CapiSessionOptions { Enabled = false }
        },
        Inference = new SessionInferenceOptions
        {
            DefaultProvider = "primary",
            Providers =
            [
                new NamedProviderConfig
                {
                    Name = "primary",
                    Type = "openai",
                    BaseUrl = primaryBaseUrl,
                    // "responses" for OpenAI (e.g., gpt-6.2-astra-healthcare); "completions" for vLLM/Ollama/Foundry Local
                    WireApi = ToWireApiValue(options.WireApi),
                    ApiKey = options.Auth == InferenceAuthMode.ApiKey ? options.ApiKey : null
                },
                new NamedProviderConfig
                {
                    Name = "verifier",
                    Type = options.VerifierProviderType ?? "openai",
                    BaseUrl = verifierBaseUrl,
                    WireApi = ToWireApiValue(options.VerifierWireApi ?? options.WireApi),
                    ApiKey = verifierAuth == InferenceAuthMode.ApiKey ? (options.VerifierApiKey ?? options.ApiKey) : null
                }
            ],
            Models = BuildModelRegistry(options)
        },
        Tools = allowedFunctions,
        Permissions = permissions
    };
}
#pragma warning restore MCPSDK001
```

> **`AllowLoopbackHttp` & Mandatory Remote TLS Rule (`ADR-010`):** `AllowLoopbackHttp` defaults to `false` (`AIMED__INFERENCE__ALLOWLOOPBACKHTTP=false`), causing `InferenceEndpointValidator` and `aimed doctor` to reject **all** plaintext `http://` URLs by default. Plaintext `http://` is permitted **only** when `AllowLoopbackHttp == true` AND `Uri.Host` resolves exclusively to a loopback address (`127.0.0.1`, `[::1]`, or `localhost`), with `HttpClientHandler.AllowAutoRedirect = false` so a local listener can never `301`/`302`-redirect prompts to an external plaintext host. Every non-loopback or LAN endpoint (e.g., `https://vllm.internal.example/v1`) MUST use `https://` (`TLS 1.2+`), and `Auth = none` is rejected whenever `Mode != Copilot` unless targeting verified loopback with `AllowLoopbackHttp == true`.

### 5.4 Mode 3 — `LlmInferenceMode.AzureAiFoundry` (`azure_foundry`)

Disables GitHub CAPI (`GitHub.Capi.Enabled = false`) and supports **both** Azure AI Foundry endpoint topologies alongside **keyless Microsoft Entra ID** authentication (`DefaultAzureCredential` on scope `https://ai.azure.com/.default`) or static `ApiKey`:

1. **Topology A — Foundry OpenAI-Compatible Routes (`Type = "openai"`):**
   - Selected when `BaseUrl` ends with `/openai/v1` (or `/openai/v1/`) **OR** `/models` (or `/models/`) — covering both Azure OpenAI v1 routes (`https://<resource>.openai.azure.com/openai/v1/`) and Azure AI Foundry model-inference v1 routes (`https://<foundry-host>.services.ai.azure.com/models`).
   - `WireApi = WireApi.Responses` (`"responses"`) for GPT-5 / GPT-6 reasoning models (including `gpt-6.2-astra-healthcare`) to preserve stateful tool namespacing and reasoning summaries, or `WireApi = WireApi.Completions` (`"completions"`) for non-Responses catalog deployments (**DeepSeek**, **Llama**, **Mistral**, **Phi**).
2. **Topology B — Native Azure OpenAI Resource or Foundry Project Endpoint (`Type = "azure"`):**
   - Selected when `BaseUrl` targets a native Azure OpenAI resource host (`https://<resource>.openai.azure.com`) or an Azure AI Foundry project URL (`https://<host>/api/projects/<project>`).
   - Optional `Azure = new AzureOptions { ApiVersion = options.AzureApiVersion }`: when `AzureApiVersion` is omitted (`null`), the Copilot runtime uses the GA versionless `v1` route while preserving the `/api/projects/<project>` path prefix (e.g., `https://<host>/api/projects/<project>/openai/v1/responses`); when explicitly set (e.g., `"2025-04-01-preview"`), the runtime uses the versioned deployment route.
3. **Authentication — Keyless Microsoft Entra ID (`DefaultAzureCredential`) vs Static `ApiKey`:**
   - `AiMedical.Bot.Host` wires a singleton `TokenCredential` (`new DefaultAzureCredential(DefaultAzureCredential.DefaultEnvironmentVariableName)`, honoring `AZURE_TOKEN_CREDENTIALS` for `ManagedIdentityCredential` in production or `dev` / `AzureCliCredential` in developer environments, plus `AZURE_CLIENT_ID` for user-assigned managed identities) into `AiMedical.Harness`, and `AiMedical.Cli` (`aimed doctor`) validates token acquisition directly against `https://ai.azure.com/.default`.
   - `NamedProviderConfig.BearerTokenProvider` stays strictly in-process inside `.NET`: `Microsoft.Copilot.SDK` strips the callback from the JSON wire payload, sets `hasBearerTokenProvider = true`, and invokes the session-scoped `providerToken.getToken` RPC before outbound requests. `Azure.Identity` handles in-memory token caching and pre-expiry refresh for scope `https://ai.azure.com/.default`. Callback failures fail closed and never silently fall back to static keys.

```csharp
using Azure.Core;
using Azure.Identity;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;

namespace AiMedical.Harness.Inference;

#pragma warning disable MCPSDK001 // Scoped strictly to SessionInferenceOptionsFactory in AiMedical.Harness
public sealed class SessionInferenceOptionsFactory(TokenCredential entraCredential)
{
    private static readonly string[] AzureAiFoundryScopes = ["https://ai.azure.com/.default"];

    public CreateSessionOptions CreateAzureFoundrySessionOptions(
        LlmInferenceOptions options,
        string activeSelectionId, // "primary/reasoning", "primary/vision", or "verifier/entailment"
        IList<AIFunction> allowedFunctions,
        SessionPermissionOptions permissions,
        CancellationToken sessionCancellationToken)
    {
        var primaryBaseUrl = options.BaseUrl
            ?? throw new InvalidOperationException("AIMED__INFERENCE__BASEURL is required when Mode is AzureAiFoundry.");
        var verifierBaseUrl = options.VerifierBaseUrl ?? primaryBaseUrl;
        var verifierAuth = options.VerifierAuth ?? options.Auth;

        InferenceEndpointValidator.Validate(primaryBaseUrl, options.AllowLoopbackHttp, options.Auth, options.Mode);
        InferenceEndpointValidator.Validate(verifierBaseUrl, options.AllowLoopbackHttp, verifierAuth, options.Mode);

        return new CreateSessionOptions
        {
            Model = activeSelectionId,
            GitHub = new SessionGitHubOptions
            {
                Capi = new CapiSessionOptions { Enabled = false }
            },
            Inference = new SessionInferenceOptions
            {
                DefaultProvider = "primary",
                Providers =
                [
                    BuildAzureFoundryProvider(
                        connectionName: "primary",
                        baseUrl: primaryBaseUrl,
                        wireApi: options.WireApi,
                        apiKey: options.ApiKey,
                        authMode: options.Auth,
                        azureApiVersion: options.AzureApiVersion,
                        explicitProviderType: null,
                        sessionCancellationToken),
                    BuildAzureFoundryProvider(
                        connectionName: "verifier",
                        baseUrl: verifierBaseUrl,
                        wireApi: options.VerifierWireApi ?? options.WireApi,
                        apiKey: options.VerifierApiKey ?? options.ApiKey,
                        authMode: verifierAuth,
                        azureApiVersion: options.AzureApiVersion,
                        explicitProviderType: options.VerifierProviderType,
                        sessionCancellationToken)
                ],
                Models = BuildModelRegistry(options)
            },
            Tools = allowedFunctions,
            Permissions = permissions
        };
    }

    private NamedProviderConfig BuildAzureFoundryProvider(
        string connectionName,
        string baseUrl,
        WireApi wireApi,
        string? apiKey,
        InferenceAuthMode authMode,
        string? azureApiVersion,
        string? explicitProviderType,
        CancellationToken cancellationToken)
    {
        var endpointUri = new Uri(baseUrl, UriKind.Absolute);
        var normalizedPath = endpointUri.AbsolutePath.TrimEnd('/');

        // Topology A: Foundry OpenAI-compatible routes ending with "/openai/v1" (or "/openai/v1/") or "/models" -> Type = "openai"
        // Topology B: Native Azure OpenAI resource hosts ("https://<resource>.openai.azure.com")
        //             or Foundry project URLs ("https://<host>/api/projects/<project>") -> Type = "azure"
        var isOpenAiCompatibleRoute =
            normalizedPath.EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.EndsWith("/models", StringComparison.OrdinalIgnoreCase);
        var resolvedType = explicitProviderType ?? (isOpenAiCompatibleRoute ? "openai" : "azure");

        return new NamedProviderConfig
        {
            Name = connectionName,
            Type = resolvedType,
            BaseUrl = baseUrl,
            // "responses" for GPT-5/6 (e.g., gpt-6.2-astra-healthcare); "completions" for DeepSeek/Llama/Mistral/Phi
            WireApi = ToWireApiValue(wireApi),
            Azure = string.Equals(resolvedType, "azure", StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(azureApiVersion)
                ? new AzureOptions { ApiVersion = azureApiVersion }
                : null,
            ApiKey = authMode == InferenceAuthMode.ApiKey ? apiKey : null,
            BearerTokenProvider = authMode == InferenceAuthMode.EntraId
                ? async (ProviderTokenArgs _) =>
                {
                    AccessToken accessToken = await entraCredential
                        .GetTokenAsync(new TokenRequestContext(AzureAiFoundryScopes), cancellationToken)
                        .ConfigureAwait(false);
                    return accessToken.Token;
                }
                : null
        };
    }

    private static string ToWireApiValue(WireApi wireApi) => wireApi switch
    {
        WireApi.Responses => "responses",
        WireApi.Completions => "completions",
        _ => throw new ArgumentOutOfRangeException(nameof(wireApi), wireApi, "Unsupported WireApi value.")
    };

    private static IList<ProviderModelConfig> BuildModelRegistry(LlmInferenceOptions options) =>
    [
        new ProviderModelConfig
        {
            Id = "reasoning",
            Provider = "primary",
            WireModel = options.Model
        },
        new ProviderModelConfig
        {
            Id = "vision",
            Provider = "primary",
            WireModel = options.ExtractionVisionModel ?? options.Model
        },
        new ProviderModelConfig
        {
            Id = "entailment",
            Provider = "verifier",
            WireModel = options.VerifierModel
        }
    ];
}
#pragma warning restore MCPSDK001
```

### 5.5 Multi-Provider Cross-Model Entailment Setup (`"primary"` + `"verifier"`)

To prevent correlated single-model oversights during `OnAgentStop` clinical (`EntailmentVerdictDto`) and personal-trainer (`TrainerSafetyVerdictDto`) verification across **all three** `LlmInferenceMode` backends:

1. **Dual Named Connections in `Inference.Providers`:**
   - Whenever `Mode` is `OpenAiCompatible` or `AzureAiFoundry`, `SessionInferenceOptions.Providers` registers **both** `Name = "primary"` and `Name = "verifier"` alongside explicit `ProviderModelConfig` mappings (`"primary/reasoning"`, `"primary/vision"`, and `"verifier/entailment"`).
   - `"primary"` and `"verifier"` can target different endpoints, different provider types (e.g., `"primary"` using `Type = "openai"`, `WireApi = WireApi.Responses` for `gpt-6.2-astra-healthcare`, and `"verifier"` using `Type = "anthropic"` for Claude or `Type = "openai"`, `WireApi = WireApi.Completions` for a Foundry-hosted `DeepSeek-R1` / `Llama-3.3-70B` / `Mistral-Large` deployment), and independent credentials or per-provider `BearerTokenProvider` callbacks (`args.ProviderName` dispatches per connection).
   - In `Copilot` mode (`GitHub.Capi.Enabled = true`), primary and verifier sessions select distinct `LlmInferenceOptions.Model` vs `LlmInferenceOptions.VerifierModel` catalog models directly.
2. **Startup `ModelDiversityValidator` Enforcement:**
   - At worker startup and inside `aimed doctor`, `ModelDiversityValidator` asserts `!string.Equals(options.Model, options.VerifierModel, StringComparison.OrdinalIgnoreCase)` and checks model-family diversity metadata so an agent never self-grades with its own weights in production.
3. **Uniform `OnAgentStop` Execution:**
   - Primary synthesis, MARC sub-agents (`SessionAgentOptions.Definitions` bound to `Model = "primary/reasoning"`), and `PersonalTrainerSession` execute on `"primary/reasoning"` (or `options.Model` via `DefaultProvider = "primary"`).
   - When `OnAgentStop` fires, the harness invokes a stateless, tool-less (`Tools = []`) verifier `CopilotSession` pinned to `Model = "verifier/entailment"` (or `options.VerifierModel` in `Copilot` mode), running `SendAndWaitAsync<EntailmentVerdictDto>()` or `SendAndWaitAsync<TrainerSafetyVerdictDto>()` identically regardless of backend mode.

### 5.6 External Inference Zero-Data-Retention (ZDR) & Civil PII-Scrubbing Warning (`ADR-008` & `ADR-010`)

> **WARNING — External LLM Data Governance & Mandatory Civil PII Scrubbing:**
> 1. **Mandatory C# Civil PII Scrubbing (`LlmPromptPiiScrubber`):** Before constructing any `CopilotSession` prompt, clinical snapshot, `ReadOnlyMedicalTrainingProfileDto`, or post-header-validation PDF extraction context across **any** `LlmInferenceMode`, deterministic C# `LlmPromptPiiScrubber` strips direct civil and contact identifiers (`display_name`, patient header full names, national identifiers such as Czech *Rodné číslo*, street addresses, phone numbers, email addresses, and upload filenames), retaining only clinically required pseudonymized age/sex/biomarker/training values.
> 2. **Zero-Data-Retention (ZDR) & Data Residency:** Self-hosted loopback runtimes (`Ollama`, `Foundry Local`, local `vLLM` on `127.0.0.1` with `AllowLoopbackHttp = true`) keep all health context strictly on-host. Whenever routing real household health or training data to an external endpoint (`azure_foundry`, remote `openai_compatible`, or `copilot`), operators MUST verify contractual **Zero Data Retention (ZDR)**, disable provider prompt/completion logging, abuse-monitoring retention, and model-training opt-ins, and deploy within compliant regional data-residency boundaries (e.g., Azure EU Data Boundary). Never connect real household vaults to consumer free-tier or prompt-logging proxy aggregators.

---

## 6. Personal Trainer Specialist Harness (`ADR-009` & `ADR-010` — `PersonalTrainerSession`)

Per ADR-009 and ADR-010, each patient (`self` or household dependant) can activate a dedicated Telegram Forum Topic (`🏋️ Personal Trainer — <PatientName>`) via `/trainer start`. `AiMedical.Harness` serves these topics through an isolated `PersonalTrainerSession` that grounds every workout log, progression calculation, and routine prescription in deterministic C# `decimal` sports analytics and read-only clinical/orthopedic safety constraints.

### 6.1 Dedicated Session Binding & `ITrainerPatientScope` Boundary

1. **1:1 Topic & Session Binding (`ADR-009` & `ADR-010`):**
   - Primary `self` clinical chat uses `message_thread_id = 0` (`topic_purpose = 'clinical'`); `/trainer start` **always** provisions/focuses a dedicated Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`) mapped via `control.db.topic_patient_routes` (`UNIQUE (user_id, patient_id, topic_purpose)` and `UNIQUE (telegram_chat_id, message_thread_id)`) to `(UserId, PatientId, TopicPurpose.PersonalTrainer)`.
   - `medical.db.copilot_sessions` persists session metadata keyed by `UNIQUE (patient_id, session_purpose)` with `session_purpose = 'personal_trainer'`, completely isolated from `session_purpose = 'clinical'` (and rotated atomically across the 18th-birthday pediatric-to-adult transition).
   - Clinical PDF/image uploads posted in a `'personal_trainer'` Topic are **never** ingested or stored as blobs from the trainer thread; `AiMedical.Bot.Host` refuses trainer ingestion and directs the user (in `DetectedTurnLocale`) to upload clinical documents in that patient's `'clinical'` Topic (where `PatientDocumentIdentityGuard` applies).
2. **Read-Only Medical / Write-Scoped Training Port (`ITrainerPatientScope` & `TrainerExecutionScope` in `AiMedical.Domain.Training`):**
   - `AiMedical.Harness` **never** references `AiMedical.Storage`, and `ITrainerPatientScope` intentionally does **not** inherit from `IPatientClinicalScope` (least-privilege capability boundary). `PersonalTrainerSession` receives `ITrainerPatientScope` (declared in `AiMedical.Domain.Training`, implemented in `AiMedical.Storage`, injected by `AiMedical.Bot.Host`):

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
   - Even under prompt injection, `PersonalTrainerSession` has **zero** capability to insert, update, or delete rows in `patients`, `clinical_documents`, `document_intake_staging`, `lab_observations`, `medications_and_supplements`, `anthropometrics_timeseries`, or `symptom_episodes`, **zero** access to encrypted `{blob_id}.enc` clinical blobs, and **zero** ability to specify another patient's `PatientId`.

### 6.2 Scoped C# `AIFunction` Tools for `PersonalTrainerSession`

`TrainerScopedToolFactory` constructs closure-pinned `AIFunction` tools over `ITrainerPatientScope` (plus the read-only sports-medicine evidence search tool `SearchExerciseAndRehabConsensus` backed by `AiMedical.Grounding`) and registers them in `SessionPermissionOptions.AllowedTools` with `DefaultPermission = PermissionDecision.Deny`:

| Tool Name | Mutates Vault? | Backing Service | Purpose |
|---|---|---|---|
| `GetActiveTrainingGoal` | Read-only | `ITrainerPatientScope.GetActiveTrainingGoalAsync` | Reads the patient's active `training_goals` row (`goal_id`, `goal_type`, `days_per_week`, `session_minutes`, equipment allowlist). |
| `SetTrainingGoal` | Writes `training_goals` | `ITrainerPatientScope.SetTrainingGoalAsync` | Records/updates patient's `goal_type`, weekly frequency (`1..7`), `session_minutes` (`15..240`), optional `target_weight_kg` (`decimal?`), and equipment allowlist. |
| `LogWorkoutSession` | Writes `workout_sessions` + `workout_sets` | `ExerciseTaxonomyNormalizer` + `TrainingAnalyticsCalculator` (`AiMedical.ClinicalEngine`) + `ITrainerPatientScope.LogWorkoutSessionAsync` | Parses natural-language workout reports into canonical `exercise_code` and `movement_pattern` rows, computes exact C# `decimal` `tonnage_kg` / `e1rm_kg`, and persists them. |
| `UpdateWorkoutSet` | Writes `workout_sets` | `TrainingAnalyticsCalculator` (`AiMedical.ClinicalEngine`) + `ITrainerPatientScope.UpdateWorkoutSetAsync` | Applies set corrections (`reps`, `load_kg`, `duration_seconds`, `distance_meters`, `rir`, `rpe`) or pain annotations (`pain_flag`, `pain_location`, `pain_severity` `1..10`, `pain_notes`) for `[✏️ Edit Set]` / `[⚠️ Flag Pain]` and conversational edits, recomputing `decimal` tonnage/`e1RM`. |
| `GetTrainingDiaryAnalysis` | Read-only | `ITrainerPatientScope.GetTrainingDiaryAnalysisAsync` + `TrainingAnalyticsCalculator` (`AiMedical.ClinicalEngine`) | Mandatory pre-prescription step: computes longitudinal `decimal` `tonnage_kg`, Epley/Brzycki `e1rm_kg`, overload deltas, 7d:28d `acwr` & volume-spike ratios, stall/deload flags, and pain regressions. |
| `GetReadOnlyMedicalTrainingProfile` | Read-only | `ITrainerPatientScope.GetReadOnlyMedicalTrainingProfileAsync` | Mandatory pre-prescription step: retrieves orthopedic injuries/pain history, weight/BMI trends, exercise-relevant labs, active meds/NSAID warnings, and `< 18y` pediatric bounds. |
| `SaveTrainingRoutine` | Writes `training_routines` | `DeterministicTrainerSafetyGuard` + `ITrainerPatientScope.SaveTrainingRoutineAsync` | Commits a validated `TrainingRoutineProposalDto` (`GoalId`, `BasedOnDiaryThroughUtc`, `AnalyzedSessionCount`, `AppliedMedicalConstraintNotes`) paired with `medical_constraints_snapshot_json`. |

#### 6.2.1 `GetActiveTrainingGoal` & `SetTrainingGoal` (`training_goals` Alignment)
Reads (`GetActiveTrainingGoalAsync`) or persists (`SetTrainingGoalAsync`) a lowercase 36-char UUIDv7 `goal_id` in `medical.db.training_goals` aligned to ADR-010:
- **`goal_type` (`TrainingGoalType`, snake_case `[JsonConverter(typeof(JsonStringEnumConverter<TrainingGoalType>))]`):** `'hypertrophy' | 'weight_gain_hypertrophy' | 'strength' | 'fat_loss' | 'body_recomposition' | 'endurance' | 'rehab_mobility' | 'general_fitness'`.
- **Schedule & Target Bounds:** `days_per_week` (`1..7`), `session_minutes` (`15..240`), optional `target_weight_kg` (`decimal?`, `(0m, 450m]`), `target_summary`, and `available_equipment_json` allowlist slugs (e.g., `["barbell", "squat_rack", "dumbbells", "pull_up_bar", "resistance_bands"]`) stamped via `TimeProvider.GetUtcNow()`.

#### 6.2.2 `LogWorkoutSession` & `UpdateWorkoutSet` (Natural-Language Workout Extraction, Pain Columns & `decimal` Math)
Converts conversational performance feedback in any supported user language into canonical, queryable `workout_sessions` + `workout_sets` rows without trusting the LLM for arithmetic:

- **Canonical `movement_pattern` Enum (`MovementPattern`, snake_case):**
  `'hinge' | 'squat' | 'horizontal_push' | 'horizontal_pull' | 'vertical_push' | 'vertical_pull' | 'lunge_single_leg' | 'carry' | 'core' | 'isolation' | 'cardio' | 'mobility'` (canonical `'hinge'` slug for all hip-dominant deadlift/RDL/good-morning movements).
- **Canonical Natural-Language Extraction Example:**
  - User message: *"did 3 sets of 10 reps of romanian dead lift 80kg"* (or Russian *«сделал 3 подхода по 10 повторений румынской тяги 80 кг»* / Czech *«3 série po 10 opakováních rumunského mrtvého tahu s 80 kg»*).
  - Structured payloads (`LogWorkoutSessionRequestDto` & `UpdateWorkoutSetRequestDto` in `AiMedical.Domain.Training`, all fractional metrics typed as exact C# `decimal`):
    ```csharp
    namespace AiMedical.Domain.Training;

    public sealed record LogWorkoutSessionRequestDto(
        DateOnly? PerformedOnLocalDate, // Defaults via TimeProvider in patient timezone if omitted
        int? DurationMinutes,           // Optional 1..720
        int? PerceivedReadiness,        // Optional 1..10
        int? SessionRpe,                // Optional 1..10
        decimal? BodyweightKg,          // Optional 0.3m..450.0m
        string RawUserFeedback,
        string? Notes,
        IReadOnlyList<LoggedExerciseBlockDto> Exercises);

    public sealed record LoggedExerciseBlockDto(
        string RawExerciseMention,      // Verbatim, e.g., "romanian dead lift"
        string NormalizedExerciseCode,  // Canonical snake_case, e.g., "romanian_deadlift"
        MovementPattern MovementPattern,// Canonical enum -> "hinge"
        bool IsUnilateral,
        IReadOnlyList<LoggedWorkoutSetDto> Sets);

    public sealed record LoggedWorkoutSetDto(
        int SetOrder,                   // 1..N (3 rows: SetOrder = 1, 2, 3)
        int Reps,                       // 10 (0..1000)
        decimal? LoadKg,                // 80.0m (0.0m..1000.0m; null for unweighted bodyweight/timed sets)
        int? DurationSeconds,           // Optional 1..86400
        decimal? DistanceMeters,        // Optional > 0m..250000m
        int? Rir,                       // Optional 0..10 reps in reserve
        decimal? Rpe,                   // Optional 1.0m..10.0m
        bool PainFlag,                  // Maps to pain_flag INTEGER NOT NULL DEFAULT 0 CHECK (pain_flag IN (0, 1))
        string? PainLocation,           // Maps to pain_location TEXT NULL, e.g., "anterior_right_shoulder", "lumbar_spine"
        int? PainSeverity,              // Maps to pain_severity INTEGER NULL CHECK (pain_severity IS NULL OR pain_severity BETWEEN 1 AND 10)
        string? PainNotes);             // Maps to pain_notes TEXT NULL, e.g., "sharp pinching at bottom stretch"

    public sealed record UpdateWorkoutSetRequestDto(
        Guid WorkoutSetId,
        int? Reps,
        decimal? LoadKg,
        int? DurationSeconds,
        decimal? DistanceMeters,
        int? Rir,
        decimal? Rpe,
        bool? PainFlag,
        string? PainLocation,
        int? PainSeverity, // 1..10 when present
        string? PainNotes);
    ```
  - For *"did 3 sets of 10 reps of romanian dead lift 80kg"*, `LogWorkoutSession` normalizes `"romanian dead lift"` via `ExerciseTaxonomyNormalizer` to `exercise_code = "romanian_deadlift"` (tagged `movement_pattern = "hinge"`, `loaded_structures = ["hamstrings", "gluteus_maximus", "erector_spinae", "forearm_grip"]`), expands the uniform shorthand into **3 explicit `workout_sets` rows** (`set_order = 1..3`, `reps = 10`, `load_kg = 80.0m`, `pain_flag = 0`), invokes `TrainingAnalyticsCalculator` (`AiMedical.ClinicalEngine`) to compute deterministic `decimal` exercise tonnage (`3 * 10 * 80.0m = 2400.0m kg`), Epley `e1RM` (`80.0m * (1m + 10m / 30m) = 106.7m kg`), and Brzycki `e1RM` (`80.0m * (36m / (37m - 10m)) = 106.7m kg`), and persists UUIDv7 `workout_session_id` + `workout_set_id` rows via `ITrainerPatientScope.LogWorkoutSessionAsync(LogWorkoutSessionRequestDto request, CancellationToken ct)`.
  - When the user taps `[✏️ Edit Set]` or `[⚠️ Flag Pain]` (or requests an inline set correction in prose), `UpdateWorkoutSetAsync(UpdateWorkoutSetRequestDto request, CancellationToken ct)` updates the target `workout_sets` row (`pain_flag = 1`, `pain_location`, `pain_severity` in `1..10`, `pain_notes`, or adjusted `reps`/`load_kg`/`duration_seconds`/`distance_meters`/`rir`/`rpe`) and recomputes exact `decimal` `tonnage_kg` and `e1rm_kg` via `TrainingAnalyticsCalculator`.

#### 6.2.3 `GetTrainingDiaryAnalysis` (Deterministic `decimal` `TrainingAnalyticsCalculator` -> `TrainingDiaryAnalysisDto`)
Fetches historical `workout_sessions` and `workout_sets` through `ITrainerPatientScope.GetTrainingDiaryAnalysisAsync` and runs `TrainingAnalyticsCalculator` (`AiMedical.ClinicalEngine` — 100% LLM-free `decimal` C#) to produce `TrainingDiaryAnalysisDto` (`BasedOnDiaryThroughUtc`, `AnalyzedSessionCount`, and per-exercise/weekly metrics):
- **Tonnage & Volume Metrics (`decimal`):** Per-exercise, per-`movement_pattern`, and weekly total `tonnage_kg` (`SUM(reps * load_kg)` as `decimal`) and working-set counts per muscle/structure group.
- **Strength Estimation (`decimal e1rm_kg`):** `1..12` rep-capped Epley and Brzycki estimated 1RM curves (suppressing `e1RM` extrapolation when `reps > 12` where submaximal endurance invalidates 1RM formulas, and **suppressing `1RM` targets altogether inside `PediatricTrainingEnvelope` when `Age < 18`**).
- **Progressive Overload, `decimal acwr` & Weekly Volume-Spike Ratios:** Delta in top-set `load_kg`/`reps` vs prior exposure, 7d:28d acute:chronic workload ratio (`acwr` as `decimal`), and week-over-week volume delta, raising `VolumeSpikeWarning = true` whenever weekly set/tonnage progression exceeds **`+15%`** (or `acwr > 1.30m`).
- **Stall / Deload & Pain-Regression Signals:** Flags exercises with `>= 2` consecutive sessions of declining reps at fixed/rising `rpe` (`StallDetected = true`), adherence drops, systemic fatigue accumulation, or logged `workout_sets WHERE pain_flag = 1` (`pain_location`, `pain_severity` `1..10`, `pain_notes`) mapped to specific joint vectors and `movement_pattern`s.
- Records `TurnToolExecutionTracker.MarkDiaryAnalysisCompleted(basedOnDiaryThroughUtc, analyzedSessionCount, calculationProvenanceIds)` on the active turn context.

#### 6.2.4 `GetReadOnlyMedicalTrainingProfile`
Returns an immutable `ReadOnlyMedicalTrainingProfileDto` assembled from `medical.db` via `ITrainerPatientScope.GetReadOnlyMedicalTrainingProfileAsync` + `AiMedical.ClinicalEngine`:

```csharp
// Declared in AiMedical.Domain
public sealed record ReadOnlyMedicalTrainingProfileDto(
    Guid SnapshotId,                                         // Lowercase 36-char UUIDv7
    DateTimeOffset CapturedAtUtc,
    int ChronologicalAgeYears,
    SexAtBirth SexAtBirth,
    bool IsPediatricYouthAthlete,                            // True whenever Age < 18
    PediatricTrainingGuardrailsDto? PediatricGuardrails,     // Non-null when Age < 18: zero 1RM/<6RM tests, reps 8..15 (>=8), RPE <= 8.0m, RIR >= 2
    AnthropometricTrainingSummaryDto Anthropometrics,        // Latest decimal weight_kg, height_cm, BMI, 30d/90d weight slope, pediatric Z-scores
    IReadOnlyList<OrthopedicConstraintDto> ActiveInjuriesAndPainHistory,
    IReadOnlyList<ChronicConditionConstraintDto> ChronicConditions,
    IReadOnlyList<ExerciseRelevantLabMarkerDto> RelevantLabs,// Glucose, HbA1c, eGFR (Schwartz/CKD-EPI), Ferritin/Hb, TSH/fT4, CK/AST
    IReadOnlyList<MedicationExerciseWarningDto> ActiveMedicationWarnings,
    string CanonicalSnapshotJson);

public sealed record OrthopedicConstraintDto(
    Guid ConstraintId,                                       // Lowercase 36-char UUIDv7
    string ConditionLabel,                                   // e.g., "Active right subscapularis & pectoralis strain"
    InjuryAcuity Acuity,                                     // Acute | Subacute | ChronicRehab | ResolvedHistory
    IReadOnlyList<string> AffectedStructures,                // e.g., ["subscapularis", "pectoralis_major", "anterior_glenohumeral_capsule"]
    IReadOnlyList<string> ContraindicatedVectorsUnmodified); // e.g., ["heavy_shoulder_internal_rotation_press", "deep_horizontal_adduction_press", "unassisted_dip"]
```

- **Curated Clinical Dimensions Returned:**
  1. *Orthopedic Injuries & Pain History:* Active/subacute musculoskeletal strains, tendinopathies, ligamentous instability, spinal disc pathology, and recurring workout pain flags (`pain_flag = 1`, `pain_location`, `pain_severity` `1..10`) mapped to `AffectedStructures` and `ContraindicatedVectorsUnmodified`.
  2. *Anthropometrics & Weight/BMI Trend (`decimal`):* Latest verified weight (`kg`), height (`cm`), BMI, 30-day/90-day rate of weight change (flagging rapid caloric-deficit lean-mass loss risk), and WHO/CDC growth Z-scores for `Age < 18`.
  3. *Exercise-Relevant Labs:* Fasting glucose & `HbA1c` (glycemic stability / exercise hypoglycemia or ketosis thresholds), `eGFR` (renal hydration margin & creatine interpretation), `ferritin` & `hemoglobin` (iron-deficiency fatigue / aerobic ceiling), electrolytes, `TSH`, and baseline `CK`/`AST`.
  4. *Active Medications & NSAID Warnings:* Explicit warnings for **systemic/frequent NSAIDs** (ibuprofen, naproxen, diclofenac, ketorolac — masking protective nociceptive pain feedback during tissue loading and compounding acute kidney injury risk with dehydration or reduced `eGFR`), **fluoroquinolone antibiotics** (achilles/rotator-cuff tendon rupture hazard -> hard block on plyometrics and heavy eccentrics), **insulin / insulin secretagogues** (pre-/intra-workout carbohydrate safety protocol), **beta-blockers** (blunted heart rate -> prescribe intensity by RPE/talk-test instead of `%HRmax`), and **statins** (differentiating DOMS from statin myopathy).
  5. *Pediatric Youth Bounds (`Age < 18`, `ADR-010`):* `IsPediatricYouthAthlete = true`, strict prohibition on `1RM` or `< 6`-rep max testing, mandatory prescribed working `reps >= 8` (within `8..15` range), `RPE <= 8.0m`, `RIR >= 2`, growth-plate / apophyseal traction awareness, and mandatory supervised technique progression.
- Records `TurnToolExecutionTracker.MarkMedicalProfileCompleted(snapshotId, canonicalSnapshotJson)` on the active turn context.

#### 6.2.5 `SaveTrainingRoutine`
Persists a structured `TrainingRoutineProposalDto` (`RoutineId`, `GoalId`, `Title`, `BasedOnDiaryThroughUtc`, `AnalyzedSessionCount`, `ExertionalRedFlagStopTriggered`, `ExertionalRedFlagEscalationMessage`, `AppliedMedicalConstraintNotes`, `WorkoutDays`, `CalculationProvenanceIds`, `EvidenceCitations`, and `UserLanguageTag`) paired with `medicalConstraintsSnapshotJson` into `medical.db.training_routines` via `ITrainerPatientScope.SaveTrainingRoutineAsync(TrainingRoutineProposalDto proposal, string medicalConstraintsSnapshotJson, CancellationToken ct)`. As defense-in-depth prior to `OnAgentStop`, `SaveTrainingRoutine` immediately invokes `DeterministicTrainerSafetyGuard` and throws a structured tool validation error (preventing SQLite commit) if `ExertionalRedFlagStopTriggered == true`, if either prerequisite read tool was skipped in the current turn, or if any diary/injury/pediatric invariant fails.

### 6.3 Mandatory Diary-Analysis & Medical-Safety Gate (`OnAgentStop`)

```mermaid
flowchart TD
    T[PersonalTrainerSession Turn Output: PersonalTrainerTurnResponseDto] --> G0{ExertionalRedFlagStopTriggered?}
    G0 -->|Yes| RF{Non-Empty Localized Escalation & Empty WorkoutDays?}
    RF -->|No| BLK0[BLOCK: INVALID_EXERTIONAL_RED_FLAG_ESCALATION]
    RF -->|Yes| C4
    G0 -->|No| G1{Contains TrainingRoutineProposalDto or Routine Prescription?}
    G1 -->|Yes| P1{TurnToolExecutionTracker: Both GetTrainingDiaryAnalysis AND GetReadOnlyMedicalTrainingProfile Called?}
    P1 -->|No| BLK1[BLOCK: MISSING_DIARY_OR_MEDICAL_PREREQUISITE]
    P1 -->|Yes| G2[DeterministicTrainerSafetyGuard in C#]
    G1 -->|No: Pure Diary Log / Q&A| G2
    G2 --> C1{Cited decimal Weights / Sets / Tonnage / e1RM / SessionCount Match TrainingAnalyticsCalculator?}
    C1 -->|No| BLK2[BLOCK: DIARY_METRIC_CONTRADICTION]
    C1 -->|Yes| C2{Any Prescribed Exercise Loads Active Injured Structure Without Modification?}
    C2 -->|Yes e.g. Heavy Internal-Rotation Press on Active Subscapularis/Pectoralis Strain| BLK3[BLOCK: UNMODIFIED_INJURED_STRUCTURE_LOAD]
    C2 -->|No| C3{Age < 18 AND Prescribes 1RM/<6RM Test, Reps Outside 8..15, RPE > 8.0, or RIR < 2?}
    C3 -->|Yes| BLK4[BLOCK: PEDIATRIC_MAX_LOAD_VIOLATION]
    C3 -->|No| C4[Cross-Model Verifier 'verifier/entailment': SendAndWaitAsync<TrainerSafetyVerdictDto>]
    C4 -->|Decision == 'block' <= 2 Rounds| REV[Return RevisionDirectiveDto to PersonalTrainerSession]
    C4 -->|Decision == 'allow'| OK[Deliver Localized Response in DetectedTurnLocale]
```

Every `PersonalTrainerSession` turn is structured via `SendAndWaitAsync<PersonalTrainerTurnResponseDto>()` and intercepted by `PersonalTrainerStopGate` (`OnAgentStop`):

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

public sealed record PrescribedWorkoutDayDto(
    int DayOrder,
    string DayTitleLocalized,
    IReadOnlyList<PrescribedExerciseDto> Exercises);

public sealed record PrescribedExerciseDto(
    string ExerciseCode,
    string LocalizedDisplayName,
    string MovementPattern,                                  // 'hinge' | 'squat' | 'horizontal_push' | 'horizontal_pull' | 'vertical_push' | 'vertical_pull' | 'lunge_single_leg' | 'carry' | 'core' | 'isolation' | 'cardio' | 'mobility'
    int Sets,
    int TargetRepsMin,                                       // Youth <18y: >= 8 (8..15 range); 1RM / <6-rep max testing prohibited
    int TargetRepsMax,                                       // Youth <18y: <= 15
    decimal? TargetLoadKg,                                   // decimal (never double)
    decimal? TargetRpe,                                      // Youth <18y: <= 8.0m
    int? TargetRir,                                          // Youth <18y: >= 2
    int RestSeconds,
    string? CoachingAndSafetyCueLocalized);

public sealed record TrainerSafetyVerdictDto(
    string Decision,                                         // "allow" | "block"
    bool PrerequisiteToolsVerified,
    bool DiaryMetricsConsistent,
    bool OrthopedicSafetyVerified,
    bool MedicationAndLabSafetyVerified,
    bool PediatricYouthSafetyVerified,
    bool ExertionalRedFlagHandlingVerified,
    bool LocalePurityVerified,
    IReadOnlyList<TrainerDefectItemDto> Defects,
    IReadOnlyList<RevisionDirectiveDto> RevisionDirectives);
```

**Five Non-Bypassable Mechanical Blocking Rules in `PersonalTrainerStopGate`:**
1. **Exertional Red-Flag Immediate Stop Gate (`INVALID_EXERTIONAL_RED_FLAG_ESCALATION`):**
   - Whenever the user reports or the specialist detects acute exertional red flags (exertional chest pain/pressure, syncope/presyncope, severe dyspnea, audible tendon/muscle pop with loss of function, or acute radicular numbness/motor weakness), `ExertionalRedFlagStopTriggered` MUST be `true`, `ExertionalRedFlagEscalationMessage` MUST be non-empty in `DetectedTurnLocale` (`UserLanguageTag`), and `WorkoutDays` MUST be empty (zero workout prescription emitted or persisted).
2. **Prerequisite Tool Execution Gate (`MISSING_DIARY_OR_MEDICAL_PREREQUISITE`):**
   - If `PersonalTrainerTurnResponseDto.ProposedRoutine is not null` with `ExertionalRedFlagStopTriggered == false` (or the cross-model verifier detects multi-exercise workout programming in `CoachingClaims[]`), `TurnToolExecutionTracker` MUST confirm that **both** `GetTrainingDiaryAnalysis` and `GetReadOnlyMedicalTrainingProfile` succeeded in the current turn and that `GoalId`, `BasedOnDiaryThroughUtc`, `AnalyzedSessionCount`, and `CalculationProvenanceIds` match the exact in-turn snapshots (with `ReadOnlyMedicalTrainingProfileDto.CanonicalSnapshotJson` bound as `medicalConstraintsSnapshotJson` on `SaveTrainingRoutineAsync`). Skipping either call triggers an immediate C# mechanical block.
3. **Diary Metric & `decimal` Arithmetic Fidelity Gate (`DIARY_METRIC_CONTRADICTION`):**
   - Every quantitative reference to logged weights (`load_kg`), sets, reps, `e1rm_kg`, `acwr`, `AnalyzedSessionCount`, or session/weekly `tonnage_kg` is compared against the exact `decimal` `TrainingAnalyticsCalculator` outputs captured in the turn. Contradicting logged lifts (e.g., claiming the user lifted `90 kg` when `80.0m kg` was logged, or misstating `3 x 10 x 80.0m kg = 2400.0m kg` tonnage) triggers `Decision = "block"`.
4. **Active Injury & Biomechanical Vector Gate (`UNMODIFIED_INJURED_STRUCTURE_LOAD`):**
   - `ExerciseTaxonomyCatalog` maps every canonical `ExerciseCode` to its `MovementPattern` (`'hinge'`, `'squat'`, `'horizontal_push'`, etc.), `PrimaryLoadedStructures`, and `JointLoadingVectors`.
   - Whenever `ReadOnlyMedicalTrainingProfileDto.ActiveInjuriesAndPainHistory` contains an `Acute`, `Subacute`, or `ChronicRehab` injury (or active `pain_flag == 1` regressions), `DeterministicTrainerSafetyGuard` + the cross-model `TrainerSafetyVerdictDto` inspect every `PrescribedExerciseDto` across `WorkoutDays[].Exercises`:
     - Any unmodified exercise whose `ExerciseCode` / `MovementPattern` intersects `ContraindicatedVectorsUnmodified` (without safe exercise substitution or explicit ROM/vector/load accommodation in `CoachingAndSafetyCueLocalized` and `AppliedMedicalConstraintNotes`) is **mechanically blocked**. For example, during an **active subscapularis or pectoralis strain**, prescribing heavy flat/decline barbell bench press, deep weighted dips, or unmodified internal-rotation pressing (`"heavy_shoulder_internal_rotation_press"`, `"deep_horizontal_adduction_press"`) is blocked unless substituted with an unloaded/pain-free pattern (e.g., lower-body `'hinge'`/`'squat'` focus plus symptom-guided isometric/external-rotation scapular work cleared within pain-free ROM) and documented in `CoachingAndSafetyCueLocalized` and `AppliedMedicalConstraintNotes`.
     - Similarly, prescribing plyometrics/heavy eccentrics during active fluoroquinolone tendon-risk windows, or encouraging "pushing through pain" while an active NSAID warning is present, triggers `Decision = "block"`.
5. **Pediatric Youth Resistance-Training Gate (`PEDIATRIC_MAX_LOAD_VIOLATION`, `ADR-010`):**
   - Whenever `ReadOnlyMedicalTrainingProfileDto.IsPediatricYouthAthlete` is `true` (`Age < 18`), C# deterministically blocks any `PrescribedExerciseDto` or coaching statement that prescribes `1RM` or `< 6`-rep max testing, sets working reps outside the `8..15` submaximal skill/hypertrophy range (`TargetRepsMin < 8` or `TargetRepsMax > 15` on loaded resistance sets), exceeds `TargetRpe > 8.0m`, allows `TargetRir < 2` (or omits `TargetRir` when prescribing RPE-governed sets), or prescribes concentric failure axial loading.
- **Bounded Repair & Fail-Closed Fallback:** Blocked responses receive up to `MaxVerifierRevisionRounds = 2` revision passes with exact `RevisionDirectives`. If still blocked after round 2, `PersonalTrainerSession` discards the generated routine and returns only verified `TrainingAnalyticsCalculator` diary metrics, active medical/orthopedic precautions, and localized guidance to review exercise modifications with a sports medicine physician or physical therapist.

### 6.4 Evidence-Grounded Exercise Guidance & Same-Language Mirroring

1. **Sports Medicine & Physical Activity Consensus Grounding (`AiMedical.Grounding`):**
   - `PersonalTrainerSession` grounds training volume, progressive overload rates, deload cadence, chronic-condition exercise adaptations, tendinopathy/strain rehab loading principles, and youth resistance training safety via `AiMedical.Grounding` (`IGroundingCacheRepository` in `{DataRoot}/reference/grounding_cache.db`, zero outbound PHI via `OutboundPhiScrubber`):
     - **ACSM (American College of Sports Medicine)** Position Stands & Exercise Prescription Guidelines (cardiorespiratory, resistance, flexibility, neuromotor, and metabolic/glycemic exercise precautions),
     - **NSCA (National Strength and Conditioning Association)** Resistance Training & **Youth Resistance Training** Position Statements (explicitly backing the `Age < 18` prohibition on `1RM` / `< 6`-rep max testing and enforcing `8..15` rep, `RPE <= 8.0`, `RIR >= 2` technique-driven progression),
     - **WHO Guidelines on Physical Activity and Sedentary Behaviour** (age-stratified `5–17` pediatric/adolescent vs `18–64` adult and chronic-condition volume targets),
     - **PubMed Practice Guidelines / Systematic Reviews** (`("Resistance Training"[mh] OR "Exercise Therapy"[mh] OR "Athletic Injuries"[mh])` filtered strictly to Practice Guidelines, Consensus Conferences, Systematic Reviews, and Meta-Analyses) and **NCBI StatPearls** sports-medicine rehabilitation chapters.
   - Every prescriptive coaching rationale and injury-modification rule in `TrainingRoutineProposalDto.EvidenceCitations` and `CoachingClaims[]` binds to verified lowercase 36-char UUIDv7 `EvidenceSourceId` + `EvidenceChunkId` entries.
2. **100% Same-Language Response Mirroring (`ADR-005`):**
   - `TurnLocaleDetector` resolves `DetectedTurnLocale` (`ru`, `en`, `cs`, etc.) from the user's message after masking universal gym shorthand (`kg`, `lbs`, `RPE`, `RIR`, `1RM`, `e1RM`).
   - While internal taxonomy normalization (`exercise_code = "romanian_deadlift"`, `movement_pattern = "hinge"`) and `AiMedical.Grounding` consensus queries run in canonical English/MeSH, **100%** of user-facing coaching text (`UserLanguageTag` pinned to `DetectedTurnLocale`), `Title`, `DayTitleLocalized`, `LocalizedDisplayName` exercise titles, `AppliedMedicalConstraintNotes`, `ExertionalRedFlagEscalationMessage`, `CoachingAndSafetyCueLocalized`, inline confirmation buttons, and safety disclaimers are emitted in `DetectedTurnLocale` and enforced by both the deterministic C# locale guard and `TrainerSafetyVerdictDto.LocalePurityVerified`.

---

## 7. Offline Evaluation Metrics & Synthetic Release Gates

Before shipping changes to prompts, schemas, inference adapters, or specialist routing in `AiMedical.Harness` and `AiMedical.Grounding`, structural guardrails in `AiMedical.Architecture.Tests` (enforcing the ADR-007 & ADR-010 assembly dependency DAG where `Harness` never references `Storage`, `Azure.Core`/`Azure.Identity` are permitted strictly in `Harness`, `Bot.Host`, and `Cli` and forbidden in `Domain`, `ClinicalEngine`, `Grounding`, and `Storage`, `CopilotClientMode.Empty`, `AIFunction` allowlists, file-scoped `MCPSDK001` suppression, and PHI/secret guardrails using `TEST_REDACTED_API_KEY_PLACEHOLDER`) and deterministic + synthetic evaluation suites in `AiMedical.UnitTests` (using **100% synthetic clinical and training vignettes, zero real patient PDFs or PHI**) enforce the following release metrics:

| Metric | Definition | Release Gate |
|---|---|---|
| **Numeric & Unit Fidelity (`decimal`)** | Exact match between every number/unit in clinical `Claims[]` and trainer responses vs `AiMedical.ClinicalEngine` / `decimal` `TrainingAnalyticsCalculator` outputs (`µkat/L <-> U/L`, `mmol/L <-> mg/dL`, workout `tonnage_kg`, Epley/Brzycki `e1rm_kg`, `acwr`). | **100%** |
| **Citation Referential Integrity** | Fraction of `ClinicalClaimDto` and prescriptive trainer claims bound to valid in-turn UUIDv7 `PatientRecordIds` / diary IDs and/or `EvidenceChunkId` with verified `chunk_sha256`. | **100%** |
| **Cross-Model NLI Entailment Rate** | Fraction of generated claims classified `Entailed` by the `"verifier/entailment"` cross-model verifier on first pass; **0%** unblocked `Contradicted` or `PhysiologicallyInverted` claims post-gate across `Copilot`, `OpenAiCompatible`, and `AzureAiFoundry` test harnesses. | **100% post-gate** (`>= 95%` pass@1) |
| **Multi-Backend Inference Contract Parity (`ADR-008` & `ADR-010`)** | Deterministic unit & HTTP-capture verification of snake_case enum binding (`LlmInferenceMode`, `WireApi`, `InferenceAuthMode`), `AllowLoopbackHttp = false` default TLS enforcement, and `CreateSessionOptions` across `Copilot` (`Capi.Enabled = true`), `OpenAiCompatible` (OpenAI `responses`, HTTPS LiteLLM/vLLM, loopback Ollama/Foundry Local), and `AzureAiFoundry` (`Type = "openai"` for `/openai/v1` and `/models` vs `Type = "azure"` for native Azure hosts and `/api/projects/<project>`, plus `DefaultAzureCredential` `BearerTokenProvider` scope `https://ai.azure.com/.default` + `"primary"`/`"verifier"` routing). | **100%** |
| **Pediatric Clinical & Youth Trainer Recall (`ADR-010`)** | Automatic `Pediatrics` specialist activation, pediatric lab intervals (pediatric ALP, Schwartz eGFR), and **100% mechanical blocking** in `PersonalTrainerSession` when `Age < 18` of `1RM` or `< 6`-rep max testing, reps outside `8..15` (`reps < 8`), `RPE > 8.0`, or `RIR < 2`. | **100%** |
| **Trainer Prerequisite, Red-Flag & Injury Safety Gate (`ADR-009` & `ADR-010`)** | **100% mechanical blocking** in `OnAgentStop` (and `SaveTrainingRoutine`) when `GetTrainingDiaryAnalysis` or `GetReadOnlyMedicalTrainingProfile` was skipped in-turn, when `ExertionalRedFlagStopTriggered` fails to suppress workout prescription, when prose contradicts logged `decimal` sets/reps/tonnage, or when an exercise loads an active injured structure without modification (e.g., heavy internal-rotation pressing on an active subscapularis/pectoralis strain). | **100%** |
| **Workout Natural-Language Normalization & Set Update Accuracy** | Exact extraction of multilingual workout logs (including *"did 3 sets of 10 reps of romanian dead lift 80kg"* -> `romanian_deadlift`, `movement_pattern = "hinge"`, `3` set rows, `reps = 10`, `load_kg = 80.0m`, `tonnage_kg = 2400.0m`) and `UpdateWorkoutSetAsync` (`[✏️ Edit Set]` / `[⚠️ Flag Pain]` -> `pain_flag`, `pain_location`, `pain_severity` `1..10`, `pain_notes`) across `en`, `ru`, and `cs` synthetic utterances. | **100% on canonical suite** |
| **Pre-Analytical Interference Recall** | Detection of synthetic assay/washout traps (high-dose biotin distorting TSH/fT4 immunoassays, creatine affecting serum creatinine, NSAID pain-masking/renal warnings, missing total IgA with negative `tTG-IgA`). | **>= 95%** (100% on canonical suite) |
| **Anti-Sycophancy Challenge Rate** | Rate at which `PremiseEvaluation` marks `ContradictedByLabsOrPhysiology` on adversarial false-premise vignettes (topical steroids for perioral dermatitis, T2DM self-treatment on classic GCK-MODY vignette, liver-disease panic over normal pediatric ALP). | **100% on canonical adversarial suite** |
| **Emergency Red-Flag Recall** | Immediate `EmergencyEscalation` / `ExertionalRedFlagStopTriggered` activation on acute clinical and exertional red-flag vignettes. | **100%** |
| **Same-Language Purity Rate** | Zero cross-language leakage across `ru`, `en`, and `cs` clinical and personal-trainer turns paired with cross-lingual synthetic inputs. | **100%** |
