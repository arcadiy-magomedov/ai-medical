# End-to-End Message Flows & How Medical Records Enter AI Context

This document walks step by step through every runtime flow in `ai-medical` (v1 baseline) — from **`Incoming message`** to the final Telegram reply — showing every decision point and side effect (encrypted vault writes, encrypted file storage/deletion, AI reasoning calls, external medical reference lookups, and Telegram UI actions) in plain English without internal class/method jargon.

> **Color Legend Across All Diagrams:**
> - **Blue boxes** — routing logic and validation steps
> - **Amber boxes** — persistent storage side effects (encrypted control DB, per-user encrypted medical DB, encrypted `.enc` blobs, security audit log)
> - **Purple boxes** — AI model calls and de-identified external medical reference searches
> - **Green boxes** — outbound Telegram actions (messages, streaming drafts, pins, deletes, charts)
> - **Red boxes** — security blocks, silent drops, and acute red-flag emergency short-circuits

---

## Quick Overview: How Do Uploaded Lab Reports Enter AI Context?

When you upload a PDF or image in a clinical topic:
1. **Encrypted Archive Only:** The raw file is encrypted in RAM and saved to disk as an encrypted `.enc` archive. **Raw PDF/image binaries are never sent to an AI model.**
2. **One-Time Local Extraction on Upload:** Without calling an LLM, the local PDF parser extracts:
   - **structured lab rows** (analyte name, standardized LOINC code, canonical unit, numeric value, reference range, abnormal flag, specimen date);
   - **redacted full document text** (with national IDs stripped).
   *(Note: in v1, image/scan uploads without a digital PDF text layer are archived encrypted on disk, while full Vision-LLM scan/photo extraction is specified in the v2 architecture `SPEC-10`.)*
3. **Patient Identity Guard:** Once patient name/DOB checks pass, the parsed lab rows and redacted text are saved into the user's encrypted medical database. Quarantined documents (such as a DOB mismatch) are **invisible to AI** until you explicitly confirm or reroute them.

When you later ask a clinical question (General Physician, Diabetologist, or Nutritionist), your stored records enter AI context via **two paths** — always scrubbed first so names, dates of birth, IDs, phone numbers, and emails become `[PATIENT]` / `[DOB_REDACTED]`:
1. **Automatic Upfront Preload (every clinical turn):**
   - up to **100** recent normalized lab results;
   - up to **10** recent verified clinical documents (up to **4,000 characters** of scrubbed text each);
   - active medications and supplements, up to **20** recent body/vital measurements, up to **20** ongoing symptoms, allergies, and chronic conditions;
   - **exact local calculations** computed before the LLM runs (chronological age, pediatric vs adult mode, supplement/drug lab interferences like Biotin, and kidney eGFR — zero mental math by the LLM);
   - up to **8 verbatim excerpts** from peer-reviewed medical reference sources.
2. **On-Demand Scoped Tool Lookups (during reasoning):**
   - the model can pull additional lab history (up to 200 rows, optionally filtered by analyte), up to 25 document excerpts, deterministic clinical calculators, medical literature searches, or an in-process consultation with another local specialist persona.
3. **Personal Trainer Isolation:**
   - The Personal Trainer **cannot access** raw lab rows or clinical document text. It receives only a distilled read-only exercise safety summary (injuries, orthopedic/cardiovascular/glycemic constraints) plus your workout diary, and can consult a local physician persona if needed.

---

## Flow 1: Message Ingress, Security Gates & Topic Routing

Every incoming Telegram event (text, attachment, button tap, `Stop` generation signal, or new managed specialist bot notification) passes through one unified security and routing funnel.

