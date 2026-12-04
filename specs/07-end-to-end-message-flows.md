# End-to-End Message Flows & Clinical Context Pipeline

This document maps every runtime message flow in `ai-medical` starting from **Incoming message** (`BotUpdateDispatcher.DispatchUpdateAsync`) through routing, database/vault side effects, LLM context hydration, safety verification, and outbound Telegram delivery.

> **Legend (used across all diagrams):**
> - **Blue boxes** — entry / processing stages
> - **Amber boxes** — persistent side effects (SQLCipher `control.db`, per-user SQLCipher `medical.db`, AES-256-GCM `blobs/*.enc`, audit log)
> - **Purple boxes** — LLM / Copilot SDK calls and external PHI-firewalled grounding HTTP calls
> - **Green boxes** — outbound Telegram responses, streaming drafts, pins, deletes, charts
> - **Red boxes** — security blocks, silent drops, red-flag emergency short-circuits

---

## Quick Answer: How Do Uploaded Labs & Medical Results Enter LLM Context?

When you upload a PDF/photo, the binary is sealed to `blobs/<id>.enc` (AES-256-GCM) and **never sent raw to an LLM**. Instead, `DeterministicPdfExtractor` writes:
1. Normalized analytes into `medical.db.lab_observations` (LOINC code, canonical UCUM unit, numeric value, reference range, abnormal flag, specimen date).
2. National-ID-redacted narrative text into `medical.db.clinical_documents.extracted_redacted_text`.

On **every clinical/specialty turn**, your data enters the LLM context through **two paths** (both scrubbed by `LlmPromptPiiScrubber` so names, DOBs, national IDs, and contacts become `[PATIENT]` / `[DOB_REDACTED]`):
1. **Upfront deterministic hydration (`HydrateDeterministicTurnBaselineAsync` -> `ClinicalTurnLedger` -> `BuildLedgerContextPrompt`):**
   - Up to **100** `lab_observations`, **10** verified `clinical_documents` (up to **4,000 chars** scrubbed excerpt each), active `medications_and_supplements`, **20** `anthropometrics_timeseries`, **20** `symptom_episodes`, `patients` allergies/chronic conditions/age/sex, deterministic `ClinicalEngine` pre-calculations (age, Biotin/drug-lab interferences, Schwartz/CKD-EPI eGFR), and up to **8** prefetched biomedical `EvidenceChunk.VerbatimExcerpt`s (up to **700 chars** each) are injected directly into the `ScrubbedUserPrompt` for Stage 2 (`ClinicalLabAnalyst`), Stage 3 (Specialists), and Stage 4 (`ClinicalSynthesis`).
2. **On-demand scoped tools (`ClinicalScopedToolFactory`):**
   - During a turn, the model can call closure-pinned tools (`get_patient_clinical_snapshot`, `get_lab_observations`, `get_clinical_document_excerpts`, `get_medications`, `get_anthropometrics`, `get_symptom_episodes`, `ClinicalEngine` calculators, `search_biomedical_evidence`, `consult_specialist_persona`) — all filtered through `LlmPromptPiiScrubber` and recorded in `ClinicalTurnLedger`.
3. **Personal Trainer isolation (`ITrainerPatientScope`):**
   - The Personal Trainer **cannot** read raw `lab_observations` or `clinical_documents` text directly. It receives only a distilled read-only medical safety snapshot (`get_readonly_medical_training_profile`: injury/orthopedic/medication/glycemic flags) plus the workout diary (`training_goals`, `workout_sessions`, `workout_sets`), and can consult local clinical personas via `consult_specialist_persona`.

---

## Flow 1: Ingress, Security Gates & Routing

Every Telegram update (`Message`, `CallbackQuery`, `ManagedBotUpdated`, `StoppedMessageGeneration`) enters `BotUpdateDispatcher.DispatchUpdateAsync` from either the coordinator polling loop or a managed specialist bot worker.

