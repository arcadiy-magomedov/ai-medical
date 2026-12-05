# 12 — SOTA v2 Phased Implementation Roadmap, Fresh-Install Initialization & Evaluation Gates

- **Document ID:** `SPEC-12`
- **Status:** Target v2 Execution Plan
- **Companion Specifications:** [`SPEC-08`](./08-sota-v2-architecture-and-mirobody-port.md), [`SPEC-09`](./09-terminology-series-and-temporal-data-model.md), [`SPEC-10`](./10-multimodal-ingestion-and-longitudinal-dynamics.md), [`SPEC-11`](./11-steward-v2-tools-sandbox-and-async-runtime.md)

---

## 1. Six-Wave Rollout Sequence (`v0.1.5` -> `v0.6.0`)

Delivery is structured into six implementation waves: **Wave 0** resolves runtime timeout and shutdown defects, while **Waves 1–5** layer the standardization engine, longitudinal biomarker dynamics, multimodal ingestion, `Steward 2.0` + `code_exec`, and the full longitudinal evaluation gate.

**Deployment decision (2026-12-05):** The next version starts from an empty data root; the operator removes the previous installation's data separately. Legacy vault upgrades, data backfills, and backward compatibility are out of scope. This supersedes earlier migration requirements; fresh schema initialization and safe restarts remain mandatory. No startup path may automatically delete an existing data root.

```mermaid
flowchart LR
    W0["Wave 0 (v0.1.5)<br/>Durable async jobs,<br/>Trainer upfront hydration &amp;<br/>shutdown crash fix"] --> W1["Wave 1 (v0.2.0)<br/>C# Standardization (LOINC/UCUM/ICPC-3),<br/>molar bridge, series_id &amp;<br/>fresh medical.db initialization"]
    W1 --> W2["Wave 2 (v0.3.0)<br/>Longitudinal math (Setpoint, prRI, RCV),<br/>Temporal Event Graph &amp;<br/>prRI-annotated PNG charts"]
    W1 --> W3["Wave 3 (v0.4.0)<br/>Hybrid PDF + VLM scan/photo/prose ingest,<br/>Telegram review cards &amp;<br/>negation-aware journal parser"]
    W2 --> W4["Wave 4 (v0.5.0)<br/>Steward 2.0 clinical passport,<br/>4 flat query tools &amp;<br/>sandboxed code_exec"]
    W3 --> W4
    W4 --> W5["Wave 5 (v0.6.0)<br/>End-to-end longitudinal,<br/>multimodal &amp; calibration<br/>evaluation suite"]
```

---

## 2. Work Breakdown & Verifiable Acceptance Criteria

### Wave 0 (`v0.1.5`) — Runtime Resilience, Durable Async Turns & Morning Crash Fixes
- **`W0-1` Idempotent `ManagedBotHostManager` Teardown:** Add atomic `Interlocked.Exchange(ref _disposed, 1)` guard in `DisposeAsync()`, decouple worker shutdown `CancellationTokenSource` from `BackgroundService` disposal order, and unify host disposal in `BotHostCommandLine`.
- **`W0-2` Upfront Deterministic Personal Trainer Context Hydration:** Preload `TrainingDiaryAnalysisDto`, active goal, and the read-only medical safety snapshot directly into the initial `PersonalTrainerCoach` prompt, eliminating redundant sequential tool round-trips.
- **`W0-3` Two-Loop Durable Job Engine (`background_jobs`):** Persist stage-checkpointed background jobs in SQLCipher, release the chat ingress gate in `< 2 s`, stream stage updates to Telegram, honor instant `[Stop]` cancellation, and resume interrupted jobs on daemon restart.
- **Exit Criteria:** Complex Personal Trainer program generation + local physician consultation completes reliably with zero `TimeoutException`; `systemctl restart aimed-bot` exits cleanly (`status=0/SUCCESS`, zero `ObjectDisposedException`).

---