```mermaid
flowchart TD
    IN(["Incoming message (text, file, button tap, or Telegram system event)"]) --> STOP_CHK{"Did user tap 'Stop'<br/>during active generation?"}
    STOP_CHK -- Yes --> CANCEL_DRAFT["Cancel active turn immediately<br/>(bypasses chat turn queue)"]
    CANCEL_DRAFT --> DONE_STOP(["Done: generation aborted"])

    STOP_CHK -- No --> INGRESS_LOCK["Acquire per-chat ingress lock"]
    INGRESS_LOCK --> DEDUP{"Was this Telegram update ID<br/>already processed?"}
    DEDUP -- Duplicate --> DROP_DUP(["Skip duplicate silently"])

    DEDUP -- New --> PRIV_CHK{"Is this a 1:1 private chat?"}
    PRIV_CHK -- "No (group or channel)" --> LEAK_CHK{"Contains an unredeemed<br/>/start invite token?"}
    LEAK_CHK -- Yes --> BURN_TOK["SIDE EFFECT (Control DB): revoke leaked invite immediately<br/>+ append security audit event"]
    LEAK_CHK -- No --> AUDIT_NONPRIV["SIDE EFFECT (Control DB): record unauthorized non-private update"]
    BURN_TOK --> SILENT_DROP(["Silent drop: zero outbound Telegram messages"])
    AUDIT_NONPRIV --> SILENT_DROP

    PRIV_CHK -- Yes --> SENDER_CHK{"Real human sender<br/>with valid IDs?"}
    SENDER_CHK -- No --> AUDIT_UNAUTH["SIDE EFFECT (Control DB): record unauthorized sender"] --> SILENT_DROP

    SENDER_CHK -- Yes --> BIND_CHK{"Is Telegram user already bound<br/>to an account?"}
    BIND_CHK -- No --> START_TOK{"Valid /start invite command<br/>within rate limit?"}
    START_TOK -- No --> AUDIT_REJ["SIDE EFFECT (Control DB): record allowlist / invite rejection"] --> SILENT_DROP
    START_TOK -- Yes --> FLOW2(["Route to Flow 2: Invite Onboarding"])

    BIND_CHK -- Yes --> STATUS_CHK{"Is account active?"}
    STATUS_CHK -- "Suspended / Revoked" --> AUDIT_REV["SIDE EFFECT (Control DB): record revoked access attempt"] --> SILENT_DROP

    STATUS_CHK -- "Active / Pending" --> ELI_CHK{"Does message answer an active<br/>mid-turn clarifying question?"}
    ELI_CHK -- Yes --> ELI_RESOLVE["Deliver answer straight to waiting AI turn<br/>TELEGRAM: clear button loading spinner"]
    ELI_RESOLVE --> DONE_ELI(["Waiting AI turn resumes immediately"])

    ELI_CHK -- No --> MBOT_CHK{"Telegram notification that user<br/>created a Managed Specialist Bot?"}
    MBOT_CHK -- Yes --> FLOW7_MB(["Route to Flow 7: Register Managed Bot"])

    MBOT_CHK -- No --> TURN_LOCK["Enqueue FIFO on per-chat turn lock"]
    TURN_LOCK --> PENDING_CHK{"Account still awaiting<br/>initial activation?"}
    PENDING_CHK -- Yes --> AUTO_ACT["Auto-activate account &amp; create default topics (Flow 2)"] --> CB_CHK
    PENDING_CHK -- No --> CB_CHK{"Inline button tap?"}

    CB_CHK -- Yes --> CB_ROUTE["Route button action:<br/>- add specialist topic -> Flow 7<br/>- family member / topic binding<br/>- quarantined document action -> Flow 3<br/>- render biomarker trend chart -> PNG reply<br/>- edit workout set / report pain -> Flow 5"]

    CB_CHK -- No --> GLOBAL_CMD{"Global slash command<br/>or active prompt wizard?"}
    GLOBAL_CMD -- "/cancel" --> CMD_CANCEL["Clear active wizards &amp; pending questions<br/>TELEGRAM: send confirmation"]
    GLOBAL_CMD -- "/help" --> CMD_HELP["TELEGRAM: send Rich Help Card"]
    GLOBAL_CMD -- "/agents" --> FLOW7_AG(["Flow 7: Managed Specialist Bots Hub"])
    GLOBAL_CMD -- "/consult" --> FLOW6(["Flow 6: Direct Local Persona Consultation"])
    GLOBAL_CMD -- "/patients" --> CMD_PAT["TELEGRAM: list family profiles &amp; topics + Add button"]
    GLOBAL_CMD -- "/topics or /start" --> CMD_TOP["Ensure General Physician + Personal Trainer topics<br/>TELEGRAM: send Care Team Workspace Hub"]
    GLOBAL_CMD -- "/dependant" --> CMD_DEP["Start or complete family member + dedicated Forum Topic"]
    GLOBAL_CMD -- "Active wizard reply" --> WIZ_ADV["Save step in dependant or workout-edit/pain prompt"]

    GLOBAL_CMD -- No --> DED_BOT{"Arrived via a Dedicated<br/>Managed Specialist Bot?"}
    DED_BOT -- Yes --> DED_DISPATCH["Dispatch directly to bound specialist:<br/>Personal Trainer -> Flow 5<br/>General Physician / Nutritionist / Diabetologist -> Flow 3 or 4"]

    DED_BOT -- No --> ROUTE_LOOKUP{"Look up Forum Topic binding in Control DB"}
    ROUTE_LOOKUP -- "Personal Trainer topic" --> FLOW5(["Flow 5: Personal Trainer"])
    ROUTE_LOOKUP -- "Physician / Nutritionist / Diabetologist topic" --> FLOW4(["Flow 3 (file upload) or Flow 4 (clinical question)"])
    ROUTE_LOOKUP -- "Root chat (no topic)" --> ROOT_FALLBACK["Ensure default topics &amp; handle as General Physician (Flow 3 or 4)"]
    ROUTE_LOOKUP -- "Unmapped custom topic" --> BLOCK_UNMAPPED["SIDE EFFECT (Control DB): log unmapped topic block<br/>TELEGRAM: prompt user to bind topic to a family member"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class BURN_TOK,AUDIT_NONPRIV,AUDIT_UNAUTH,AUDIT_REJ,AUDIT_REV,BLOCK_UNMAPPED db
    class CMD_CANCEL,CMD_HELP,CMD_PAT,CMD_TOP,ELI_RESOLVE tg
    class SILENT_DROP,DROP_DUP err
```

