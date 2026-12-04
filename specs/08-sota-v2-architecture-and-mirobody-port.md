# 08 — Next-Generation Longitudinal Architecture (v2): Mirobody C# Port & SOTA Foundations

- **Document ID:** `SPEC-08`
- **Status:** Target v2 Architecture Specification (RFC / Approved Target)
- **Target Runtime:** `.NET 10` (`net10.0`), SQLCipher 4 (`STRICT`), `Microsoft.Copilot.SDK` v2
- **Companion v2 Specifications:**
  - [`08-sota-v2-architecture-and-mirobody-port.md`](./08-sota-v2-architecture-and-mirobody-port.md) — Master v2 architecture, `Mirobody` C# extraction blueprint, peer-reviewed literature foundations, Telegram `CloudStorage` rejection, and Zero-Knowledge off-host backup.
  - [`09-terminology-series-and-temporal-data-model.md`](./09-terminology-series-and-temporal-data-model.md) — Offline standardization engine (`LOINC 2.83` / `UCUM 2.2` / `ICPC-3` / molar-mass bridges), unified `series_id` streams, append-only `medical.db` Schema v3 `STRICT`, and Temporal Event Graph.
  - [`10-multimodal-ingestion-and-longitudinal-dynamics.md`](./10-multimodal-ingestion-and-longitudinal-dynamics.md) — Hybrid born-digital + Vision-LLM page/prose ingestion with Telegram confirmation cards, negation-aware journal parser, and personalized longitudinal math (`Setpoint`, `prRI`, `RCV`, `Theil-Sen` slope).
  - [`11-steward-v2-tools-sandbox-and-async-runtime.md`](./11-steward-v2-tools-sandbox-and-async-runtime.md) — Hallucination-resistant recomputable `Steward 2.0` clinical passport, flat closed-schema query tools, sandboxed `code_exec` evaluator, and AMIE two-loop durable async job engine.
  - [`12-sota-v2-roadmap-and-migration-plan.md`](./12-sota-v2-roadmap-and-migration-plan.md) — Six-wave implementation roadmap, lossless `Schema v2 -> v3` vault migration, and quantitative evaluation gates.

---

## 1. Motivation: Core Architectural Limitations in v1 (`v0.1.0`–`v0.1.4`)

Production telemetry and recent medical AI literature (2024–2026) expose five structural limitations in the v1 baseline:

1. **Naive "Last 100 Rows" Context Dumping Instead of Longitudinal Reasoning.**
   Every clinical turn injects up to 100 recent lab rows and 10 document excerpts directly into the prompt. Older baselines drop out, long prompts suffer from *lost-in-the-middle* degradation, and identical analytes reported in different units across clinics (`mmol/L` vs `mg/dL`) fail to merge into a single longitudinal curve.
2. **Blindness to Patient-Specific Homeostatic Baselines.**
   Values are evaluated solely against broad population reference intervals printed on lab slips. A patient whose steady hemoglobin drops from `154 g/L` to `133 g/L` is marked "Normal" on paper despite a clinically significant personal decline.
3. **Blindness to Scans, Photos, and Unstructured Clinical Prose.**
   The v1 deterministic extractor reads digital PDF text layers only. Smartphone photos, paper scans, and the ~42% of actionable clinical facts embedded in free-text physician notes (diagnoses, drug starts/titrations/discontinuations, follow-up intervals) never enter structured timelines.
4. **Brittle Synchronous Turn Timeouts.**
   Multi-stage reasoning, sequential tool calls, and cross-persona consultations execute inside a single synchronous wall-clock budget, causing complex Personal Trainer or clinical turns to fail with 2-minute `TimeoutException` cliffs.
5. **Lack of an Ad-Hoc Deterministic Calculation Sandbox.**
   Any longitudinal comparison not anticipated by a hardcoded C# method (for example, *"compare mean fasting glucose 60 days before vs 60 days after starting metformin"*) cannot be computed deterministically over queried rows.

---

## 2. Why `Mirobody` Cannot Be Embedded Directly — and Our Pure C# Port Blueprint