```mermaid
flowchart TD
    IN(["Incoming message / Telegram Update"]) --> STOP_CHK{"StoppedMessageGeneration?"}
    STOP_CHK -- Yes --> CANCEL_DRAFT["DraftGenerationCoordinator.TryStopGeneration<br/>Cancels active turn CancellationTokenSource"]
    CANCEL_DRAFT --> DONE_STOP(["Return immediately (bypasses turn lock)"])

    STOP_CHK -- No --> INGRESS_LOCK["Acquire per-chat _chatIngressGate"]
    INGRESS_LOCK --> DEDUP{"control.db.processed_updates<br/>TryRecordProcessedUpdateAsync"}
    DEDUP -- Duplicate --> DROP_DUP(["Skip duplicate silently"])

    DEDUP -- New --> PRIV_CHK{"IsPrivateChat?"}
    PRIV_CHK -- No --> LEAK_CHK{"Contains leaked /start token?"}
    LEAK_CHK -- Yes --> BURN_TOK["SIDE EFFECT: control.db.onboarding_invites<br/>state = revoked_leaked_in_group<br/>+ security_audit_events"]
    LEAK_CHK -- No --> AUDIT_NONPRIV["SIDE EFFECT: control.db.security_audit_events<br/>unauthorized_update_dropped"]
    BURN_TOK --> SILENT_DROP(["Silent drop (0 outbound calls)"])
    AUDIT_NONPRIV --> SILENT_DROP

    PRIV_CHK -- Yes --> SENDER_CHK{"Human sender & valid IDs?"}
    SENDER_CHK -- No --> AUDIT_UNAUTH["SIDE EFFECT: control.db.security_audit_events<br/>unauthorized_update_dropped"] --> SILENT_DROP

    SENDER_CHK -- Yes --> BIND_CHK{"Active control.db.telegram_bindings?"}
    BIND_CHK -- No --> START_TOK{"Well-formed /start token & rate-limit ok?"}
    START_TOK -- No --> AUDIT_REJ["SIDE EFFECT: control.db.security_audit_events<br/>invite_rejected / unauthorized_update_dropped"] --> SILENT_DROP
    START_TOK -- Yes --> FLOW2(["Enqueue on _chatTurnGate -> Flow 2: Onboarding"])

    BIND_CHK -- Yes --> STATUS_CHK{"Account active or pending?"}
    STATUS_CHK -- Suspended / Revoked --> AUDIT_REV["SIDE EFFECT: security_audit_events<br/>unauthorized_update_dropped"] --> SILENT_DROP

    STATUS_CHK -- Active / Pending --> ELI_CHK{"Matches pending mid-turn elicitation?"}
    ELI_CHK -- Yes --> ELI_RESOLVE["PendingElicitationCoordinator.TryResolveFastPathAsync<br/>Resolves awaiting TaskCompletionSource<br/>+ AnswerCallbackQuery"]
    ELI_RESOLVE --> DONE_ELI(["Unblocks in-flight LLM turn immediately"])

    ELI_CHK -- No --> MBOT_CHK{"ManagedBotUpdate payload?"}
    MBOT_CHK -- Yes --> FLOW7_MB(["Enqueue -> Flow 7: Register Managed Bot"])

    MBOT_CHK -- No --> TURN_LOCK["Enqueue FIFO on per-chat _chatTurnGate<br/>ExecuteAuthorizedTurnWithErrorBoundaryAsync"]
    TURN_LOCK --> PENDING_CHK{"Account status == PendingOnboarding?"}
    PENDING_CHK -- Yes --> AUTO_ACT["Auto-activate account & provision topics (Flow 2)"] --> CB_CHK
    PENDING_CHK -- No --> CB_CHK{"CallbackQuery?"}

    CB_CHK -- Yes --> CB_ROUTE["DispatchCallbackQueryAsync:<br/>topic:add:* -> Flow 7<br/>dep:* / utop:* -> Dependant / Topic Bind<br/>qdoc:* -> Flow 3 Quarantine Resolution<br/>chart:* -> Clinical PNG Chart<br/>wset:* / tprg:* -> Flow 5 Trainer Inline"]

    CB_CHK -- No --> GLOBAL_CMD{"Global command or active thread wizard?"}
    GLOBAL_CMD -- "/cancel" --> CMD_CANCEL["Clear wizards & cancel elicitation<br/>Send confirmation"]
    GLOBAL_CMD -- "/help" --> CMD_HELP["Send Rich Markdown Help Card"]
    GLOBAL_CMD -- "/agents" --> FLOW7_AG(["Flow 7: Managed Specialist Bots Card"])
    GLOBAL_CMD -- "/consult" --> FLOW6(["Flow 6: Explicit Local Persona Consultation"])
    GLOBAL_CMD -- "/patients" --> CMD_PAT["List household patients & routes<br/>+ Add Dependant button"]
    GLOBAL_CMD -- "/topics or root /start" --> CMD_TOP["Ensure General Physician + Personal Trainer topics<br/>Send Rich Care Team Workspace Hub"]
    GLOBAL_CMD -- "/dependant" --> CMD_DEP["Start/advance dependant wizard<br/>or inline create dependant + Forum Topic"]
    GLOBAL_CMD -- "Active wizard reply" --> WIZ_ADV["Advance dependant or workout edit/pain prompt"]

    GLOBAL_CMD -- No --> DED_BOT{"Arrived on Dedicated Managed Bot?"}
    DED_BOT -- Yes --> DED_DISPATCH["Route directly to DedicatedBotPersona:<br/>PersonalTrainer -> Flow 5<br/>GeneralPhysician / Nutritionist / Diabetologist -> Flow 4"]

    DED_BOT -- No --> ROUTE_LOOKUP{"Resolve control.db.topic_patient_routes<br/>(chatId, messageThreadId)"}
    ROUTE_LOOKUP -- "Found: PersonalTrainer" --> FLOW5(["Flow 5: Personal Trainer"])
    ROUTE_LOOKUP -- "Found: Clinical / Nutritionist / Diabetologist" --> FLOW4(["Flow 4: Clinical / Specialty Consultation or Flow 3 Upload"])
    ROUTE_LOOKUP -- "Unmapped & threadId == 0" --> ROOT_FALLBACK["Ensure self topics & route as General Physician (Flow 3 / Flow 4)"]
    ROUTE_LOOKUP -- "Unmapped & threadId &gt; 0" --> BLOCK_UNMAPPED["SIDE EFFECT: security_audit_events (unmapped_topic_blocked)<br/>Send bind-to-dependant / register-dependant buttons"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class BURN_TOK,AUDIT_NONPRIV,AUDIT_UNAUTH,AUDIT_REJ,AUDIT_REV,BLOCK_UNMAPPED db
    class CMD_CANCEL,CMD_HELP,CMD_PAT,CMD_TOP,ELI_RESOLVE tg
    class SILENT_DROP,DROP_DUP err
```

---

## Flow 2: Onboarding (`/start <token>`) & Workspace Provisioning