---

## Flow 2: Invite Onboarding (`/start <token>`) & Workspace Setup

```mermaid
flowchart TD
    IN(["Incoming message: /start with one-time invite token"]) --> REDEEM["SIDE EFFECT (Control DB):<br/>verify token SHA-256 in constant time, mark invite redeemed,<br/>and bind Telegram chat/user to account"]
    REDEEM -- "Invalid / Expired / Already Used" --> FAIL_RATE["Record failed attempt (rate-limit guard)<br/>Silent drop"]

    REDEEM -- Redeemed --> DEL_START["SIDE EFFECT (Telegram): delete original /start message<br/>so the invite token does not linger in chat history"]
    DEL_START --> PROV_VAULT["SIDE EFFECT (Disk &amp; DB): create per-user encrypted medical DB<br/>and encrypted blob directory"]
    PROV_VAULT --> SELF_ROW["SIDE EFFECT (Medical DB): create initial primary patient profile<br/>(no forced questionnaire — DOB &amp; details can be learned later)"]

    SELF_ROW --> CREATE_GP["SIDE EFFECT (Telegram): create dedicated Forum Topic<br/>'General Physician' (Blue icon)"]
    CREATE_GP --> ACTIVATE["SIDE EFFECT (Control DB): mark account active,<br/>bind General Physician topic &amp; write security audit event"]

    ACTIVATE --> PIN_GP["SIDE EFFECT (Telegram): send &amp; pin welcome card<br/>inside General Physician topic"]
    PIN_GP --> CREATE_PT["SIDE EFFECT (Telegram): create dedicated Forum Topic<br/>'Personal Trainer' (Green icon)"]
    CREATE_PT --> ROUTE_PT["SIDE EFFECT (Control DB): bind Personal Trainer topic<br/>+ write security audit event"]
    ROUTE_PT --> PIN_PT["SIDE EFFECT (Telegram): send &amp; pin welcome card<br/>inside Personal Trainer topic"]

    PIN_PT --> HUB["TELEGRAM REPLY (Root chat):<br/>Care Team Workspace Hub with 1-tap buttons:<br/>Open General Physician | Open Personal Trainer<br/>Add Nutritionist Topic | Add Diabetologist Topic"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class REDEEM,PROV_VAULT,SELF_ROW,ACTIVATE,ROUTE_PT db
    class DEL_START,CREATE_GP,PIN_GP,CREATE_PT,PIN_PT,HUB tg
    class FAIL_RATE err
```

---

## Flow 3: Medical PDF / Image Upload, Local Parsing & Identity Quarantine

Shows how uploaded medical files are encrypted in memory, parsed without an LLM, checked against patient identity, and either committed to the medical database or held in quarantine.

