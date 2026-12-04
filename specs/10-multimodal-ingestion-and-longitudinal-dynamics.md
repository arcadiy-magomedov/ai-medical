# 10 — Multimodal Document & Prose Ingestion and Personalized Longitudinal Biomarker Dynamics

- **Document ID:** `SPEC-10`
- **Status:** Target v2 Architecture Specification
- **Target Assemblies:** `AiMedical.ClinicalEngine`, `AiMedical.Storage`, `AiMedical.Harness`, `AiMedical.Bot.Host`
- **Design Lineage:** `thetahealth/mirobody` (`documents/extract.py`, `table_indicators.py`, `sentence.py`), *Foy et al., Nature (2024)*, *Clinical Chemistry (2025)*, *Mount Sinai, Nature Medicine (2026)*, *IJDAR / Springer (2026)*

---

## Part A. Hybrid Multimodal Document, Prose & Journal Ingestion

### 1. Per-Page Scan Classifier: Born-Digital Layers vs Watermarked Scans & Photos

Hospital PDFs frequently embed a rasterized scan of a laboratory table underneath a born-digital letterhead, footer, or `CONFIDENTIAL` text watermark. Naive "does the PDF contain text?" checks misclassify these pages as born-digital and silently drop the entire scanned lab panel.

`ai-medical` v2 evaluates **each page independently** in RAM using three deterministic rules ported from `Mirobody` (`#304` / `#317`):

1. **Minimum Text Layer Threshold (`MinPageTextChars = 40`):** Pages with fewer than 40 characters in their embedded text layer always route to the Vision-LLM reader.
2. **Dominant Raster Coverage (`ScanImageAreaFraction >= 0.50`):** Any page whose embedded raster images cover at least 50% of the page area becomes a scan candidate, **even when headers and footers exceed 40 characters**.
3. **Overlaid Numeric Text Check (`MaxOverlaidScanChars = 20` + Digit Presence):** A raster-dominated page stays on the born-digital text path **only** when at least 20 text-layer characters sit geometrically **inside** the image bounding box **and contain at least one digit** (distinguishing born-digital text over letterhead graphics from a scan stamped with a text watermark).

```mermaid
flowchart TD
    IN(["Incoming message: PDF, photo (JPEG/PNG/WebP/HEIC/TIFF), or table"]) --> DEDUP["Verify size (&lt;= 20 MiB), magic bytes &amp; SHA-256 dedup;<br/>seal raw file into AES-256-GCM .enc blob"]
    DEDUP --> SPLIT["Split into page descriptors in RAM"]

    SPLIT --> PAGE_KIND{"Per-page classifier:<br/>text density, raster area &amp; overlaid digits"}

    PAGE_KIND -- "Trusted Born-Digital Layer" --> DET_TABLE["Step A1. Deterministic TableRuleExtractor (zero LLM):<br/>maps columns by multilingual header semantics (EN / RU / CS),<br/>splits dual-column panels &amp; 120/80 BP pairs"]
    DET_TABLE --> REM_CHK{"Unparsed narrative text remains<br/>(clinical notes, diagnoses, med changes)?"}
    REM_CHK -- Yes --> PROSE_LLM["Step A2. Closed-schema LLM prose extractor<br/>(in-prose readings + diagnoses + meds + follow-ups)"]
    REM_CHK -- No --> MERGE_DRAFT

    PAGE_KIND -- "Smartphone Photo or Raster Scan" --> RENDER["Render page in RAM (150 DPI, max edge &lt;= 2200 px, &lt;= 6 MiB)<br/>+ optional local header PII crop/mask"]
    RENDER --> VLM_PAGE["Step B. Page-scoped Vision-LLM extraction (bounded concurrency):<br/>copies printed rows &amp; prose clinical facts verbatim,<br/>NEVER inventing ontology codes"]

    PROSE_LLM --> MERGE_DRAFT
    VLM_PAGE --> MERGE_DRAFT["Assemble document draft + Patient Identity Guard<br/>+ run C# StandardizationEngine (Spec 09) on every item"]

    MERGE_DRAFT --> SOURCE_CHK{"Contains Vision-LLM rows<br/>or unresolved needs_input codes?"}
    SOURCE_CHK -- "Pure digital tables &amp; verified identity" --> AUTO_SAVE["Atomic commit to medical.db<br/>+ Rich summary card + enqueue Steward 2.0 rebuild"]
    SOURCE_CHK -- "Vision-LLM digits or ambiguous rows" --> HITL_STAGE["Stage draft as awaiting_user_confirmation"]
    HITL_STAGE --> HITL_CARD["TELEGRAM OUTBOUND: extracted table &amp; prose summary<br/>Buttons: [Confirm All] [Edit Row] [Resolve Code] [Route to Family] [Discard]"]
```