```mermaid
flowchart TD
    IN(["Incoming message: /start &lt;token&gt;"]) --> REDEEM["control.db: RedeemInviteAtomicallyAsync<br/>Constant-time SHA-256 verify<br/>Mark invite redeemed + insert telegram_bindings"]
    REDEEM -- Invalid / Expired / Used --> FAIL_RATE["Record failed attempt in BotSessionStateStore<br/>Silent drop"]

    REDEEM -- Redeemed --> DEL_START["TELEGRAM SIDE EFFECT: DeleteMessageIfPossibleAsync<br/>Removes /start &lt;token&gt; from Telegram cloud"]
    DEL_START --> PROV_VAULT["SIDE EFFECT: Provision & migrate SQLCipher<br/>users/&lt;userId&gt;/medical.db (schema v2) + blobs/"]
    PROV_VAULT --> SELF_ROW["SIDE EFFECT: medical.db.patients<br/>Insert unconfirmed Self profile (no rigid DOB wizard)"]

    SELF_ROW --> CREATE_GP["TELEGRAM SIDE EFFECT: CreateForumTopicAsync<br/>'General Physician — Name' (iconColor: Blue 0x6FB9F0)"]
    CREATE_GP --> ACTIVATE["SIDE EFFECT: control.db<br/>ActivateAccountOnboardingAsync:<br/>accounts.status = active<br/>topic_patient_routes (Self, clinical -> gpThreadId)<br/>security_audit_events (onboarding_completed)"]

    ACTIVATE --> PIN_GP["TELEGRAM SIDE EFFECT: SendRichMessageAsync<br/>Welcome card in General Physician topic<br/>+ PinChatMessageIfPossibleAsync"]

    PIN_GP --> CREATE_PT["TELEGRAM SIDE EFFECT: CreateForumTopicAsync<br/>'Personal Trainer — Name' (iconColor: Green 0x8EEE98)"]
    CREATE_PT --> ROUTE_PT["SIDE EFFECT: control.db.topic_patient_routes<br/>Upsert (Self, personal_trainer -> ptThreadId)<br/>+ security_audit_events (topic_route_bound)"]
    ROUTE_PT --> PIN_PT["TELEGRAM SIDE EFFECT: SendTextMessageAsync<br/>Trainer welcome card in Personal Trainer topic<br/>+ PinChatMessageIfPossibleAsync"]

    PIN_PT --> HUB["TELEGRAM OUTBOUND: SendRichMessageAsync (root thread #0)<br/>Care Team Workspace Hub with 1-tap URL buttons:<br/>Open General Physician | Open Personal Trainer<br/>Add Nutritionist Topic | Add Diabetologist Topic"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class REDEEM,PROV_VAULT,SELF_ROW,ACTIVATE,ROUTE_PT db
    class DEL_START,CREATE_GP,PIN_GP,CREATE_PT,PIN_PT,HUB tg
    class FAIL_RATE err
```

---

## Flow 3: Medical Document / Lab PDF / Photo Upload & Identity Quarantine

Shows exactly how a lab report or hospital PDF is verified, encrypted, parsed into `lab_observations` and `clinical_documents.extracted_redacted_text`, or quarantined on identity mismatch.

```mermaid
flowchart TD
    IN(["Incoming message: PDF or Photo attachment<br/>(in Clinical/Generalist/Specialty topic)"]) --> SIZE_CHK{"FileSizeBytes &lt;= 20 MiB?"}
    SIZE_CHK -- No --> ERR_SIZE["TELEGRAM OUTBOUND: File exceeds 20 MB notice"]

    SIZE_CHK -- Yes --> TYPING["TELEGRAM SIDE EFFECT: StartTypingPulseAsync"]
    TYPING --> DL["DownloadFileToMemoryAsync into byte[] in RAM<br/>(zero plaintext temp files on disk)"]
    DL --> MAGIC{"Magic bytes match<br/>PDF / PNG / JPEG / WebP / TIFF?"}
    MAGIC -- No --> ZERO1["CryptographicOperations.ZeroMemory(rawBytes)"] --> ERR_TYPE["TELEGRAM OUTBOUND: Unsupported file type notice"]

    MAGIC -- Yes --> SHA["Compute SHA-256 hex digest"]
    SHA --> DUP_CHK{"SHA-256 already in<br/>medical.db.clinical_documents?"}
    DUP_CHK -- Yes --> ZERO2["ZeroMemory(rawBytes)"] --> ERR_DUP["TELEGRAM OUTBOUND: Already stored notice"]

    DUP_CHK -- No --> SEAL["SIDE EFFECT: AesGcmEncryptedBlobStore.SaveEncryptedAsync<br/>Encrypt in RAM -> users/&lt;userId&gt;/blobs/&lt;blobId&gt;.enc<br/>(AES-256-GCM with per-account HKDF key + patient AAD)"]
    SEAL --> EXTRACT["DeterministicPdfExtractor.ExtractAsync (in RAM):<br/>- FlateDecode / PNG-TIFF predictor decompression<br/>- Header patient name, DOB & national ID redaction<br/>- Inline & tabular EN/RU/CS lab row extraction<br/>- Redacted full narrative text lines"]
    EXTRACT --> ZERO3["FINALLY: CryptographicOperations.ZeroMemory(rawBytes)"]

    ZERO3 --> ID_EVAL{"PdfPatientIdentityEvaluator.Evaluate<br/>against active patient & household"}

    ID_EVAL -- "Direct Match / Unconfirmed Self /<br/>Single-patient no-conflict" --> DEMO_CONF{"Unconfirmed Self & PDF has DOB?"}
    DEMO_CONF -- Yes --> UPD_SELF["SIDE EFFECT: medical.db.patients<br/>Confirm DateOfBirth & append verified name alias"]
    DEMO_CONF -- No --> NORM_LABS
    UPD_SELF --> NORM_LABS["Normalize each extracted lab row:<br/>- EmbeddedLoincRxNormCatalog -> LOINC code<br/>- UcumUnitConverter -> canonical UCUM unit<br/>- ReferenceIntervalEvaluator (lab / CALIPER pediatric / adult)<br/>- Abnormal flag (N / L / LL / H / HH)"]

    NORM_LABS --> COMMIT_DB["SIDE EFFECT: medical.db (atomic tx)<br/>CommitVerifiedDocumentWithObservationsAsync:<br/>1. INSERT clinical_documents (+ extracted_redacted_text)<br/>2. INSERT lab_observations (all normalized rows)"]
    COMMIT_DB --> AUDIT_OK["SIDE EFFECT: control.db.security_audit_events<br/>pdf_identity_verified"]
    AUDIT_OK --> RICH_SUM["TELEGRAM OUTBOUND: SendRichMessageAsync<br/>Markdown lab table (Analyte | Value | Flag)<br/>+ collapsible Clinical Notice<br/>+ inline button 'View Trend Chart' (chart:&lt;loinc&gt;)"]
    RICH_SUM --> CAPTION_CHK{"Message also had a text question caption?"}
    CAPTION_CHK -- Yes --> CHAIN_FLOW4(["Immediately triggers Flow 4 Clinical Consultation<br/>with newly persisted labs & document text in context"])
    CAPTION_CHK -- No --> END_OK(["Done"])

    ID_EVAL -- "Hard DOB Conflict /<br/>Household Mismatch /<br/>Unrecognized Name / Missing DOB" --> STAGE["SIDE EFFECT: medical.db.document_intake_staging<br/>StageQuarantinedDocumentAsync (resolution_state = awaiting_user)<br/>+ control.db.security_audit_events (pdf_identity_quarantined)<br/>+ Register 8-char token in BotSessionStateStore"]
    STAGE --> PROMPT_Q["TELEGRAM OUTBOUND: SendTextMessageAsync<br/>Quarantine prompt with allowed buttons only:<br/>- Hard DOB mismatch: Route to Dependant | Add Family Member | Discard<br/>  (NO 'Import Anyway' override allowed)<br/>- Soft mismatch: Confirm Alias / Confirm | Route | Discard"]

    PROMPT_Q --> CB_Q(["Incoming CallbackQuery: qdoc:&lt;token&gt;:&lt;action&gt;"])
    CB_Q -- discard --> ACT_DISC["SIDE EFFECT: Delete blobs/&lt;id&gt;.enc<br/>staging.resolution_state = discarded<br/>+ security_audit_events (pdf_identity_discarded)"] --> EDIT_Q["Edit message: Discarded"]
    CB_Q -- route --> ACT_ROUTE["Verify target dependant DOB compatibility<br/>Reseal AES-GCM blob with target patient AAD<br/>Ensure dependant Forum Topic -> Commit to target patient<br/>+ security_audit_events (pdf_identity_rerouted)"] --> EDIT_R["Edit message: Routed to Dependant Topic"]
    CB_Q -- newdep --> ACT_NEWDEP["Start dependant wizard linked to quarantine token<br/>On completion: create dependant + topic + commit"]
    CB_Q -- "alias / nohdr (soft only)" --> ACT_CONF["Optionally append verified alias to patients<br/>staging.resolution_state = committed<br/>CommitVerifiedDocumentWithObservationsAsync"] --> EDIT_C["Edit message: Confirmed"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class SEAL,UPD_SELF,COMMIT_DB,AUDIT_OK,STAGE,ACT_DISC,ACT_ROUTE,ACT_CONF db
    class TYPING,RICH_SUM,PROMPT_Q,EDIT_Q,EDIT_R,EDIT_C tg
    class ERR_SIZE,ERR_TYPE,ERR_DUP err
```

