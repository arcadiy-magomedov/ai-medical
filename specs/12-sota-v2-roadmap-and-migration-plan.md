# 12 — SOTA v2 Phased Implementation Roadmap, Lossless Vault Migration & Evaluation Gates

- **Document ID:** `SPEC-12`
- **Status:** Target v2 Execution Plan
- **Companion Specifications:** [`SPEC-08`](./08-sota-v2-architecture-and-mirobody-port.md), [`SPEC-09`](./09-terminology-series-and-temporal-data-model.md), [`SPEC-10`](./10-multimodal-ingestion-and-longitudinal-dynamics.md), [`SPEC-11`](./11-steward-v2-tools-sandbox-and-async-runtime.md)

---

## 1. Six-Wave Rollout Sequence (`v0.1.5` -> `v0.6.0`)

Delivery is structured into six independently shippable release waves: **Wave 0** immediately resolves live production timeout and shutdown defects, while **Waves 1–5** layer the standardization engine, longitudinal biomarker dynamics, multimodal ingestion, `Steward 2.0` + `code_exec`, and encrypted off-host backups without losing existing patient data.

```mermaid
flowchart LR
    W0["Wave 0 (v0.1.5)<br/>Durable async jobs,<br/>Trainer upfront hydration &amp;<br/>shutdown crash fix"] --> W1["Wave 1 (v0.2.0)<br/>C# Standardization (LOINC/UCUM/ICPC-3),<br/>molar bridge, series_id &amp;<br/>medical.db Schema v3 migration"]
    W1 --> W2["Wave 2 (v0.3.0)<br/>Longitudinal math (Setpoint, prRI, RCV),<br/>Temporal Event Graph &amp;<br/>prRI-annotated PNG charts"]
    W1 --> W3["Wave 3 (v0.4.0)<br/>Hybrid PDF + VLM scan/photo/prose ingest,<br/>Telegram review cards &amp;<br/>negation-aware journal parser"]
    W2 --> W4["Wave 4 (v0.5.0)<br/>Steward 2.0 clinical passport,<br/>4 flat query tools &amp;<br/>sandboxed code_exec"]
    W3 --> W4
    W4 --> W5["Wave 5 (v0.6.0)<br/>Zero-Knowledge S3/R2/B2 backup<br/>(aimed backup / restore) &amp;<br/>full longitudinal eval suite"]
```

---

## 2. Work Breakdown & Verifiable Acceptance Criteria

### Wave 0 (`v0.1.5`) — Runtime Resilience, Durable Async Turns & Morning Crash Fixes
- **`W0-1` Idempotent `ManagedBotHostManager` Teardown:** Add atomic `Interlocked.Exchange(ref _disposed, 1)` guard in `DisposeAsync()`, decouple worker shutdown `CancellationTokenSource` from `BackgroundService` disposal order, and unify host disposal in `BotHostCommandLine`.
- **`W0-2` Upfront Deterministic Personal Trainer Context Hydration:** Preload `TrainingDiaryAnalysisDto`, active goal, and the read-only medical safety snapshot directly into the initial `PersonalTrainerCoach` prompt, eliminating redundant sequential tool round-trips.
- **`W0-3` Two-Loop Durable Job Engine (`background_jobs`):** Persist stage-checkpointed background jobs in SQLCipher, release the chat ingress gate in `< 2 s`, stream stage updates to Telegram, honor instant `[Stop]` cancellation, and resume interrupted jobs on daemon restart.
- **Exit Criteria:** Complex Personal Trainer program generation + local physician consultation completes reliably with zero `TimeoutException`; `systemctl restart aimed-bot` exits cleanly (`status=0/SUCCESS`, zero `ObjectDisposedException`).

---