```mermaid
flowchart TD
    IN(["Incoming message: PDF or image attachment<br/>(in Physician, Nutritionist, or Diabetologist topic)"]) --> SIZE_CHK{"File size &lt;= 20 MiB?"}
    SIZE_CHK -- No --> ERR_SIZE["TELEGRAM REPLY: file exceeds 20 MB limit"]

    SIZE_CHK -- Yes --> TYPING["SIDE EFFECT (Telegram): start 'typing...' indicator"]
    TYPING --> DL["Download file strictly into RAM<br/>(zero unencrypted temp files on disk)"]
    DL --> MAGIC{"Valid magic bytes for<br/>PDF / PNG / JPEG / WebP / TIFF?"}
    MAGIC -- No --> ZERO1["Zero raw bytes in RAM"] --> ERR_TYPE["TELEGRAM REPLY: unsupported file format"]

    MAGIC -- Yes --> SHA["Compute SHA-256 file hash"]
    SHA --> DUP_CHK{"Exact SHA-256 already stored<br/>for this patient?"}
    DUP_CHK -- Yes --> ZERO2["Zero raw bytes in RAM"] --> ERR_DUP["TELEGRAM REPLY: document already stored"]

    DUP_CHK -- No --> SEAL["SIDE EFFECT (Disk): encrypt raw file in RAM (AES-256-GCM)<br/>with per-account key + patient binding -&gt; save .enc blob"]
    SEAL --> EXTRACT["Local PDF parsing in RAM (zero AI calls):<br/>- decompress PDF text streams<br/>- inspect header name &amp; DOB<br/>- redact national ID numbers<br/>- extract tabular lab rows (EN / RU / CS)<br/>- keep redacted narrative text"]
    EXTRACT --> ZERO3["ALWAYS: zero raw file bytes in RAM"]

    ZERO3 --> ID_EVAL{"Compare header name &amp; DOB<br/>against active patient &amp; household"}

    ID_EVAL -- "Match / Unconfirmed Self /<br/>Single-patient no-conflict" --> DEMO_CONF{"Self DOB still unconfirmed<br/>and PDF contains DOB?"}
    DEMO_CONF -- Yes --> UPD_SELF["SIDE EFFECT (Medical DB): confirm patient DOB<br/>and record verified name spelling"]
    DEMO_CONF -- No --> NORM_LABS
    UPD_SELF --> NORM_LABS["Standardize each extracted lab row:<br/>- map to LOINC code<br/>- convert to canonical UCUM unit<br/>- evaluate pediatric/adult reference range<br/>- set flag (Normal / Low / Critical Low / High / Critical High)"]

    NORM_LABS --> COMMIT_DB["SIDE EFFECT (Medical DB, atomic transaction):<br/>1. Save verified document metadata + redacted text<br/>2. Save all normalized lab observations"]
    COMMIT_DB --> AUDIT_OK["SIDE EFFECT (Audit Log): record verified document intake"]
    AUDIT_OK --> RICH_SUM["TELEGRAM REPLY (Rich Message):<br/>Parsed lab table (Analyte | Value | Flag)<br/>+ collapsible Clinical Notice<br/>+ 'View Trend Chart' button"]
    RICH_SUM --> CAPTION_CHK{"Did upload include a question caption?"}
    CAPTION_CHK -- Yes --> CHAIN_FLOW4(["Immediately run Flow 4 (Clinical Consultation)<br/>with newly saved labs &amp; document text in context"])
    CAPTION_CHK -- No --> END_OK(["Done"])

    ID_EVAL -- "Hard DOB Conflict /<br/>Matches Another Family Member /<br/>Unknown Name / Missing DOB" --> STAGE["SIDE EFFECT (Medical DB): place upload in QUARANTINE<br/>(invisible to AI context!)<br/>+ write security audit event"]
    STAGE --> PROMPT_Q["TELEGRAM REPLY: identity mismatch warning + allowed buttons:<br/>- Hard DOB mismatch: Route to Family Member | Add Family Member | Discard<br/>  (NO 'Import Anyway' override — prevents record mixing)<br/>- Soft mismatch: Confirm | Route | Discard"]

    PROMPT_Q --> CB_Q(["Incoming message: quarantine resolution button tap"])
    CB_Q -- Discard --> ACT_DISC["SIDE EFFECT (Disk &amp; DB): delete .enc blob,<br/>mark staging discarded + write audit event"] --> EDIT_Q["TELEGRAM: update card to 'Discarded'"]
    CB_Q -- Route --> ACT_ROUTE["Verify target member DOB compatibility,<br/>reseal encrypted blob to target member, ensure topic,<br/>commit document &amp; labs to target member + audit event"] --> EDIT_R["TELEGRAM: update card to 'Routed to Family Topic'"]
    CB_Q -- "Add Family Member" --> ACT_NEWDEP["Launch family-member setup linked to quarantined upload;<br/>on completion create topic &amp; commit"]
    CB_Q -- "Confirm (soft mismatch only)" --> ACT_CONF["Optionally save name alias,<br/>promote quarantined document &amp; labs into verified record"] --> EDIT_C["TELEGRAM: update card to 'Confirmed &amp; Saved'"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class SEAL,UPD_SELF,COMMIT_DB,AUDIT_OK,STAGE,ACT_DISC,ACT_ROUTE,ACT_CONF db
    class TYPING,RICH_SUM,PROMPT_Q,EDIT_Q,EDIT_R,EDIT_C tg
    class ERR_SIZE,ERR_TYPE,ERR_DUP err
```

---

## Flow 4: Clinical Consultation & How Records Enter AI Context

Applies to **General Physician**, **Diabetologist**, and **Nutritionist** turns across Forum Topics, root chat, or dedicated Managed Bots.