---

## Flow 4: Clinical & Specialty Consultation — How Labs & Documents Enter LLM Context

Covers **General Physician**, **Diabetologist**, and **Nutritionist** (whether in a Private-Chat Forum Topic, root thread `#0`, or a dedicated Managed Specialist Bot).

```mermaid
flowchart TD
    IN(["Incoming message: Clinical / Nutrition / Diabetes question"]) --> START_DRAFT["TELEGRAM SIDE EFFECT: DraftGenerationCoordinator<br/>SendMessageDraftAsync (text = empty, canStop = true)<br/>Shows native Telegram 'Thinking...' animation + Stop button<br/>+ StartTypingPulseAsync"]
    START_DRAFT --> NAMES["Load household names & doc header names<br/>for LlmPromptPiiScrubber blocklist"]
    NAMES --> HUB_INIT["Create LocalPersonaConsultationHub (MaxDepth = 2)<br/>& scoped IElicitationBridge"]
    HUB_INIT --> STAGE_BASE["STREAMING DRAFT: sendRichMessageDraft<br/>'Persona: reviewing medical record and clinical context...'"]

    STAGE_BASE --> HYDRATE["HYDRATE FROM SQLCIPHER medical.db -> ClinicalTurnLedger:<br/>1. patients (profile, DOB, sex, allergies, chronic conditions)<br/>2. lab_observations (up to 100 rows: LOINC, canonical value, unit, flag)<br/>3. clinical_documents (top 10 verified docs + extracted_redacted_text up to 4000 chars)<br/>4. medications_and_supplements (active & recent regimens)<br/>5. anthropometrics_timeseries (up to 20 rows)<br/>6. symptom_episodes (up to 20 ongoing rows)"]

    HYDRATE --> PRECALC["DETERMINISTIC ClinicalEngine PRECOMPUTATION (zero LLM math):<br/>- ChronologicalAge & Pediatric (&lt;18y) vs Adult mode<br/>- EvaluateLabInterferences (e.g., Biotin 72h washout)<br/>- ComputeEgfrAuto (Bedside Schwartz &lt;18y / CKD-EPI 2021 &gt;=18y)<br/>Store provenance IDs in ClinicalTurnLedger"]

    PRECALC --> SESS_DB["SIDE EFFECT: medical.db.copilot_sessions<br/>Upsert session binding if missing or pediatric/adult mode changed"]

    SESS_DB --> REDFLAG{"ClinicalRedFlagDetector.Detect<br/>Acute symptom or panic lab?"}
    REDFLAG -- Yes --> EMERG_SHORT["Short-circuit LLM! Build immediate localized emergency directive (112/155/911)"] --> FORMAT_OUT

    REDFLAG -- No --> SCRUB["LlmPromptPiiScrubber.Scrub<br/>Replaces names, DOBs, national IDs, phones, emails<br/>with [PATIENT] / [DOB_REDACTED]"]

    SCRUB --> STAGE1["LLM STAGE 1: ClinicalTriageRouter<br/>(Primary model, ReasoningEffort = low)<br/>Tools: get_patient_clinical_snapshot, get_lab_observations,<br/>get_medications, get_anthropometrics, get_symptom_episodes,<br/>update_patient_demographics"]
    STAGE1 -. "if user shared DOB/sex/allergy" .-> DEMO_WR["SIDE EFFECT: medical.db.patients<br/>Update demographics/allergies/chronic conditions<br/>(confirmed DOB is immutable)"]
    STAGE1 --> ELI_NEED{"RequiresClarificationBeforeAdvice?"}
    ELI_NEED -- Yes --> ELI_ASK["TELEGRAM SIDE EFFECT: Send clarifying question + inline choices<br/>Awaits user reply resolved via Flow 1 elicitation fast-path<br/>Scrubs reply -> appends [Clarification] to prompt"]
    ELI_NEED -- No --> STAGE2_CHK
    ELI_ASK --> STAGE2_CHK

    STAGE2_CHK{"Parallel Stage 2:<br/>Vault has labs or docs?"}
    STAGE2_CHK -- Yes --> STAGE2_LAB["LLM STAGE 2: ClinicalLabAnalyst<br/>(Primary model, ReasoningEffort = low)<br/>Input: BuildLedgerContextPrompt (ALL hydrated labs, doc excerpts,<br/>meds, symptoms, calculations, evidence chunks)<br/>Tools: vault reads + get_clinical_document_excerpts + ClinicalEngine calculators"]
    STAGE2_CHK -- No --> SKIP_LAB["Skip LabAnalyst LLM call (empty LabAnalystReportDto)"]

    STAGE2_CHK --> GROUND["EXTERNAL HTTP (Parallel): CompositeBiomedicalEvidenceProvider<br/>1. OutboundPhiQueryFirewall strips/blocks ANY PHI<br/>2. Query PubMed / MedlinePlus / OpenFDA / DailyMed / etc.<br/>3. SIDE EFFECT: Cache in medical.db.grounding_evidence_cache & chunks<br/>4. Record EvidenceChunk (with VerbatimExcerpt) in ClinicalTurnLedger"]

    STAGE2_LAB --> STAGE3
    SKIP_LAB --> STAGE3
    GROUND --> STAGE3["STREAMING DRAFT: 'consulting clinical specialties and evidence...'<br/>LLM STAGE 3 (Parallel): Domain Specialists<br/>EndocrinologyMetabolic / Gastroenterology / Dermatology / Pediatrics (&lt;18y mandatory)<br/>Input: BuildLedgerContextPrompt + LabAnalystReport<br/>Tools: vault reads + calculators + search_biomedical_evidence"]

    STAGE3 --> STAGE4["STREAMING DRAFT: 'drafting structured clinical guidance...'<br/>LLM STAGE 4: ClinicalSynthesis<br/>(Primary model, ReasoningEffort = medium, persona framing)<br/>Input: BuildLedgerContextPrompt (labs, doc excerpts up to 4000 chars,<br/>verbatim evidence chunks up to 700 chars) + LabReport + SpecialistOpinions<br/>Tools: vault reads + search_biomedical_evidence + consult_specialist_persona"]
    STAGE4 -. "optional tool call" .-> FLOW6_CALL(["Flow 6: Local Persona-to-Persona Consultation<br/>Records SpecialistConsultationRecord"])

    STAGE4 --> EMOJI1["ADR-012 StripEmojisAndDecorativeSymbols"]
    EMOJI1 --> STAGE5["STREAMING DRAFT: 'verifying clinical safety and citations...'<br/>STAGE 5: ClinicalEntailmentGate (OnAgentStop)<br/>A) Deterministic checks: valid ledger IDs, pediatric bounds, anti-sycophancy, disclaimer, locale<br/>B) Cross-Model LLM Verifier (VerifierModel, ReasoningEffort = low, tools = none)<br/>   Receives: InTurnObservations, InTurnClinicalDocuments (&lt;=2000 chars),<br/>   InTurnCalculationProvenanceIds, InTurnEvidenceChunks (VerbatimExcerpt &lt;=900 chars)"]

    STAGE5 --> VERDICT{"Approved?"}
    VERDICT -- "Blocked (first pass)" --> REV["Bounded 1-pass revision:<br/>Re-run Stage 4 with scrubbed MANDATORY_REVISION_DIRECTIVES<br/>-> Re-run Stage 5 Verifier"]
    REV --> REV_CHK{"Revised Approved?"}
    REV_CHK -- Yes --> FORMAT_OUT
    REV_CHK -- No --> SAFE_FALLBACK["Build deterministic grounded safe fallback advice"] --> FORMAT_OUT
    VERDICT -- Yes --> FORMAT_OUT

    FORMAT_OUT["RichMessageFormatter.FormatClinicalTurnMarkdown:<br/>- Heading: Persona — Patient<br/>- Bullet findings & follow-up questions<br/>- Collapsible details: Local Specialist Consultations<br/>- Collapsible details: Clinical Notice / Disclaimer"]
    FORMAT_OUT --> PREVIEW["TELEGRAM SIDE EFFECT: SendRichMessageDraftAsync<br/>Animated preview of verified Markdown"]
    PREVIEW --> SEND_FINAL["TELEGRAM OUTBOUND: SendRichMessageAsync<br/>(auto-fallback to SendTextMessageAsync if needed)"]
    SEND_FINAL --> CHART_CHK{"RequestedCharts present?"}
    CHART_CHK -- Yes --> CHART_PNG["Render in-memory PNG via InMemoryClinicalChartRenderer (0 disk files)<br/>TELEGRAM OUTBOUND: SendPhotoPngAsync"]
    CHART_CHK -- No --> END_CLIN(["Dispose DraftStreamSession & TypingIndicatorLease"])
    CHART_PNG --> END_CLIN

    START_DRAFT -. "User taps Stop button" .-> USER_STOP["OperationCanceledException caught cleanly<br/>TELEGRAM OUTBOUND: 'Response generation stopped.'"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef llm fill:#e2d9f3,stroke:#6f42c1,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class HYDRATE,SESS_DB,DEMO_WR db
    class STAGE1,STAGE2_LAB,GROUND,STAGE3,STAGE4,STAGE5,REV llm
    class START_DRAFT,STAGE_BASE,ELI_ASK,PREVIEW,SEND_FINAL,CHART_PNG,USER_STOP tg
    class EMERG_SHORT,SAFE_FALLBACK err
```