---

### 2. Three Safeguards Against Extraction Failures

1. **Header-Semantic Column Mapping (Never Positional Guessing):**
   `TableRuleExtractor` maps columns by normalized header tokens across English, Russian, and Czech (`Test / Показатель / Název`, `Result / Результат / Výsledek`, `Out of Range`, `Unit / Ед. изм. / Jednotka`, `Reference / Референс / Meze`, `Flag`), splits side-by-side dual panels, borrows headers across page breaks when cell types agree, and discards non-clinical footer rows (`Reviewed by`, `Page 2 of 4`).
2. **Page-by-Page Chunking (`<= 3,000` chars or 1 page per call) + `RemainderNote`:**
   Sending a 7–11 page checkup booklet in a single prompt causes models to drop interior tables. Each page is extracted independently (up to 4 pages concurrently), and post-table leftover prose carries an explicit framing header so the model never dismisses residual clinical text as boilerplate.
3. **Interactive Human-in-the-Loop Confirmation for Vision-LLM Extractions:**
   Per *IJDAR (2026)* findings on VLM digit substitutions in dense tables (`4.8` vs `4.3`), any extraction containing Vision-LLM-read numbers renders a compact Telegram review card highlighting abnormal and uncertain cells. Tapping `[Confirm All]` (or editing a specific row) commits the draft atomically to `observations`.

---

### 3. Unstructured Clinical Prose Extraction (Capturing the 42% Non-Tabular Signal)

Per *Mount Sinai, Nature Medicine (2026)*, 42% of key longitudinal values and clinical transitions reside in narrative notes rather than lab grids. The prose extraction schema captures four structured, dated entity classes — **every item must carry an exact character-for-character `quote` present in the source text** (items failing substring verification are mechanically dropped):

- **Diagnoses & Conditions** (`present | absent_negated | resolved | historical`) -> coded via `ICPC-3` and projected to `clinical_timeline_events`.
- **Medication Starts, Dose Titrations & Discontinuations** (drug name as written, dose, schedule, stop reason) -> updates `medication_plans` and the timeline graph.
- **Imaging & Procedure Findings** (ultrasound, MRI, ECG, endoscopy measurements and conclusions linked to `doc:<id>#p<page>`).
- **Clinician Follow-Up Directives** (for example, *"repeat TSH and ferritin in 8 weeks"*) -> surfaced in `Steward 2.0` open follow-up items.

---

### 4. Negation-Aware Free-Text Health Journal Splitting

When a user sends an everyday health message in chat (for example: *"headache since last night, BP 148/94, no fever, stopped ibuprofen"*):