### Wave 1 (`v0.2.0`) — `Mirobody` Terminology Port in C#, `medical.db` Schema v3 & Unified Repository Cutover
- **`W1-1` Bundled Open-Licensed Vocabulary Assets & `Cli -> ClinicalEngine` DAG Rule (`H23`, `H24`):** Package unmodified `ucum-essence.xml` (v2.2, SHA-256 verified), molar-mass tables (`166` analytes / `4,156` codes), `LOINC 2.83` clinical cut (`63,416` codes), verbatim `ICPC-3` (`1,218` codes, CC BY-ND), `dose_forms.tsv`, open-licensed `open_biological_variation.tsv` (per-row DOI & license tags; zero proprietary EFLM scraping), and curated EN / RU / CS `resolver_overrides.tsv`, `panel_terms.tsv`, and `symptoms_{en,ru,cs}.tsv` into a zero-GC `BinaryStringTable` bundle; permit `AiMedical.Cli -> AiMedical.ClinicalEngine` in `LayerDependencyTests.cs`.
- **`W1-2` Deterministic `StandardizationEngine` (`AiMedical.ClinicalEngine`):** Implement `NameFold`, comparator-preserving value parser, UCUM unit repair & dimensional converter, timing/specimen-aware lexical resolver, mass/molar sibling switcher, `SeriesKeyBuilder`, and exact `decimal` `MolarMassBridge`.
- **`W1-3` Step-Indexed Lossless `Schema v2 -> v3` Migration & Atomic Reader/Writer Cutover (`H11`, `H12`):** Refactor `MedicalVaultSchemaMigrator` to use an immutable step-version array (`[(1, ...), (2, ...), (3, ...)]` rather than querying mutable `CurrentVersion`), create composite-FK `STRICT` v3 tables (`washout_window_hours REAL`), backfill all v2 rows, **and atomically switch `SqlitePatientClinicalScope`, `SqliteMedicalVaultRepository`, and `SqliteTrainerPatientScope` to read/write v3 `observations` / `v_active_observations` / `medication_plans` in Wave 1** (eliminating any split-brain across Waves 1–4 and fencing older v0.1.x binaries via `schema_migrations` version `3`).
- **Exit Criteria:** Pass `>= 800` multilingual (EN / RU / CS) golden lab-slip resolution cases (`0` false category merges, `100%` exact `mmol/L <-> mg/dL` series unification); populated v2 vault fixture (including fractional `0.5`h washouts, dependants, and workouts) upgrades cleanly and serves existing + new turns from v3 tables.

---

### Wave 2 (`v0.3.0`) — Personalized Longitudinal Math (`Setpoint`, `prRI`, `RCV`), Event Graph & Charts v2
- **`W2-1` `AiMedical.ClinicalEngine.Longitudinal` Module:** Curated EFLM biological variation catalog ($CV_I$, $CV_G$), acute-inflammation outlier gate, Empirical-Bayes `Setpoint` and 95% `prRI` estimator, symmetric and log-normal Fokkema–Fraser `RCV` calculator, `Theil-Sen` velocity estimator, trajectory shape classifier, and `ranges_differ` detector.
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

### Wave 4 (`v0.5.0`) — `Steward 2.0` Clinical Passport, Flat Tools & `code_exec` Sandbox
- **`W4-1` Background `Steward 2.0` Compiler & `StewardIntegrityGate`:** Recompute bounded clinical passports strictly from primary tables and longitudinal stats with mechanical verification of all `source_rids`, numeric values, and negation polarities.
- **`W4-2` Flat Closed-Schema Tool Suite:** Replace legacy row-dump tools with `query_health_indicators` (self-teaching `catalogue` fallback, top-line `cut` notices, `longitudinal` view), `query_medications`, `query_temporal_events`, and `query_clinical_documents` with data-gated visibility.
- **`W4-3` Managed `code_exec` Sandbox:** Integrate hardened `Jint` evaluator (`DisableClr`, `64 MiB` RAM cap, `100,000` statement cap, `5 s` timeout) receiving `data` and `results` globals and propagating `source_rids` into `ClinicalEntailmentGate`.
- **Exit Criteria:** Constant $O(1)$ prompt token footprint across 5-year longitudinal records; `0%` negation-inversion or unverified-claim leakage into `Steward 2.0`; deterministic `code_exec` pre/post-therapy comparisons verified end-to-end.

---