---

## Flow 5: Personal Trainer Coaching, Workout Logging & Inline Edits

Shows how Personal Trainer operates strictly inside `ITrainerPatientScope` (zero raw lab/document write or raw lab read access — only a read-only medical safety snapshot + workout diary).

```mermaid
flowchart TD
    IN(["Incoming message in Personal Trainer topic or managed bot"]) --> DOC_CHK{"Has PDF or photo attachment?"}
    DOC_CHK -- Yes --> REFUSE_DOC["TELEGRAM SIDE EFFECT: DeleteMessageIfPossibleAsync<br/>Zero bytes downloaded or stored<br/>TELEGRAM OUTBOUND: Localized refusal pointing to General Physician topic"]

    DOC_CHK -- No --> SESS_UP["SIDE EFFECT: medical.db.copilot_sessions<br/>Upsert personal_trainer session"]
    SESS_UP --> SUBCMD{"Command type?"}

    SUBCMD -- "/trainer progress [exercise]" --> CHART_TR["Load workout_sessions & workout_sets<br/>Render in-memory PNG via InMemoryTrainingProgressionChartRenderer<br/>TELEGRAM OUTBOUND: SendPhotoPngAsync + exercise quick-pick buttons"]

    SUBCMD -- "/trainer start" --> START_TR["Ensure Personal Trainer Forum Topic (Green 0x8EEE98)<br/>Send & pin status card"]

    SUBCMD -- "Free text or /trainer goal / routine" --> DRAFT_TR["TELEGRAM SIDE EFFECT: StartDraftSessionAsync ('Thinking...', canStop = true)<br/>+ StartTypingPulseAsync"]
    DRAFT_TR --> EXERT_CHK{"ExertionalRedFlagDetector.Detect<br/>(chest pain, syncope, acute tear, radicular deficit)?"}
    EXERT_CHK -- Yes --> STOP_EXERT["Short-circuit LLM!<br/>TELEGRAM OUTBOUND: Urgent stop-exertion & medical evaluation Rich Message"]

    EXERT_CHK -- No --> FAST_LOG{"Pure workout log fast-path?<br/>(WorkoutFeedbackParser succeeds, no coaching question)"}
    FAST_LOG -- Yes --> DET_LOG["Deterministic WorkoutFeedbackParser + TrainingAnalyticsCalculator:<br/>Exact decimal tonnage & rep-capped Epley/Brzycki e1RM (suppressed if &lt;18y)<br/>SIDE EFFECT: INSERT medical.db.workout_sessions & workout_sets"]
    DET_LOG --> LOG_CARD["Register Edit/Pain callback token in BotSessionStateStore<br/>TELEGRAM OUTBOUND: SendRichMessageAsync<br/>Markdown workout table + [Edit Set] [Report Pain] buttons"]

    LOG_CARD -. "User taps [Edit Set] or [Report Pain]" .-> MUT_PROMPT["Send ForceReply prompt -> User replies with new reps/load or pain details<br/>SIDE EFFECT: UPDATE medical.db.workout_sets & recompute tonnage/e1RM<br/>TELEGRAM OUTBOUND: EditMessageTextAsync on confirmation card"]

    FAST_LOG -- No --> LOAD_GOAL["Read active training_goals from medical.db"]
    LOAD_GOAL --> COACH["STREAMING DRAFT: 'drafting strength and progression guidance...'<br/>LLM: PersonalTrainerCoach (Primary model, ReasoningEffort = medium)<br/>Scoped tools (ITrainerPatientScope ONLY — zero clinical writes):<br/>- get_active_training_goal / set_training_goal (writes training_goals)<br/>- log_workout_feedback / update_workout_set (writes workout_sessions/sets)<br/>- get_training_diary_analysis (deterministic ACWR, tonnage, e1RM, plateaus)<br/>- get_readonly_medical_training_profile (distilled safety constraints ONLY)<br/>- search_sports_medicine_evidence (PHI-firewalled grounding)<br/>- consult_specialist_persona -> Flow 6 (consult Physician / Diabetologist / Nutritionist)"]

    COACH --> EMOJI_TR["ADR-012 StripEmojisAndDecorativeSymbols"]
    EMOJI_TR --> GATE_TR["STREAMING DRAFT: 'verifying training load safety...'<br/>PersonalTrainerSafetyGate (OnAgentStop):<br/>A) Deterministic checks: prerequisite tools called, decimal metrics, youth &lt;18y bounds<br/>B) Cross-Model PersonalTrainerSafetyVerifier (VerifierModel, ReasoningEffort = low, tools = none)"]

    GATE_TR --> TR_OK{"Approved?"}
    TR_OK -- "Blocked (first pass)" --> TR_REV["Bounded 1-pass coach revision -> re-verify"]
    TR_REV --> TR_REV_OK{"Approved?"}
    TR_REV_OK -- No --> TR_FALLBACK["Deterministic safe trainer fallback"] --> TR_SEND
    TR_REV_OK -- Yes --> SAVE_ROUT
    TR_OK -- Yes --> SAVE_ROUT{"Has non-red-flag ProposedRoutine?"}

    SAVE_ROUT -- Yes --> NORM_UUID["Normalize RoutineId & GoalId to valid RFC 9562 UUIDv7<br/>SIDE EFFECT: INSERT medical.db.training_routines<br/>(bound to in-turn medical safety snapshot JSON)"] --> TR_SEND
    SAVE_ROUT -- No --> TR_SEND

    TR_SEND["RichMessageFormatter.FormatTrainerTurnMarkdown:<br/>- Coaching text + Markdown routine tables per day<br/>- Collapsible details: Local Specialist Consultations<br/>- Collapsible details: Training Safety Notice<br/>SendRichMessageDraftAsync -> SendRichMessageAsync"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef llm fill:#e2d9f3,stroke:#6f42c1,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class SESS_UP,DET_LOG,LOAD_GOAL,SAVE_ROUT,NORM_UUID db
    class COACH,GATE_TR,TR_REV llm
    class CHART_TR,START_TR,DRAFT_TR,LOG_CARD,MUT_PROMPT,TR_SEND tg
    class REFUSE_DOC,STOP_EXERT,TR_FALLBACK err
```

