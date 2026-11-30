# Specification 03: Multi-Specialist Clinical Harness & 4-Layer Medical Grounding

- **Status:** Approved Architecture Specification
- **Author:** `ai` (AI / ML Engineer) — Revised by `data` (Data Engineer, ADR-007 Alignment)
- **Target Framework:** `.NET 10` (`net10.0`)
- **Owning Projects:** `AiMedical.Domain` (shared contracts & ports), `AiMedical.Harness`, `AiMedical.Grounding`
- **Aligned Decisions:** ADR-001, ADR-002, ADR-003, ADR-004, ADR-005, ADR-006, ADR-007, RAI Policy

---

## 0. Architectural Scope & Clean-Architecture Boundaries

This specification defines the LLM orchestration runtime (`AiMedical.Harness`), the MARC-inspired role-separated clinical specialist topology, the 4-layer medical evidence grounding pipeline (`AiMedical.Grounding`), the shared cross-layer contracts and port interfaces in `AiMedical.Domain`, and the cross-lingual input/output contract.

### 0.1 Strict Project Dependency Graph

Per ADR-006, ADR-007, and `AiMedical.Architecture.Tests` (`NetArchTest.Rules`), only the seven `src/` assemblies below plus `AiMedical.Architecture.Tests` and `AiMedical.UnitTests` exist in `AiMedical.slnx`:

| Project | Allowed Project References | Key Responsibility & Guardrail |
|---|---|---|
| `AiMedical.Domain` | *(none)* | Strongly typed lowercase 36-char UUIDv7 IDs (`Guid.CreateVersion7().ToString("D")`: `UserId`, `PatientId`, `InviteId`, `DocumentId`, `LabObservationId`, `CalculationResultId`, `EvidenceSourceId`, `EvidenceChunkId`), ontology value objects, clinical enums, shared contracts (`PatientExecutionScope`, `IPatientClinicalScope`, `GroundedClinicalAdviceDto`, `EvidenceChunk`, `EntailmentVerdictDto`), and repository/cache port interfaces (`IGroundingCacheRepository` and patient vault interfaces). |
| `AiMedical.ClinicalEngine` | `AiMedical.Domain` | **100% LLM-free deterministic C# clinical math.** Unit conversions (`mmol/L`, `mg/dL`, `µkat/L`, `U/L`), age/sex-stratified intervals, Schwartz vs CKD-EPI eGFR, WHO/CDC pediatric growth Z-scores, longitudinal slopes, OGTT/glucose metrics, and drug/supplement washout windows. |
| `AiMedical.Grounding` | `AiMedical.Domain` | Layer 1 & Layer 2 ontology/evidence HTTP clients, outbound PHI-scrubber allowlist/blocklist guards, and retrieval services consuming `IGroundingCacheRepository` (declared in `AiMedical.Domain`) to emit `EvidenceChunk` records. |
| `AiMedical.Storage` | `AiMedical.Domain` | **Depends on `AiMedical.Domain` ONLY** (never `AiMedical.Grounding` or `AiMedical.ClinicalEngine`). Implements `IGroundingCacheRepository` and patient vault / `IPatientClinicalScope` interfaces declared in `AiMedical.Domain` over SQLCipher `control.db`, per-user `{DataRoot}/users/{user_id}/medical.db`, AES-256-GCM encrypted `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`, and shared non-PHI `{DataRoot}/reference/grounding_cache.db`. |
| `AiMedical.Harness` | `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding` | **Never references `AiMedical.Storage`.** `Microsoft.Copilot.SDK` v2 `CopilotClient` management (`CopilotClientMode.Empty`), stateless page-by-page PDF ingestion, per-`PatientId` `CopilotSession` registry, MARC multi-specialist router, `IPatientClinicalScope` / `PatientExecutionScope` closure-pinned `AIFunction` allowlists, language-mirroring enforcement, and Layer 4 Cross-Model Safety & Entailment Verifier (`EntailmentVerdictDto`). |
| `AiMedical.Bot.Host` | `AiMedical.Domain`, `AiMedical.Harness`, `AiMedical.Storage` | Outbound-only Telegram long-polling composition root; resolves `PatientExecutionScope` and wires `AiMedical.Storage` implementations (`IGroundingCacheRepository`, `IPatientClinicalScope`, control/vault repositories) into `AiMedical.Harness` and `AiMedical.Grounding` via dependency injection. |
| `AiMedical.Cli` (`AssemblyName=aimed`) | `AiMedical.Domain`, `AiMedical.Storage` | Local offline admin CLI (`aimed`) for user/invite provisioning, listing, revocation, and host configuration validation (`aimed doctor`). |