1. `JournalSentenceExtractor` splits the message under a strict closed JSON schema (`additionalProperties: false`), emitting `quote`, `kind` (`measurement | symptom | condition | medication | other`), `assertion` (`present | negated | hypothetical | stopped`), and `subject` (`self | other`).
2. **Deterministic C# Pre-Write Gate:**
   - **Substring Proof:** Any entry whose `quote` is not an exact substring of the user's message is rejected (`not_in_sentence`).
   - **Subject & Speculation Filter:** Entries about another person (`subject = other`, e.g., *"my mom has high BP"* in the user's own topic) or anxieties (`assertion = hypothetical`, *"worried it might be diabetes"*) are never written as active conditions.
   - **Negation Lock:** Entries marked `negated` or matching multilingual negation cues (`no`, `without`, `denies`, `нет`, `без`, `отрицает`, `ne`, `bez`) are **never** stored as active symptoms; they record `assertion_polarity = 'absent_negated'` for accurate differential context.
   - **Compound Splitting:** Blood pressure pairs (`148/94`) split deterministically into systolic and diastolic LOINC series, and `stopped` medications close the active `medication_plans` course.

---

## Part B. Personalized Longitudinal Biomarker Dynamics (`AiMedical.ClinicalEngine.Longitudinal`)

All longitudinal statistics execute in deterministic C# (`decimal` precision, converting to `double` strictly for transcendental square-root/logarithm steps before rounding back to instrument significant figures). LLMs never compute slopes, setpoints, or percentage shifts in prose.

### 1. Acute-Episode Exclusion Gate

To prevent acute infections or post-exertional spikes from skewing a patient's healthy baseline:
- Readings drawn on dates accompanied by an acute inflammatory marker (`CRP > 10 mg/L`, acute fever episode) or flagged inpatient acute illness are excluded from **steady-state Homeostatic Setpoint** estimation while remaining visible in `raw` history and charts.

### 2. Homeostatic Setpoint ($\hat{\mu}_{\text{pers}}$) & Personalized Reference Interval (`prRI`)

Following *Foy et al., Nature (2024)* and *Clinical Chemistry (2025)*:

For a canonical series $S$ (`series_id`) with $n$ steady-state numeric points $x_1, \dots, x_n$, population reference interval $[\text{PopLow}, \text{PopHigh}]$ centered at $\mu_{\text{pop}}$, between-subject variation $\sigma_G = \mu_{\text{pop}} \cdot CV_G$, and EFLM within-subject + analytical variation $\sigma_I = \bar{x} \cdot \sqrt{CV_I^2 + CV_A^2}$:

1. **Empirical-Bayes Shrinkage Setpoint ($\hat{\mu}_{\text{pers}}$):**
   - For $n = 0$: status is `insufficient_history`.
   - For $n \ge 1$, using Winsorized mean $\bar{x}$ and precision weight $w_n = \frac{n / \sigma_I^2}{n / \sigma_I^2 + 1 / \sigma_G^2}$:
     $$\hat{\mu}_{\text{pers}} = w_n \cdot \bar{x} + (1 - w_n) \cdot \mu_{\text{pop}}$$
     With 1–2 points the estimate leans conservatively toward the population prior; at **$n \ge 3..5$ points** it converges onto the patient's individual physiological setpoint.
2. **95% Personalized Reference Interval (`prRI`):**
   $$\text{prRI}_{95\%} = \hat{\mu}_{\text{pers}} \pm 1.96 \cdot \sqrt{\sigma_I^2 \cdot \left(1 + \frac{1}{n}\right)}$$
   *(For $n \ge 5$, patient-specific empirical variance blends in with a floor at analytical imprecision $CV_A$ so three identical rounded readings never collapse the interval width to zero.)*
3. **Physiological Epoch Resets:**
   Pediatric developmental stratum transitions, pregnancy, or initiation of chronic setpoint-altering therapy (e.g., statins for LDL-C, levothyroxine for TSH) close the prior baseline epoch and start a new epoch cleanly.

### 3. Reference Change Value (`RCV`) — Biological Shift vs Analytical Noise

Evaluates whether the delta between consecutive points $x_{\text{prev}}$ and $x_{\text{curr}}$ exceeds combined analytical ($CV_A$) and within-subject biological ($CV_I$) variation:

- **Symmetric Normal Formulation ($CV_{\text{total}} \le 15\%$, 95% confidence):**
  $$\text{RCV}_{95\%} = 1.96 \cdot \sqrt{2} \cdot \sqrt{CV_A^2 + CV_I^2}$$
- **Log-Normal Asymmetric Fokkema–Fraser Formulation ($CV_{\text{total}} > 15\%$, e.g., ferritin, triglycerides, TSH, ALT):**
  $$\sigma_{\ln} = \sqrt{\ln\left(1 + CV_A^2 + CV_I^2\right)}$$
  $$\text{RCV}_{\text{rise}, 95\%} = \left(e^{+1.96 \cdot \sqrt{2} \cdot \sigma_{\ln}} - 1\right) \cdot 100\%, \qquad \text{RCV}_{\text{fall}, 95\%} = \left(e^{-1.96 \cdot \sqrt{2} \cdot \sigma_{\ln}} - 1\right) \cdot 100\%$$

Whenever a consecutive or baseline shift exceeds $\text{RCV}_{95\%}$ or exits `prRI`, the engine emits a deterministic **`personal_drift_high` / `personal_drift_low` alert** — **even when the value remains inside the laboratory's printed population range**.

### 4. Robust Velocity (`Theil-Sen`) & Trajectory Shape Taxonomy

For every series with $n \ge 3$ elected daily points:
- **Non-Parametric `Theil-Sen` Slope:** Median of all pairwise velocities $\frac{x_j - x_i}{t_j - t_i}$ (reported in canonical units per 30 days and `%` per year), immune to single-point outliers.
- **Trajectory Shape Classification:** `stable`, `monotonic_rise`, `monotonic_fall`, `hump_recovery`, `dip_recovery`, or `swing` (repeated reversals).
- **`ranges_differ` Inter-Lab Warning:** Explicitly set to `true` whenever points in the same `series_id` carry distinct lab-printed reference cutoffs after unit normalization, preventing false "abnormal transition" claims caused solely by switching laboratories.

### 5. Upgraded In-Memory Longitudinal PNG Charts

`InMemoryClinicalChartRenderer` renders strictly in RAM (`MemoryStream`, zero disk files):
1. Plots unified cross-lab `series_id` curves in a single canonical unit (noting converted source units in the legend).
2. Overlays light-gray population reference bounds alongside a **translucent green personal `prRI` band and dashed `Setpoint` line**.
3. Highlights `RCV`-exceeding points and draws vertical medication start/stop markers along the bottom timeline track from `clinical_timeline_events`.