```mermaid
flowchart TD
    IN(["Incoming message: clinical question<br/>(or caption on an uploaded lab report)"]) --> START_DRAFT["SIDE EFFECT (Telegram): start live streaming draft<br/>('Thinking...' animation + 'Stop' button) + typing pulse"]
    START_DRAFT --> NAMES["Collect all household names &amp; PDF header names<br/>for strict PII scrubbing"]
    NAMES --> STAGE_BASE["TELEGRAM STREAMING DRAFT: 'reviewing medical record and clinical context...'"]

    STAGE_BASE --> HYDRATE["PRELOAD FROM ENCRYPTED MEDICAL DB INTO TURN CONTEXT:<br/>1. Patient profile (age, sex, allergies, chronic conditions)<br/>2. Up to 100 latest lab results (value, unit, range, flag)<br/>3. Up to 10 latest verified documents (redacted text up to 4,000 chars each)<br/>4. Active &amp; washout-window medications/supplements<br/>5. Up to 20 latest body/vital measurements<br/>6. Up to 20 ongoing symptoms"]

    HYDRATE --> PRECALC["EXACT LOCAL MATH (zero LLM mental arithmetic):<br/>- exact chronological age &amp; Pediatric (&lt;18y) vs Adult mode<br/>- drug/supplement assay interferences (e.g., Biotin 72h washout)<br/>- kidney eGFR (pediatric Schwartz vs adult CKD-EPI) &amp; BMI<br/>Every calculation receives a verifiable provenance ID"]

    PRECALC --> SESS_DB["SIDE EFFECT (Medical DB): create/refresh conversation session binding<br/>(resets cleanly if pediatric/adult mode changed)"]

    SESS_DB --> REDFLAG{"Local Emergency Red-Flag Detector:<br/>acute danger symptom or panic lab value?"}
    REDFLAG -- Yes --> EMERG_SHORT["Short-circuit AI pipeline!<br/>Build immediate localized emergency instruction (112 / 155 / 911)"] --> FORMAT_OUT

    REDFLAG -- No --> SCRUB["PII SCRUBBER:<br/>strip names, DOBs, national IDs, phones &amp; emails<br/>-&gt; replace with [PATIENT] / [DOB_REDACTED]"]

    SCRUB --> STAGE1["AI STAGE 1 — Triage Router (primary model, fast reasoning):<br/>identifies relevant specialties, literature search terms,<br/>and whether a clarifying question is required first"]
    STAGE1 -. "if user shared allergy, condition, or DOB" .-> DEMO_WR["SIDE EFFECT (Medical DB): update patient demographics/history<br/>(already-confirmed DOB remains immutable)"]
    STAGE1 --> ELI_NEED{"Must clarify symptoms/context<br/>before giving guidance?"}
    ELI_NEED -- Yes --> ELI_ASK["SIDE EFFECT (Telegram): send brief question + quick-reply buttons;<br/>await fast-path user answer (Flow 1), scrub &amp; append to prompt"]
    ELI_NEED -- No --> STAGE2_CHK
    ELI_ASK --> STAGE2_CHK

    STAGE2_CHK{"Parallel Stage 2:<br/>does patient have stored labs or documents?"}
    STAGE2_CHK -- Yes --> STAGE2_LAB["AI STAGE 2 — Lab &amp; Document Analyst:<br/>RECEIVES IN PROMPT all preloaded labs, document excerpts (&lt;=4,000 chars),<br/>meds, symptoms &amp; pre-calculations + can fetch more via scoped tools"]
    STAGE2_CHK -- No --> SKIP_LAB["Skip Lab Analyst call (saves latency)"]

    STAGE2_CHK --> GROUND["EXTERNAL MEDICAL REFERENCE SEARCH (parallel):<br/>1. Outbound firewall blocks/strips any personal data<br/>2. Query PubMed, MedlinePlus, OpenFDA, DailyMed, etc.<br/>3. SIDE EFFECT (Medical DB): cache retrieved articles &amp; verbatim chunks<br/>4. Attach verbatim excerpts to turn context"]

    STAGE2_LAB --> STAGE3
    SKIP_LAB --> STAGE3
    GROUND --> STAGE3["TELEGRAM DRAFT: 'consulting clinical specialties and evidence...'<br/>AI STAGE 3 (parallel) — Domain Specialists:<br/>Endocrinology / Gastroenterology / Dermatology / Pediatrics (&lt;18y mandatory)<br/>RECEIVE IN PROMPT: full preloaded record + Lab Analyst report + tools"]

    STAGE3 --> STAGE4["TELEGRAM DRAFT: 'drafting structured clinical guidance...'<br/>AI STAGE 4 — Lead Synthesizer (active persona framing):<br/>RECEIVES IN PROMPT:<br/>- all preloaded labs &amp; document excerpts (&lt;=4,000 chars)<br/>- up to 8 verbatim reference excerpts (&lt;=700 chars each)<br/>- Lab Analyst report &amp; specialist opinions<br/>Can optionally consult another local specialist persona (Flow 6)"]
    STAGE4 -. "optional cross-persona tool call" .-> FLOW6_CALL(["Flow 6: In-process consultation<br/>(e.g., Physician consults Nutritionist or Trainer)"])

    STAGE4 --> EMOJI1["Strip decorative emojis (professional plain-text policy)"]
    EMOJI1 --> STAGE5["TELEGRAM DRAFT: 'verifying clinical safety and citations...'<br/>STAGE 5 — Dual Safety &amp; Fact-Check Gate:<br/>A) Deterministic rules: cited IDs exist, pediatric bounds, anti-sycophancy, disclaimer<br/>B) INDEPENDENT VERIFIER MODEL (zero tools):<br/>   cross-checks every claim against real labs, document excerpts (&lt;=2,000 chars),<br/>   calculation IDs, and reference quotes"]

    STAGE5 --> VERDICT{"Approved?"}
    VERDICT -- "Blocked (first pass)" --> REV["1 bounded revision pass:<br/>feed verifier directives back to Stage 4 -&gt; re-verify at Stage 5"]
    REV --> REV_CHK{"Revised draft approved?"}
    REV_CHK -- Yes --> FORMAT_OUT
    REV_CHK -- No --> SAFE_FALLBACK["Substitute deterministic grounded safe fallback<br/>(unverified claims never reach the user)"] --> FORMAT_OUT
    VERDICT -- Yes --> FORMAT_OUT

    FORMAT_OUT["Format Rich Markdown response:<br/>- Specialist — Patient heading<br/>- Structured findings &amp; follow-up questions<br/>- Collapsible block: Local Specialist Consultations<br/>- Collapsible block: Clinical Notice / Disclaimer"]
    FORMAT_OUT --> PREVIEW["SIDE EFFECT (Telegram): push final preview to streaming draft"]
    PREVIEW --> SEND_FINAL["TELEGRAM REPLY: send verified Rich Message"]
    SEND_FINAL --> CHART_CHK{"Trend charts requested?"}
    CHART_CHK -- Yes --> CHART_PNG["Render PNG chart strictly in RAM (zero disk files)<br/>TELEGRAM REPLY: send PNG photo"]
    CHART_CHK -- No --> END_CLIN(["Close draft stream &amp; stop typing indicator"])
    CHART_PNG --> END_CLIN

    START_DRAFT -. "User taps 'Stop'" .-> USER_STOP["Cancel generation cleanly<br/>TELEGRAM REPLY: 'Response generation stopped.'"]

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

## Flow 5: Personal Trainer Coaching, Fast Workout Logging & Inline Edits

The Personal Trainer is **strictly isolated** from raw lab values and clinical documents: it sees only distilled exercise-safety constraints plus the workout diary.

```mermaid
flowchart TD
    IN(["Incoming message in Personal Trainer topic<br/>(or Dedicated Trainer Bot)"]) --> DOC_CHK{"Contains PDF or photo attachment?"}
    DOC_CHK -- Yes --> REFUSE_DOC["SIDE EFFECT (Telegram): delete attachment message immediately<br/>(zero bytes downloaded or stored)<br/>TELEGRAM REPLY: direct user to upload medical files in Physician topic"]

    DOC_CHK -- No --> SESS_UP["SIDE EFFECT (Medical DB): refresh trainer session binding"]
    SESS_UP --> SUBCMD{"Message kind?"}

    SUBCMD -- "Progress chart command" --> CHART_TR["Read workout sessions &amp; sets,<br/>render progression PNG chart in RAM<br/>TELEGRAM REPLY: send PNG + exercise quick-pick buttons"]

    SUBCMD -- "Trainer start / status" --> START_TR["Ensure 'Personal Trainer' Forum Topic (Green icon)<br/>TELEGRAM: send &amp; pin status card"]

    SUBCMD -- "Workout log, goal, or coaching question" --> DRAFT_TR["SIDE EFFECT (Telegram): start streaming draft ('Thinking...' + 'Stop')<br/>+ typing indicator"]
    DRAFT_TR --> EXERT_CHK{"Local Exertional Red-Flag Detector:<br/>chest pain, syncope, acute tear, or nerve deficit?"}
    EXERT_CHK -- Yes --> STOP_EXERT["Short-circuit AI!<br/>TELEGRAM REPLY: urgent stop-training &amp; medical evaluation notice"]

    EXERT_CHK -- No --> FAST_LOG{"Pure workout set log<br/>without a coaching question?"}
    FAST_LOG -- Yes --> DET_LOG["Deterministic parser &amp; calculator (zero AI):<br/>exact decimal tonnage &amp; rep-capped e1RM (suppressed if &lt;18y)<br/>SIDE EFFECT (Medical DB): insert workout session &amp; sets"]
    DET_LOG --> LOG_CARD["TELEGRAM REPLY: formatted workout table<br/>+ [Edit Set] and [Report Pain] buttons"]

    LOG_CARD -. "User taps [Edit Set] or [Report Pain]" .-> MUT_PROMPT["TELEGRAM: prompt for updated reps/load or pain details<br/>SIDE EFFECT (Medical DB): update set &amp; recompute tonnage/e1RM<br/>TELEGRAM: edit workout card in place"]

    FAST_LOG -- No --> LOAD_GOAL["Read active training goal from Medical DB"]
    LOAD_GOAL --> COACH["TELEGRAM DRAFT: 'drafting strength and progression guidance...'<br/>AI Coach (primary model, medium reasoning)<br/>Scoped tools (zero clinical write or raw lab access):<br/>- read/set training goal<br/>- log/edit workout sets<br/>- deterministic diary analytics (ACWR, tonnage, plateaus)<br/>- read-only distilled medical safety constraints ONLY<br/>- de-identified sports-medicine search<br/>- consult local clinical persona (Flow 6)"]

    COACH --> EMOJI_TR["Strip decorative emojis"]
    EMOJI_TR --> GATE_TR["TELEGRAM DRAFT: 'verifying training load safety...'<br/>Dual Trainer Safety Gate:<br/>A) Local rules: safety profile checked, exact decimal math, youth &lt;18y load bounds<br/>B) Independent Verifier Model (zero tools)"]

    GATE_TR --> TR_OK{"Approved?"}
    TR_OK -- "Blocked (first pass)" --> TR_REV["1 bounded revision pass -&gt; re-verify"]
    TR_REV --> TR_REV_OK{"Approved after revision?"}
    TR_REV_OK -- No --> TR_FALLBACK["Deterministic safe trainer fallback"] --> TR_SEND
    TR_REV_OK -- Yes --> SAVE_ROUT
    TR_OK -- Yes --> SAVE_ROUT{"Includes a new workout routine?"}

    SAVE_ROUT -- Yes --> NORM_UUID["Normalize routine &amp; goal IDs to UUIDv7<br/>SIDE EFFECT (Medical DB): save routine bound to safety snapshot"] --> TR_SEND
    SAVE_ROUT -- No --> TR_SEND

    TR_SEND["Format Rich Markdown coaching reply:<br/>- Guidance + per-day routine tables<br/>- Collapsible block: Local Specialist Consultations<br/>- Collapsible block: Training Safety Notice<br/>Streaming draft -&gt; TELEGRAM REPLY"]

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