### Wave 1 (`v0.2.0`) — `Mirobody` Terminology Port in C#, Fresh Schema & Unified Repositories
- **`W1-1` Bundled Open-Licensed Vocabulary Assets & `Cli -> ClinicalEngine` DAG Rule (`H23`, `H24`):** Package unmodified `ucum-essence.xml` (v2.2, SHA-256 verified), molar-mass tables (`166` analytes / `4,156` codes), `LOINC 2.83` clinical cut (`63,416` codes), verbatim `ICPC-3` (`1,218` codes, CC BY-ND), `dose_forms.tsv`, open-licensed `open_biological_variation.tsv` (per-row DOI & license tags; zero proprietary EFLM scraping), and curated EN / RU / CS `resolver_overrides.tsv`, `panel_terms.tsv`, and `symptoms_{en,ru,cs}.tsv` into a zero-GC `BinaryStringTable` bundle; permit `AiMedical.Cli -> AiMedical.ClinicalEngine` in `LayerDependencyTests.cs`.
- **`W1-2` Deterministic `StandardizationEngine` (`AiMedical.ClinicalEngine`):** Implement `NameFold`, comparator-preserving value parser, UCUM unit repair & dimensional converter, timing/specimen-aware lexical resolver, mass/molar sibling switcher, `SeriesKeyBuilder`, and exact `decimal` `MolarMassBridge`.
- **`W1-3` Fresh Schema Initialization & Single-Authority Repositories:** Create the current composite-FK `STRICT` schema directly for empty vaults (`washout_window_hours REAL`). All clinical and trainer readers/writers must use the same authoritative `observations` / `v_active_observations` / `medication_plans` data model. Do not retain legacy dual-writing or implement v2 backfills for this release. Initialization must be atomic, versioned, and idempotent.
- **Exit Criteria:** Pass `>= 800` multilingual (EN / RU / CS) golden lab-slip resolution cases (`0` false category merges, `100%` exact `mmol/L <-> mg/dL` series unification); an empty data root supports provisioning, onboarding, document ingestion, dependants, and workouts, and preserves all newly created records across restarts.

---

### Wave 2 (`v0.3.0`) — Personalized Longitudinal Math (`Setpoint`, `prRI`, `RCV`), Event Graph & Charts v2
- **`W2-1` `AiMedical.ClinicalEngine.Longitudinal` Module:** Open-licensed biological variation catalog ($CV_I$, $CV_G$, $[CV_{A,\min}, CV_{A,\max}]$), stationarity/pediatric/titration eligibility gates, Empirical-Bayes `Setpoint` and 95% `prRI` estimator, symmetric and log-normal Fokkema–Fraser `RCV` calculator, `Theil-Sen` velocity estimator ($n \ge 4$), trajectory shape classifier, and `ranges_differ` detector.
- **`W2-2` `TimelineEventProjector`:** Automatically project abnormal/`RCV` shifts, medication starts/titrations/stops, symptom transitions, and workout load/pain events into `clinical_timeline_events`.
- **`W2-3` Upgraded `InMemoryClinicalChartRenderer`:** Render cross-lab unified `series_id` PNG charts in RAM showing population reference shading, translucent green personal `prRI` bands, `RCV` callouts, and medication timeline markers.
- **Exit Criteria:** Deterministic detection of 100% of synthetic 5-year intra-reference personal drift cases (e.g., steady hemoglobin `155 -> 133 g/L` or creatinine `62 -> 89 umol/L`).

---

### Wave 3 (`v0.4.0`) — Hybrid Multimodal Ingestion (PDF + Scans/Photos + Prose) & Negation-Aware Journal
- **`W3-1` Per-Page Scan Classifier & Semantic Table Rule Extractor:** Implement text-density, raster-area, and overlaid-digit page routing plus header-semantic multilingual table extraction (including dual-column panels and `120/80` BP splitting).
- **`W3-2` Page-Scoped Vision-LLM & Clinical Prose Extractor:** Render scan/photo pages in RAM (`150 DPI`, `<= 2200 px`), extract verbatim lab rows and 4 classes of prose clinical events (diagnoses, med courses, imaging/procedure findings, follow-up directives) with mandatory verbatim substring `quote` verification.
- **`W3-3` Interactive Telegram Confirmation Cards (`HITL`):** Present Vision-LLM drafts with `[Confirm All]`, `[Edit Row]`, `[Resolve Code]`, `[Route to Family]`, and `[Discard]` buttons prior to final `observations` commit.
- **`W3-4` `JournalSentenceExtractor`:** Split free-text chat journal messages into coded symptoms, vitals, and medication events while enforcing negation, hypothetical, and other-subject guards.
- **Exit Criteria:** Smartphone photos of lab slips and prose-only discharge notes commit cleanly after confirmation; *"headache since yesterday, BP 145/90, no fever"* logs 1 symptom + 2 BP readings and records fever strictly as `absent_negated`.

---

### Wave 4 (`v0.5.0`) — `Steward 2.0` Clinical Passport, Flat Tools & Calculation Engine
- **`W4-1` Background `Steward 2.0` Compiler & Tuple-Level `StewardIntegrityGate`:** Recompute bounded clinical passports strictly from primary tables and longitudinal stats with joint verification of `{source_rid, value, unit, date, status, polarity}` and clock-boundary expiry (`valid_until_utc`).
- **`W4-2` Flat Closed-Schema Tool Suite + `compute_series_comparison`:** Replace legacy row-dump tools with `query_health_indicators` (self-teaching `catalogue` fallback, top-line `cut` notices, `longitudinal` view), `query_medications`, `query_temporal_events`, `query_clinical_documents`, and deterministic C# `compute_series_comparison` (minting verified `CalculationProvenanceId`s) with data-gated visibility.
- **`W4-3` Exploratory `code_exec` Scratchpad:** Integrate hardened `Jint 4.x` evaluator (`DisableClr`, `Date`/`Math.random` removed, `64 MiB` RAM cap, `100,000` statement cap, `5 s` timeout) over frozen detached inputs (`exploratory_untrusted` — never minting trusted provenance IDs).
- **Exit Criteria:** Constant $O(1)$ prompt token footprint across 5-year longitudinal records; `0%` negation-inversion or unverified-claim leakage into `Steward 2.0`; deterministic `compute_series_comparison` pre/post-therapy comparisons verified end-to-end.