### Wave 5 (`v0.6.0`) — Zero-Knowledge Off-Host Backup & Full Clinical Evaluation Gate
- **`W5-1` Encrypted Cloud Backup (`aimed backup` / `aimed restore` + scheduled worker):** Online SQLCipher snapshot + incremental `.enc` blob sync sealed with client-side `AES-256-GCM` to S3-compatible storage (Cloudflare R2 / Backblaze B2 / MinIO) or external mount.
- **`W5-2` Automated Longitudinal & Multimodal CI Benchmark Suite:** Full regression gate executed before every release tag.

---

## 3. Lossless Vault Migration & Single-Authority Cutover (`Schema v2 -> v3`; `H11`, `H12`)

On startup against an existing v2 vault, `MedicalVaultMigrator` executes inside a single atomic SQLCipher transaction per user:

1. **Step-Indexed Migration Bookkeeping (`H12-A`):** Historical migration steps (`v1`, `v2`) pin literal version numbers (`1`, `2`) when checking `schema_migrations` rather than referencing `CurrentVersion` (`3`), preventing `UNIQUE constraint failed: schema_migrations.name` on upgrade.
2. **Lossless Backfill (`H12-B`):** Existing `lab_observations`, `clinical_documents`, `medications_and_supplements` (preserving fractional `REAL` `washout_window_hours`), `anthropometrics_timeseries`, and `symptom_episodes` rows migrate into `extractions`, `observations` (`revision_seq = 1`, `lineage_root_id = observation_id`), `observation_codings`, `medication_plans`, and `clinical_timeline_events`.
3. **Immediate Single-Authority Repository Cutover (`H11`):** In the same Wave 1 release, all clinical and trainer repository readers/writers switch atomically to `v_active_observations` and `medication_plans` (legacy v2 tables are retained frozen for rollback inspection and guarded by read-only triggers so no stale code path can dual-write). Older binaries (`< v0.2.0`) fail fast on startup upon seeing `MAX(schema_migrations.version) > 2`.
4. **Native Linux ABI Verification (`H22`):** CI executes real container smoke tests on both `linux-x64` and `linux-arm64` verifying `PdfPig` character boxes and `PDFium` / `SkiaSharp.NativeAssets.Linux.NoDependencies` rendering on Cyrillic and Czech PDFs.

---

## 4. Quantitative Release Quality & Calibration Gates (`M6`)

| Benchmark / Gate | Required Release Target |
| :--- | :--- |
| **Offline `LOINC` / `UCUM` Resolution Accuracy (EN / RU / CS)** | `>= 95%` recall on standard checkup panels; `0%` cross-specimen or category collisions |
| **Longitudinal Drift Sensitivity & Panel Calibration (`Setpoint` / `RCV`; `M6`)** | `>= 95%` sensitivity on true intra-reference drift cohorts **paired with `<= 5%` panel-wide false-positive rate** on stationary 20-analyte noise cohorts, and **`0%` false alarms** on pediatric growth, lab-method switches (`ranges_differ`), and post-treatment stabilization windows |
| **Pre-Egress Pixel & Identity Privacy (`H1`)** | `0` external Vision-LLM calls prior to local header quarantine check or without loopback / explicit ZDR consent; `100%` EXIF/metadata stripped |
| **Negation-Inversion & Tuple Entailment (`Steward 2.0` + `compute_series_comparison`; `H2`, `H3`)** | `0` negation flips; `100%` of `Steward` tuples jointly match `{rid, value, unit, date, status}`; `0` unverified `code_exec` numbers accepted as `CalculationProvenanceId` |
| **Durable Job Crash, Revocation & Backup Recovery (`H5`–`H7`, `H13`–`H16`, `M1`)** | `0` lost accepted updates or lost verified replies across simulated mid-stage kills; immediate abort on account revocation; clean-container `aimed restore` passes with Offline Recovery Secret & rejects rolled-back manifests |
| **`.NET 10` Build, Cross-RID Native Smoke & SQLCipher `STRICT` Invariants (`H8`, `H9`, `H22`)** | `0` warnings/errors (`TreatWarningsAsErrors=true`); SQLite composite FK & single-head negative suite rejects 100% of cross-patient and cyclic-amendment writes; `linux-x64` + `linux-arm64` PDF render tests pass |