---

## Flow 6: Local Persona-to-Persona Collaboration (`consult_specialist_persona` & `/consult`)

Local specialist personas (**General Physician**, **Personal Trainer**, **Nutritionist**, **Diabetologist**) talk to each other strictly in-process inside the same encrypted user vault — no PHI ever leaves via Telegram bot-to-bot network messages.

```mermaid
flowchart TD
    IN(["Incoming message:<br/>A) Explicit '/consult &lt;persona&gt; &lt;question&gt;'<br/>OR B) Active LLM calls tool consult_specialist_persona"]) --> PARSE["SpecialistPersonaPromptCatalog.TryParsePersonaAlias<br/>Resolves: general_physician | personal_trainer | nutritionist | diabetologist"]
    PARSE -- Unknown --> ERR_P["Return invalid_persona error to caller / usage hint to user"]

    PARSE -- Valid --> SELF_CHK{"fromPersona == targetPersona?"}
    SELF_CHK -- Yes --> BLOCK_SELF["Reject self_consultation_blocked (no recursive self-calls)"]

    SELF_CHK -- No --> DEPTH_CHK{"CurrentDepth &lt; MaxDepth (2)?"}
    DEPTH_CHK -- No --> BLOCK_DEPTH["Enforce depth cap (no infinite persona loops)"]

    DEPTH_CHK -- Yes --> SCRUB_Q["LlmPromptPiiScrubber.Scrub(question, knownPatientNames)"]
    SCRUB_Q --> DRAFT_UPD["TELEGRAM STREAMING DRAFT: sendRichMessageDraft<br/>'Persona A is consulting local specialist: Persona B...'"]
    DRAFT_UPD --> CHILD_HUB["Create child LocalPersonaConsultationHub (CurrentDepth + 1)<br/>sharing CompletedConsultations queue"]

    CHILD_HUB --> TARGET_BRANCH{"Target Persona?"}
    TARGET_BRANCH -- "GeneralPhysician / Nutritionist / Diabetologist" --> RUN_CLIN["In-process ClinicalHarnessOrchestrator.ExecuteTurnAsync<br/>with activePersona = targetPersona & SqlitePatientClinicalScope<br/>(full PII scrubbing + ClinicalEntailmentGate verification)"]
    TARGET_BRANCH -- "PersonalTrainer" --> RUN_TR["In-process PersonalTrainerHarnessOrchestrator.ExecuteTurnAsync<br/>with SqliteTrainerPatientScope (read-only medical snapshot)<br/>(full PII scrubbing + PersonalTrainerSafetyGate verification)"]

    RUN_CLIN --> RECORD["Record verified SpecialistConsultationRecord<br/>in shared CompletedConsultations queue"]
    RUN_TR --> RECORD

    RECORD --> RETURN_CALLER{"How was it triggered?"}
    RETURN_CALLER -- "Tool call from parent persona" --> BACK_LLM["Return verified summary + citations to calling persona<br/>Parent persona synthesizes unified answer<br/>RichMessageFormatter appends collapsible<br/>'Local Specialist Consultations (Persona B)' details block"]
    RETURN_CALLER -- "Explicit /consult command" --> DIRECT_OUT["TELEGRAM OUTBOUND: SendRichMessageAsync<br/>Formatted response under target persona heading"]

    classDef llm fill:#e2d9f3,stroke:#6f42c1,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class RUN_CLIN,RUN_TR llm
    class DRAFT_UPD,BACK_LLM,DIRECT_OUT tg
    class ERR_P,BLOCK_SELF,BLOCK_DEPTH err
```