---

### Wave 5 (`v0.6.0`) — Full Longitudinal, Multimodal & Calibration Evaluation Gate
- **`W5-1` Automated Longitudinal, Multimodal & Multi-Panel Calibration Benchmark Suite:** End-to-end synthetic multi-year cohorts (EN / RU / CS), stationary negative-control panels, pediatric growth controls, and crash/revocation resilience gates executed in CI before every release tag.
- **`W5-2` Command-Free Conversational & Multimodal Vision Workflows:** Implement the [SPEC-04 natural-language interaction override](./04-telegram-bot-and-cli-contracts.md#v2-override--natural-language-interaction-2026-12-05) and direct `AttachmentBlob` multimodal consultations for dermatologic/clinical photos and photographed/scanned lab reports. Remove mandatory slash-command activation and command-based guidance; route ordinary messages to patient-scoped tools, support conversational clarification/confirmation/cancellation, and preserve the original request across specialist routing.

---

## 3. Fresh-Install Initialization & Single-Authority Storage

The release targets a clean installation, not an upgrade of existing v1/v2 data:

1. **Empty-Root Provisioning:** Initialize encryption keys, `control.db`, and per-account SQLCipher vaults through the normal provisioning flow. Create the current schema atomically without first creating historical schemas and backfilling them.
2. **Safe Repeated Startup:** Record the schema version and leave an already initialized compatible vault and its records intact. Reject unsupported existing schemas explicitly; never reset or delete data automatically.
3. **Single-Authority Repositories:** Clinical ingestion, physician tools, trainer safety context, and longitudinal calculations read and write the same current tables. A fresh start does not justify split-brain storage or duplicate legacy writes.
4. **Fresh-Install Acceptance:** Exercise provisioning, invitation redemption, conversational onboarding, first upload, first clinical/trainer request, and restart with persisted records. Legacy-data migration is not a release gate.
5. **Native Linux ABI Verification (`H22`):** CI executes real container smoke tests on both `linux-x64` and `linux-arm64` verifying `PdfPig` character boxes and `PDFium` / `SkiaSharp.NativeAssets.Linux.NoDependencies` rendering on Cyrillic and Czech PDFs.

---

## 4. Quantitative Release Quality & Calibration Gates (`M6`)

| Benchmark / Gate | Required Release Target |
| :--- | :--- |
| **Fresh Installation & Restart** | Empty-root provisioning and onboarding succeed; first clinical/trainer workflows persist data; repeated startup preserves records; unsupported schemas produce an explicit error without automatic deletion |
| **Command-Free Telegram Workflows** | Training without activation, workout logging, chart requests, specialist consultation, patient clarification, extraction confirmation/correction, and cancellation complete through natural-language messages in EN / RU / CS; no user-authored slash commands, cross-patient side effects, or stale-confirmation commits |
| **Offline `LOINC` / `UCUM` Resolution Accuracy (EN / RU / CS)** | `>= 95%` recall on standard checkup panels; `0%` cross-specimen or category collisions |
| **Longitudinal Drift Sensitivity & Panel Calibration (`Setpoint` / `RCV`; `M6`)** | `>= 95%` sensitivity on true intra-reference drift cohorts **paired with `<= 5%` panel-wide false-positive rate** on stationary 20-analyte noise cohorts, and **`0%` false alarms** on pediatric growth, lab-method switches (`ranges_differ`), and post-treatment stabilization windows |
| **Pre-Egress Pixel & Identity Privacy (`H1`)** | `0` external Vision-LLM calls prior to local header quarantine check or without loopback / explicit ZDR consent; `100%` EXIF/metadata stripped |
| **Negation-Inversion & Tuple Entailment (`Steward 2.0` + `compute_series_comparison`; `H2`, `H3`)** | `0` negation flips; `100%` of `Steward` tuples jointly match `{rid, value, unit, date, status}`; `0` unverified `code_exec` numbers accepted as `CalculationProvenanceId` |
| **Durable Job Crash & Revocation Resilience (`H5`, `H13`–`H16`)** | `0` lost accepted updates or lost verified replies across simulated mid-stage kills; immediate abort on account/route revocation |
| **`.NET 10` Build, Cross-RID Native Smoke & SQLCipher `STRICT` Invariants (`H8`, `H9`, `H22`)** | `0` warnings/errors (`TreatWarningsAsErrors=true`); SQLite composite FK & single-head negative suite rejects 100% of cross-patient and cyclic-amendment writes; `linux-x64` + `linux-arm64` PDF render tests pass |