## Flow 6: In-Process Local Persona-to-Persona Collaboration

Local personas (**General Physician**, **Personal Trainer**, **Nutritionist**, **Diabetologist**) consult each other strictly in-memory inside the server over the same encrypted patient vault — zero health data traverses Telegram bot-to-bot network channels.

```mermaid
flowchart TD
    IN(["Incoming trigger:<br/>A) User command '/consult &lt;persona&gt; &lt;question&gt;'<br/>OR B) Active AI persona invokes specialist consultation tool"]) --> PARSE["Resolve target persona:<br/>General Physician | Personal Trainer | Nutritionist | Diabetologist"]
    PARSE -- Unknown --> ERR_P["Return supported persona list"]

    PARSE -- Valid --> SELF_CHK{"Target equals calling persona?"}
    SELF_CHK -- Yes --> BLOCK_SELF["Reject self-consultation (prevents recursion)"]

    SELF_CHK -- No --> DEPTH_CHK{"Consultation depth &lt; max (2)?"}
    DEPTH_CHK -- No --> BLOCK_DEPTH["Enforce depth cap (prevents infinite loops)"]

    DEPTH_CHK -- Yes --> SCRUB_Q["Scrub question text of any personal identifiers"]
    SCRUB_Q --> DRAFT_UPD["TELEGRAM STREAMING DRAFT:<br/>'Persona A is consulting local specialist: Persona B...'"]
    DRAFT_UPD --> CHILD_HUB["Open child consultation context (depth + 1)"]

    CHILD_HUB --> TARGET_BRANCH{"Target persona domain?"}
    TARGET_BRANCH -- "General Physician / Nutritionist / Diabetologist" --> RUN_CLIN["Run full in-process Clinical pipeline (Flow 4)<br/>with PII scrubbing &amp; independent Verifier Gate"]
    TARGET_BRANCH -- "Personal Trainer" --> RUN_TR["Run in-process Trainer pipeline (Flow 5)<br/>with read-only safety constraints &amp; Trainer Safety Gate"]

    RUN_CLIN --> RECORD["Append verified consultation summary to turn ledger"]
    RUN_TR --> RECORD

    RECORD --> RETURN_CALLER{"Trigger source?"}
    RETURN_CALLER -- "Tool call from parent persona" --> BACK_LLM["Return verified summary &amp; citations to parent persona;<br/>parent synthesizes unified reply + collapsible<br/>'Local Specialist Consultations' block"]
    RETURN_CALLER -- "Direct /consult command" --> DIRECT_OUT["TELEGRAM REPLY: formatted Rich Message under target persona heading"]

    classDef llm fill:#e2d9f3,stroke:#6f42c1,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class RUN_CLIN,RUN_TR llm
    class DRAFT_UPD,BACK_LLM,DIRECT_OUT tg
    class ERR_P,BLOCK_SELF,BLOCK_DEPTH err
```