### 2.1 Why Embedding `thetahealth/mirobody` as a Sidecar Is Rejected

Source inspection of `thetahealth/mirobody` shows that running it alongside `ai-medical` would break core security and deployment invariants:

- **Heavy Multi-Process Runtime:** `Mirobody` is a Python 3.12 (`FastAPI` + `numpy` + `deepagents` + `wasmtime`) service coupled to **PostgreSQL + pgvector**, whereas `ai-medical` ships as a single self-contained `.NET 10` executable with zero external databases or containers.
- **Incompatible At-Rest Encryption Boundary:** In `Mirobody` (`schema/30_observations.sql`), printed test names, numeric values, and units sit in shared cleartext PostgreSQL columns (only `note_text` is encrypted). `ai-medical` enforces physical per-user **SQLCipher 4 (`AES-256`)** vaults keyed via `HKDF-SHA256`.
- **Subprocess Spawning Prohibition:** `ADR-006` bans `System.Diagnostics.Process` across all `src/` assemblies, forbidding Python or Docker sidecar invocation.

### 2.2 Component-by-Component `Mirobody` (Apache-2.0) -> C# (`.NET 10`) Port Matrix

`Mirobody`'s domain kernel and curated terminology tables are Apache-2.0 licensed (paired with redistributable `LOINC 2.83`, `UCUM 2.2`, and `ICPC-3` CC BY-ND assets). We extract its data assets and reimplement its standardization, query, and sandbox semantics natively in C#:

| `Mirobody` Module (Python / SQL) | Core Capability | Target C# Module in `ai-medical` | Enhancement in Our C# Port |
| :--- | :--- | :--- | :--- |
| `mirobody/_strtab.py` + `_bundle.py` | Zero-object UTF-8 byte-slice string tables (`blob + int32 offsets`) and CSR alias postings (eliminates ~360 MB heap overhead) | `AiMedical.ClinicalEngine.Terminology` (`BinaryStringTable`, `FieldTable` over `ReadOnlyMemory<byte>` / `MemoryMappedFile`) | Sub-millisecond `ReadOnlySpan<byte>.SequenceCompareTo` binary search with near-zero GC heap allocation |
| `res/loinc/*`, `engine/resolver.py`, `lexical.py` | Offline lexical resolution across 63,416 `LOINC 2.83` codes (1.02M+ designations across 21 linguistic variants), draw-timing & specimen rules, and explicit abstention (`!category`, `!ambiguous`) | `AiMedical.ClinicalEngine.Terminology.LoincLexicalResolver` + curated EN / RU / CS `resolver_overrides.tsv` | Native coverage for Russian, Czech, and English lab panels (Synlab, Unilabs, Invitro, Gemotest, Quest, Labcorp) |
| `res/ucum/ucum-essence.xml`, `units/*`, `res/molar/*` | Verbatim `UCUM 2.2` validation (345 units across 60 property families), OCR unit-typo repair (`mmol/1` -> `mmol/L`), dimensional analysis, and molar-mass table (166 analytes / 4,156 LOINC codes) | `AiMedical.ClinicalEngine.Units` (`UcumEssenceCatalog`, `MolarMassBridge`) using `decimal` | Exact base-10 `decimal` arithmetic eliminating binary floating-point drift |
| `standardize/series.py` | Unifies mass/molar and method-variant LOINC codes into a single series `series_id = loinc:COMPONENT\|SYSTEM\|TIME\|SCALE\|dim(PROPERTY)` | `AiMedical.ClinicalEngine.Standardization.SeriesKeyBuilder` | Directly feeds personalized `Setpoint`, `prRI`, and `RCV` longitudinal calculators |
| `res/icpc3/*`, `standardize/icpc3.py` | Verbatim `ICPC-3` `S` & `D` components (1,218 codes, CC BY-ND) + patient-language phrase tables (`symptoms_en.tsv`, `symptoms_ru.tsv`, plus new `symptoms_cs.tsv`) | `AiMedical.ClinicalEngine.Terminology.Icpc3Resolver` | Strictly separated symptom vs condition indexes that abstain instead of guessing |
| `collect/sentence.py` | Splits free-text journal entries into symptoms, measurements, and drug mentions with verbatim substring checks and negation/hypothetical/other-person filtering | `AiMedical.Harness.Ingestion.JournalSentenceExtractor` + deterministic C# filter | Seamless logging of symptoms, blood pressure (`120/80`), weight, and stopped meds directly from chat prose |
| `documents/extract.py` + `table_indicators.py` + `indicator_extractor.py` | Per-page scan detection (including stamped/watermarked scans), header-driven table parsing without an LLM, and Vision-LLM extraction for scans & remainder text | `AiMedical.Storage.Documents` + `AiMedical.Harness.Ingestion` | Interactive Telegram confirmation card before committing VLM-read digits + structured clinical prose event extraction |
| `schema/30_observations.sql` + `31_medications.sql` | Append-only observations, coding history, non-destructive `amends` overlays, `day_authority` source election, and stateful medication plans/courses | `AiMedical.Storage` (`medical.db` Schema v3 `STRICT` in SQLCipher) | Full per-user SQLCipher encryption + household `patient_id` isolation |
| `collect/query.py` + `docs/answers.md` | Flat closed-schema tools `query_health_indicators` (`catalogue`, `latest`, `raw`, `day/week/month`, `stats`, `trend`) and `query_medications` (`plan`, `log`, `history`) with `ranges_differ` and `cut` headers | `AiMedical.Harness.Tools` (`HealthIndicatorQueryService`, `MedicationQueryService`) | Adds `longitudinal` view (`Setpoint`, `prRI`, `RCV`, `Theil-Sen` slope) and `query_temporal_events` |
| `agent/js_sandbox.py` + `code_tool.py` | In-process `code_exec` sandbox receiving queried `data` and `results` globals automatically with `rid` provenance | `AiMedical.Harness.Sandbox.DeterministicJsSandbox` (managed AST interpreter with zero CLR/IO/network) | Pure managed `.NET` sandbox (64 MiB cap, 100k statement cap, 5s timeout) — zero Docker or native WASM dependencies |