---

## Flow 7: Managed Specialist Bots (`/agents` & `ManagedBotUpdated`) & On-Demand Topics (`topic:add:*`)

```mermaid
flowchart TD
    IN1(["Incoming message: /agents"]) --> CAP_CHK{"Coordinator getMe().CanManageBots?"}
    CAP_CHK -- No --> HINT_BF["TELEGRAM OUTBOUND: SendRichMessageAsync<br/>Explain how to enable Bot Management Mode in @BotFather Mini App<br/>(all specialists remain available via /topics)"]
    CAP_CHK -- Yes --> LIST_MB["Query control.db.managed_specialist_bots (active)<br/>Build Rich Message with 1-tap URL buttons:<br/>- Existing bots: https://t.me/&lt;specialist_bot&gt;<br/>- Missing bots: https://t.me/newbot/&lt;manager&gt;/&lt;suggested&gt;?name=..."]
    LIST_MB --> SEND_AG["TELEGRAM OUTBOUND: SendRichMessageAsync"]

    IN2(["Incoming Telegram Update: ManagedBotUpdated<br/>(user confirmed new bot creation in Telegram)"]) --> VERIFY_OWN["Verify OwnerTelegramUserId belongs to active allowlisted account"]
    VERIFY_OWN -- Unauthorized --> DROP_MB["Silent drop"]
    VERIFY_OWN -- Authorized --> INFER["SpecialistPersonaRegistry.InferPersonaFromManagedBotMetadata<br/>(general_physician | personal_trainer | nutritionist | diabetologist)"]
    INFER --> SAVE_MB["SIDE EFFECT: control.db.managed_specialist_bots<br/>UpsertManagedSpecialistBotAsync<br/>(stores metadata ONLY — zero plaintext tokens in SQLite)"]
    SAVE_MB --> LOCK_ACCESS["TELEGRAM SIDE EFFECT: SetManagedBotAccessSettingsAsync<br/>isAccessRestricted = true (owner-only access lockdown)"]
    LOCK_ACCESS --> GET_TOK["TELEGRAM SIDE EFFECT: GetManagedBotTokenAsync<br/>+ BotSecretRedactor.RegisterDynamicSecret(token)"]
    GET_TOK --> REG_CMD["TELEGRAM SIDE EFFECT on Managed Bot:<br/>DeleteWebhookAsync + SetMyCommandsAsync (EN / RU / CS)"]
    REG_CMD --> SPAWN_POLL["SIDE EFFECT: ManagedBotHostManager starts background<br/>outbound long-polling worker (no daemon restart required)<br/>Tags incoming updates with DedicatedBotPersona<br/>& routes replies via dedicated bot transport"]
    SPAWN_POLL --> CONFIRM_MB["TELEGRAM OUTBOUND (Coordinator chat): SendRichMessageAsync<br/>'Managed Specialist Bot Ready' + 1-tap Open @bot URL button"]

    IN3(["Incoming CallbackQuery: topic:add:&lt;persona&gt;"]) --> ANS_CB["AnswerCallbackQueryAsync"]
    ANS_CB --> CREATE_T["TELEGRAM SIDE EFFECT: CreateForumTopicAsync<br/>Nutritionist (Amber 0xFFD67E) / Diabetologist (Lavender 0xCB86DB)"]
    CREATE_T --> SAVE_ROUTE["SIDE EFFECT: control.db.topic_patient_routes<br/>Upsert route + security_audit_events (topic_route_bound)"]
    SAVE_ROUTE --> PIN_T["Send & pin localized specialty welcome card inside new topic"]
    PIN_T --> REPLY_T["TELEGRAM OUTBOUND: SendRichMessageAsync<br/>1-tap Open Topic URL button (https://t.me/&lt;bot&gt;/&lt;threadId&gt;)"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class LIST_MB,SAVE_MB,SAVE_ROUTE db
    class HINT_BF,SEND_AG,LOCK_ACCESS,GET_TOK,REG_CMD,SPAWN_POLL,CONFIRM_MB,ANS_CB,CREATE_T,PIN_T,REPLY_T tg
    class DROP_MB err
```