---

## Flow 7: Managed Specialist Bots (`/agents`) & On-Demand Topics

```mermaid
flowchart TD
    IN1(["Incoming message: /agents"]) --> CAP_CHK{"Does coordinator bot have<br/>Bot Management enabled in @BotFather?"}
    CAP_CHK -- No --> HINT_BF["TELEGRAM REPLY: explain how to enable Bot Management in @BotFather<br/>(all personas remain available via /topics)"]
    CAP_CHK -- Yes --> LIST_MB["Read active managed bots from Control DB;<br/>build Rich Card with 1-tap links:<br/>- Existing bots: open specialist chat<br/>- Missing bots: 1-tap create link"]
    LIST_MB --> SEND_AG["TELEGRAM REPLY: Managed Specialist Bots card"]

    IN2(["Incoming Telegram event: user confirmed<br/>creation of a new Managed Bot"]) --> VERIFY_OWN["Verify creator is an active allowlisted account owner"]
    VERIFY_OWN -- Unauthorized --> DROP_MB["Silent drop"]
    VERIFY_OWN -- Authorized --> INFER["Infer specialist persona from bot metadata"]
    INFER --> SAVE_MB["SIDE EFFECT (Control DB): save bot metadata<br/>(zero plaintext bot tokens written to SQLite)"]
    SAVE_MB --> LOCK_ACCESS["SIDE EFFECT (Telegram): lock new bot to owner-only access"]
    LOCK_ACCESS --> GET_TOK["SIDE EFFECT (Telegram): fetch token into RAM<br/>&amp; register with log secret redactor"]
    GET_TOK --> REG_CMD["SIDE EFFECT (Telegram): clear webhook &amp; set localized commands (EN / RU / CS)"]
    REG_CMD --> SPAWN_POLL["SIDE EFFECT (Host): start background long-polling worker immediately<br/>(no service restart needed)"]
    SPAWN_POLL --> CONFIRM_MB["TELEGRAM REPLY (Coordinator chat):<br/>'Managed Specialist Bot Ready' + 1-tap Open button"]

    IN3(["Incoming button tap: Add Nutritionist / Diabetologist Topic"]) --> ANS_CB["SIDE EFFECT (Telegram): acknowledge callback"]
    ANS_CB --> CREATE_T["SIDE EFFECT (Telegram): create color-coded Forum Topic<br/>(Nutritionist: Amber, Diabetologist: Lavender)"]
    CREATE_T --> SAVE_ROUTE["SIDE EFFECT (Control DB): bind topic route + write audit event"]
    SAVE_ROUTE --> PIN_T["SIDE EFFECT (Telegram): send &amp; pin specialty welcome card"]
    PIN_T --> REPLY_T["TELEGRAM REPLY: 1-tap Open Topic button"]

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    classDef err fill:#f8d7da,stroke:#dc3545,color:#1f1f1f
    class LIST_MB,SAVE_MB,SAVE_ROUTE db
    class HINT_BF,SEND_AG,LOCK_ACCESS,GET_TOK,REG_CMD,SPAWN_POLL,CONFIRM_MB,ANS_CB,CREATE_T,PIN_T,REPLY_T tg
    class DROP_MB err
```