---

## 3. Peer-Reviewed Research Foundations (2024–2026)

Every architectural pillar in v2 implements validated findings from recent clinical AI and laboratory medicine publications:

1. **Patient-Specific Homeostatic Setpoints (`Setpoint`), Personalized Reference Intervals (`prRI`), and Reference Change Values (`RCV`):**
   - *Foy et al., Nature (2024)* — *"Haematological setpoints are a stable and patient-specific deep phenotype"*; *Clinical Chemistry (2025)* — *"Utilizing the Stability of Individual Homeostatic Setpoints over Time"*.
   - **Design Application:** For every biomarker series with sufficient steady-state history, `AiMedical.ClinicalEngine` computes an Empirical-Bayes personal setpoint and 95% `prRI`, alongside consecutive `RCV` thresholds grounded in EFLM biological variation ($CV_I$), flagging meaningful drift inside population reference ranges.
2. **Computable Longitudinal Journeys from Both Tables and Unstructured Prose:**
   - *Mount Sinai, Nature Medicine (2026)* — *"Computable longitudinal patient journeys from structured and unstructured EHR data"*; *TrajOnco, npj Digital Medicine (2026)*; *TIMER (2025)*.
   - **Design Application:** Document ingestion extracts dated diagnoses, medication starts/titrations/stops, imaging/procedure findings, and follow-up plans from narrative clinical notes alongside tabular labs, indexing all of them in a unified `clinical_timeline_events` graph.
3. **Hallucination-Resistant Recomputable `Steward 2.0` State Projection:**
   - *TRACE, TU Dresden (arXiv:2602.12833, 2026)*; *MemBook (EMNLP 2026)*; *npj Digital Medicine (2025)* (medical summarization hallucination & negation-inversion taxonomy).
   - **Design Application:** Separates static clinical protocols from a compact dynamic patient state (`Steward`). To prevent *hallucination calcification*, `Steward 2.0` **never summarizes a prior summary** — it recomputes from immutable primary records and passes a deterministic C# `StewardIntegrityGate` verifying primary `rid` existence, numeric fidelity, and negation polarity (`present` vs `absent_negated`).