---

## Side-Effects & Data-Flow Summary Matrix

| Store / Channel | Exact Location / Table | Written When | Read Into LLM Context? |
| --- | --- | --- | --- |
| **Encrypted raw PDFs / images** | `users/<uid>/blobs/<blobId>.enc` (AES-256-GCM) | On every clinical upload (quarantined or verified); deleted on discard or account purge | **Never** — binary blobs are never sent to LLMs |
| **Normalized lab results** | `medical.db.lab_observations` (SQLCipher) | On verified PDF upload / quarantine commit | **Yes (Clinical/Specialty personas only):** up to 100 rows hydrated upfront + on-demand `get_lab_observations`, scrubbed by `LlmPromptPiiScrubber`; **No** for Personal Trainer |
| **Redacted narrative document text** | `medical.db.clinical_documents.extracted_redacted_text` | On verified PDF upload / quarantine commit | **Yes (Clinical/Specialty personas only):** top 10 docs hydrated upfront (up to 4,000 chars each, PII-scrubbed) + `get_clinical_document_excerpts`; **No** for Personal Trainer |
| **Quarantined uploads** | `medical.db.document_intake_staging` | On identity/DOB mismatch during upload | **Never** until user confirms/reroutes into verified tables |
| **Patient demographics & history** | `medical.db.patients`, `medications_and_supplements`, `anthropometrics_timeseries`, `symptom_episodes` | Onboarding, PDF DOB confirmation, or Stage 1 `update_patient_demographics` | **Yes (scrubbed):** age, sex, allergies, conditions, meds, anthropometrics, symptoms hydrated upfront; Personal Trainer gets distilled safety flags only |
| **Biomedical grounding cache** | `medical.db.grounding_evidence_cache`, `grounding_evidence_chunks` | After PHI-firewalled PubMed/MedlinePlus/OpenFDA/DailyMed lookups | **Yes (zero PHI):** up to 8 `VerbatimExcerpt`s injected into synthesis & verifier prompts |
| **Workout diary & plans** | `medical.db.training_goals`, `training_routines`, `workout_sessions`, `workout_sets` | Deterministic workout logs, inline set edits/pain flags, trainer goal tool, safety-verified routine saves | **Yes (Personal Trainer):** deterministic `TrainingAnalyticsCalculator` metrics + active goal |
| **Control plane & audit** | `control.db` (`accounts`, `onboarding_invites`, `telegram_bindings`, `topic_patient_routes`, `managed_specialist_bots`, `processed_updates`, `security_audit_events`) | Provisioning, invite redemption/burn, topic/bot binding, every update dedup, security drops/quarantines | **Never** — used strictly for allowlist gating, topic routing, and managed-bot lifecycle |
| **Telegram cloud minimization** | Telegram API (`deleteMessage`, `protect_content = true`, ephemeral `sendMessageDraft`) | `/start <token>` and refused trainer uploads deleted; drafts auto-expire; PNG charts rendered strictly in RAM | N/A |