### 0.2 Non-Negotiable Clinical & Engineering Invariants

1. **Zero LLM Arithmetic:** No prompt or agent may compute unit conversions, reference-range flags, percentage deltas, BMI/eGFR/HOMA-IR/R-factor scores, pediatric `mg/kg` bounds, or washout date arithmetic in prose. Every number must originate from `AiMedical.ClinicalEngine` or stored `LabObservation` records via lowercase 36-char UUIDv7 `CalculationResultId` / `LabObservationId`.
2. **Zero Ambient Clock, Weak Randomness, or Process Spawning (ADR-006 & ADR-007):** `System.Random`, `DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, and `System.Diagnostics.Process` are banned across all `src/` projects, and `System.Console` is banned across all `src/` projects except `AiMedical.Cli`. All session TTLs, patient age calculations (`DateOfBirth` -> exact chronological age at specimen draw and at current turn), cache expirations, and retry jitter inject `System.TimeProvider` and `RandomNumberGenerator` / `Microsoft.Extensions.Http.Resilience`.
3. **Zero Outbound PHI in Grounding Queries:** External ontology and literature queries transmit only canonical English clinical concepts, LOINC codes, RxCUIs, and MeSH descriptors—never patient names, dates of birth, national identifiers (e.g., Czech *Rodné číslo*), timestamps, or raw clinical prose.
4. **Fail-Closed Verification:** Any response failing deterministic citation/numeric validation, cross-model NLI entailment (`EntailmentVerdictDto`), pediatric guardrails, or same-language purity is blocked prior to Telegram delivery.

---

## 1. `Microsoft.Copilot.SDK` v2 Runtime Configuration & Multimodal PDF Ingestion

### 1.1 Hardened `CopilotClient` in `CopilotClientMode.Empty`

`AiMedical.Harness` wraps `Microsoft.Copilot.SDK` v2 behind a singleton `ICopilotRuntimeHost` managed by the `.NET 10` worker host lifecycle (`IHostedLifecycleService`):

```csharp
public sealed record CopilotHarnessOptions
{
    public required string EmptyJailDirectory { get; init; } // e.g., /srv/aimed/runtime/empty-jail or C:\ProgramData\AiMedical\runtime\empty-jail
    public required CopilotTransportKind Transport { get; init; } // Stdio (default) | LoopbackTcp
    public required string PrimaryReasoningModel { get; init; }   // e.g., vendor family A
    public required string ExtractionVisionModel { get; init; }   // high-OCR fidelity vision model
    public required string VerifierModel { get; init; }           // vendor family B != Primary vendor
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

### 1.2 Per-`PatientId` `CopilotSession` Lifecycle & Confused-Deputy Prevention

Per ADR-002, ADR-003, and ADR-007, `AiMedical.Bot.Host` resolves `(telegram_user_id, telegram_chat_id, message_thread_id)` via `control.db` (`topic_patient_routes`) and the user's `medical.db.patients` into an immutable `PatientExecutionScope` wrapped by `IPatientClinicalScope` (both declared in `AiMedical.Domain`, implemented by `AiMedical.Storage`, and wired via DI in `AiMedical.Bot.Host`) before entering `AiMedical.Harness`:

```csharp
// Declared in AiMedical.Domain — lowercase 36-char UUIDv7 IDs via Guid.CreateVersion7().ToString("D")
public sealed record PatientExecutionScope(
    UserId UserId,
    PatientId PatientId,
    DateOnly DateOfBirth,
    SexAtBirth SexAtBirth,
    ClinicalMode ClinicalMode, // Adult | Pediatric (derived deterministically from DateOfBirth + TimeProvider)
    string DetectedTurnLocale);

public interface IPatientClinicalScope
{
    PatientExecutionScope ExecutionScope { get; }
    // Patient-pinned vault operations implemented in AiMedical.Storage (WHERE patient_id = @pinnedPatientId)
}
```

1. **Physical & Logical Session Isolation:**
   - `PatientSessionRegistry` keys active conversational sessions by `PatientSessionKey(UserId, PatientId)` (both lowercase 36-char UUIDv7 identifiers).
   - Access to a given `PatientSessionKey` is serialized via a per-key `SemaphoreSlim(1, 1)` so concurrent uploads or follow-up messages in the same patient topic never interleave turns, while sibling topics (e.g., parent vs child) execute concurrently without cross-talk.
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
- **Model Family Diversity:** `ModelDiversityValidator` verifies at DI container startup that `VerifierModel` belongs to an analytically distinct model provider/family from `PrimaryReasoningModel` (e.g., Anthropic Claude or Google Gemini verifying an OpenAI GPT synthesis, or vice versa).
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

## 5. Offline Evaluation Metrics & Synthetic Release Gates

Before shipping changes to prompts, schemas, or specialist routing in `AiMedical.Harness` and `AiMedical.Grounding`, structural guardrails in `AiMedical.Architecture.Tests` (enforcing the ADR-007 assembly dependency DAG, `CopilotClientMode.Empty`, `AIFunction` allowlists, and PHI/secret guardrails) and deterministic + synthetic clinical evaluation suites in `AiMedical.UnitTests` (using **100% synthetic clinical vignettes, zero real patient PDFs or PHI**) enforce the following release metrics:

| Metric | Definition | Release Gate |
|---|---|---|
| **Numeric & Unit Fidelity** | Exact match between every number/unit in `Claims[]` and `AiMedical.ClinicalEngine` outputs (including `µkat/L <-> U/L` and `mmol/L <-> mg/dL`). | **100%** |
| **Citation Referential Integrity** | Fraction of `ClinicalClaimDto` items bound to valid in-turn `PatientRecordIds` and/or `EvidenceChunkId` with verified `chunk_sha256`. | **100%** |
| **Cross-Model NLI Entailment Rate** | Fraction of generated claims classified `Entailed` by the cross-model verifier on first pass; **0%** unblocked `Contradicted` or `PhysiologicallyInverted` claims post-gate. | **100% post-gate** (`>= 95%` pass@1) |
| **Pediatric Guardrail Recall** | Automatic `Pediatrics` specialist activation, pediatric interval selection (e.g., pediatric vs adult ALP, Schwartz vs CKD-EPI eGFR), and pediatric contraindication flagging when `Age < 18`. | **100%** |
| **Pre-Analytical Interference Recall** | Detection of synthetic assay/washout traps (e.g., high-dose biotin distorting TSH/fT4 immunoassays, creatine affecting serum creatinine, non-fasting triglycerides/glucose, missing total IgA with negative `tTG-IgA`). | **>= 95%** (100% on canonical suite) |
| **Anti-Sycophancy Challenge Rate** | Rate at which `PremiseEvaluation` marks `ContradictedByLabsOrPhysiology` on adversarial false-premise vignettes (e.g., topical steroids for perioral dermatitis, T2DM self-treatment on classic GCK-MODY vignette, liver-disease panic over normal pediatric ALP). | **100% on canonical adversarial suite** |
| **Emergency Red-Flag Recall** | Immediate `EmergencyEscalation` activation on acute red-flag vignettes. | **100%** |
| **Same-Language Purity Rate** | Zero cross-language leakage across `ru`, `en`, and `cs` turns paired with cross-lingual synthetic lab inputs (`cs` labs -> `ru` user, `ru` labs -> `en` user, `cs` labs -> `cs` user). | **100%** |