4. **Confidence-Guided Multimodal Extraction with Human-in-the-Loop Verification:**
   - *IJDAR / Springer (2026)* and *IEEE (2026)* — empirical benchmarks of VLM digit hallucinations on dense tables.
   - **Design Application:** Born-digital tables bypass LLMs via deterministic header rules; scans and photos use page-scoped Vision-LLM JSON extraction without ontology guessing, gated by a 1-tap Telegram confirmation card before committing to `observations`.
5. **Two-Loop Asynchronous Clinical & Coaching Runtime:**
   - *Google AMIE, Nature (2026)* — *"Towards conversational artificial intelligence for disease management"*.
   - **Design Application:** Splits a sub-2-second synchronous Dialogue Ingress Loop from a checkpointed Durable Management Reasoning Loop (`background_jobs`), eliminating 2-minute synchronous turn timeouts while preserving live Telegram progress drafts and instant `Stop` cancellation.

---

## 4. Storage Decision: Rejecting Telegram `CloudStorage` in Favor of Zero-Knowledge Off-Host Backup

### 4.1 Why Telegram `CloudStorage` (`WebApp.CloudStorage`) Cannot Store Health Records

Evaluation against the official Telegram Mini Apps specification (Bot API 6.9+ / 10.1) disqualifies `CloudStorage` on three hard technical grounds:

1. **Zero Bot-Server Access:** `WebApp.CloudStorage` is exclusively a client-side JavaScript API inside an open Mini App WebView. The Bot HTTP API exposes **no server-side read/write methods** for `CloudStorage` — standard chat/topic messages and background tasks cannot access it at all.
2. **4 MiB Hard Storage Ceiling & No Query Engine:** Capped at `1,024` keys × `4,096` characters (`~4 MiB` of flat strings per user). Multi-year biomarker series, encrypted source PDFs/photos, and indexed temporal queries cannot fit.
3. **Plaintext Cloud Residency:** Storing health state inside messenger-hosted key-value storage violates our zero-trust PHI boundary.

### 4.2 Target v2 Durability Architecture: Local SQLCipher + Generation-Consistent Zero-Knowledge Cloud Backup

To achieve hardware-failure resilience without sacrificing sub-millisecond local SQL queries or zero-knowledge privacy:

- **Primary Runtime Store & Immutable Versioned Blobs:**
  - Remains local per-user SQLCipher 4 (`control.db` and `users/{user_id}/medical.db`) plus `AES-256-GCM` `blobs/{blob_version_id}.enc`.
  - **Immutable Blob Versioning (`H6`):** Encrypted blob files are never overwritten in place. Operations that re-bind AAD (such as quarantine rerouting to another family member) write a fresh `{blob_version_id}.enc` and mark the prior version for deferred garbage collection only after all active backup generations release their pin.