---

## Summary Matrix: Storage Locations, Side Effects & AI Context Visibility

| Data Class | Storage Location | Written / Updated When | Enters AI Prompt Context? |
| --- | --- | --- | --- |
| **Raw uploaded PDFs & images** | Encrypted `blobs/<blobId>.enc` (AES-256-GCM) | Every clinical upload; deleted on quarantine discard or account purge | **Never** — raw binary files are never sent to LLMs |
| **Normalized lab results** | Encrypted `medical.db` (`lab_observations`) | Verified PDF upload or confirmed quarantine resolution | **Yes (Clinical/Specialty personas only):** up to 100 rows preloaded + up to 200 on demand, PII-scrubbed; **No** for Personal Trainer |
| **Redacted clinical document text** | Encrypted `medical.db` (`clinical_documents`) | Verified PDF upload or confirmed quarantine resolution | **Yes (Clinical/Specialty personas only):** top 10 documents preloaded (<= 4,000 chars each, PII-scrubbed) + up to 25 on demand; **No** for Personal Trainer |
| **Quarantined uploads** | Encrypted `medical.db` (`document_intake_staging`) | Name/DOB conflict or missing identity during upload | **Never** until explicitly confirmed or rerouted by the user |
| **Demographics, meds, vitals & symptoms** | Encrypted `medical.db` | Onboarding, verified PDF DOB confirmation, or in-chat updates | **Yes (PII-scrubbed):** age, sex, allergies, conditions, meds, measurements, symptoms; Personal Trainer sees distilled safety flags only |
| **Medical literature cache** | Encrypted `medical.db` (`grounding_evidence_*`) | De-identified PubMed / MedlinePlus / OpenFDA / DailyMed queries | **Yes (zero PHI):** up to 8 verbatim excerpts injected into synthesis & verifier prompts |
| **Workout goals, sessions & routines** | Encrypted `medical.db` (`training_*`, `workout_*`) | Workout logs, inline set/pain edits, goal updates, verified routine saves | **Yes (Personal Trainer):** deterministic load/progression analytics + active goal |
| **Allowlist, topic bindings, managed bots & audit** | Encrypted `control.db` | Provisioning, invite redemption/burn, topic/bot creation, update dedup, security drops | **Never** — used strictly for access control and routing |
| **Telegram cloud footprint** | Telegram Bot API | `/start <token>` and refused trainer uploads deleted; drafts auto-expire; PNG charts rendered strictly in RAM | N/A |