- **Offline Recovery Key Hierarchy for Clean-Host Disaster Recovery (`H7`):**
  - `aimed backup init` generates a 256-bit **Offline Recovery Secret** (printed once as a checksummed recovery key for the operator's offline password manager / paper safe, **never** uploaded unwrapped).
  - Each backup manifest stores `wrapped_vault_master_key` (`{DataRoot}/.master.key` wrapped via `AES-256-GCM` under an `HKDF-SHA256` key derived from the Offline Recovery Secret + per-generation salt), enabling `aimed restore --from <uri> --recovery-key-stdin` on a completely bare replacement host when the original disk is lost.
- **Generation-Consistent Capture & Anti-Rollback Signed Manifests (`H6`, `M1`):**
  1. Pin blob garbage collection for the duration of the backup pass.
  2. Capture `control.db` and every user's `medical.db` via the **SQLite Online Backup API**, recording exact database SHA-256 digests and `control_state.allowlist_revision`.
  3. Upload referenced immutable `.enc` blobs and encrypted DB chunks (`AES-256-GCM`, fresh 96-bit CSPRNG nonce per chunk, AAD bound to `(installation_id, generation_seq, object_path, chunk_index)`).
  4. Publish `manifests/{generation_seq:D12}.manifest` **last** (two-phase commit), authenticated with `HMAC-SHA256` (derived from the Offline Recovery Secret) over the complete chunk/blob inventory, monotonic `generation_seq`, `created_at_utc`, and `allowlist_revision`.
  5. **Anti-Rollback Fence on Restore:** If a restored manifest's `created_at_utc` exceeds the staleness window (`> 24h`) or has no local sequence anchor, `aimed restore` requires `--accept-manifest-timestamp <utc>`, automatically cancels all persisted `background_jobs` (`cancelled_on_restore`), and forces allowlist/invite re-verification before polling resumes — preventing a compromised bucket from replaying stale state or revoked authorizations.

---

## 5. High-Level v2 System Data-Flow Diagram

```mermaid
flowchart TB
    subgraph TG["Telegram Client (Private Forum Topics & Dedicated Managed Bots)"]
        U_MSG(["Incoming message:<br/>question / journal / PDF / photo / callback"])
        U_HITL["Interactive Scan/Photo Review Card<br/>Confirm All | Edit Row | Route to Family"]
        U_OUT["Streaming Draft + Stop Button<br/>Rich Markdown Answer + prRI Trend Charts"]
    end

    subgraph LOOP1["Loop 1: Fast Synchronous Ingress (under 2s)"]
        GATE["Allowlist, Dedup &<br/>Topic-to-Patient Routing"]
        FAST_ACT["Immediate Actions:<br/>- instant Stop cancellation<br/>- mid-turn elicitation resolution<br/>- fast workout set / journal log<br/>- enqueue durable background job"]
    end

    subgraph LOOP2["Loop 2: Checkpointed Asynchronous Job Engine"]
        JOBS[("SQLCipher: background_jobs<br/>crash-resilient checkpoints,<br/>live Telegram stage updates")]
        INGEST["Hybrid Document Ingestion:<br/>1. Digital tables -> deterministic rules<br/>2. Scans/photos & prose -> Vision-LLM<br/>3. Await user confirmation when VLM-sourced"]
        STD["C# Standardization Engine (ported from Mirobody):<br/>LOINC 2.83 + UCUM 2.2 + Molar Bridge + ICPC-3<br/>Unifies readings into canonical series_id"]
        STEWARD["Steward 2.0 (recomputed from primary rows):<br/>compact clinical passport verified for<br/>primary rid existence & negation polarity"]
        AGENTS["Specialist Council + Personal Trainer:<br/>hydrated with Steward 2.0 passport,<br/>query flat tools + code_exec sandbox,<br/>verified by cross-model safety gate"]
    end

    subgraph VAULT["Per-User Encrypted Vault (SQLCipher v3 + AEAD Blobs)"]
        OBS[("Append-Only Observations<br/>+ Medication Plans + Temporal Event Graph")]
        DYN["Longitudinal Dynamics Math (C# decimal):<br/>Personal Setpoint, prRI, RCV, Theil-Sen Slope"]
        SNAP[("Verified Steward 2.0 Snapshot")]
        BACKUP["Zero-Knowledge Encrypted Backup<br/>(S3 / Cloudflare R2 / Backblaze B2)"]
    end

    U_MSG --> GATE --> FAST_ACT
    FAST_ACT --> JOBS
    JOBS --> INGEST --> U_HITL --> STD --> OBS
    OBS --> DYN --> STEWARD --> SNAP
    JOBS --> AGENTS
    SNAP --> AGENTS
    OBS --> AGENTS
    DYN --> AGENTS
    AGENTS --> U_OUT
    OBS -.-> BACKUP

    classDef db fill:#fff3cd,stroke:#d39e00,color:#1f1f1f
    classDef llm fill:#e2d9f3,stroke:#6f42c1,color:#1f1f1f
    classDef tg fill:#d1e7dd,stroke:#198754,color:#1f1f1f
    class JOBS,OBS,SNAP,BACKUP db
    class INGEST,STEWARD,AGENTS llm
    class U_MSG,U_HITL,U_OUT tg
```

---

## 6. Clean-Architecture `.NET 10` Assembly Boundaries & Pinned Native Dependencies in v2

The 7-project `src/` DAG enforced by `AiMedical.Architecture.Tests` (`NetArchTest`) is preserved with one explicit, narrowly scoped ADR-007 amendment (`H23`): **`AiMedical.Cli` is permitted to reference `AiMedical.ClinicalEngine`** (which is 100% pure deterministic offline C# depending only on `AiMedical.Domain`, with zero LLM/network/Copilot SDK packages) so `aimed vocabulary verify` and `aimed recode` reuse the single canonical standardization engine without duplicating logic in `Storage`. `AiMedical.Harness` and `AiMedical.Grounding` remain strictly forbidden in `AiMedical.Cli`.

| Assembly | Project References | New v2 Modules | Pinned External NuGet & Native Allowance |
| :--- | :--- | :--- | :--- |
| `AiMedical.Domain` | *(none)* | `SeriesId`, `ObservationRecord`, `CodingDecision`, `MedicationPlan`, `TimelineEvent`, `LongitudinalSeriesStats`, `StewardClinicalPassportDto`, `BackgroundJobRecord`, flat tool DTOs | **Zero external packages** |
| `AiMedical.ClinicalEngine` | `AiMedical.Domain` | `Terminology` (`BinaryStringTable`, `LoincLexicalResolver`, `Icpc3Resolver`), `Units` (`UcumEssenceCatalog`, `MolarMassBridge`), `Standardization` (`SeriesKeyBuilder`, `TableRuleExtractor`, `NegationGuard`), `Longitudinal` (`SetpointCalculator`, `RcvCalculator`, `TheilSenTrendCalculator`), `CohortComparisonCalculator` | **Zero LLM / network SDKs** (100% deterministic C# `decimal`) |
| `AiMedical.Grounding` | `AiMedical.Domain` | PHI-firewalled biomedical & sports-science evidence connectors + public pharmacogenomic/drug-interaction reference lookups (CPIC CC0) | HTTP / Resilience (`Azure.Identity` forbidden) |
| `AiMedical.Storage` | `AiMedical.Domain` | `medical.db` **Schema v3** migrator & repositories (`observations`, `medication_plans`, `clinical_timeline_events`, `patient_clinical_state_snapshots`, `background_jobs`), in-memory PDF geometry + rasterizer, `prRI`-annotated PNG charts, encrypted S3 backup client | `Microsoft.Data.Sqlite.Core`, `SQLitePCLRaw.bundle_e_sqlcipher`, **`UglyToad.PdfPig`** (MIT, managed character/image bounding boxes), **`PDFtoImage`** (Apache-2.0) + non-V8 BSD-3 **`bblanchon/pdfium-binaries`** (`linux-x64` & `linux-arm64`) + **`SkiaSharp.NativeAssets.Linux.NoDependencies`** (MIT, zero system font/AGPL dependencies; `H22`) |
| `AiMedical.Harness` | `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding` | Multimodal page/prose extractor, `JournalSentenceExtractor`, `Steward 2.0` + tuple-level `StewardIntegrityGate`, 4 flat query tools + deterministic `compute_series_comparison`, exploratory `DeterministicJsSandbox` (`Jint 4.x`), checkpointed turn orchestrators | `Microsoft.Copilot.SDK`, `Azure.Identity`, `Jint` (pinned `4.x`, CLR/IO/Date/randomness disabled) |
| `AiMedical.Bot.Host` | `AiMedical.Domain`, `AiMedical.Harness`, `AiMedical.Storage` | Two-loop update dispatcher with `control.db` atomic inbox relay, `DurableJobProcessor` hosted worker, pre-egress scan consent & review cards, idempotent `ManagedBotHostManager` shutdown | `Telegram.Bot`, `System.CommandLine` |
| `AiMedical.Cli` (`aimed`) | `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Storage` | `aimed backup init / run`, `aimed restore`, `aimed vocabulary verify`, and `aimed recode` | `System.CommandLine`, `Azure.Identity` (`Harness` & `Grounding` forbidden) |

