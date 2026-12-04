# 10 — Multimodal Document & Prose Ingestion and Personalized Longitudinal Biomarker Dynamics

- **Document ID:** `SPEC-10`
- **Status:** Target v2 Architecture Specification
- **Target Assemblies:** `AiMedical.ClinicalEngine`, `AiMedical.Storage`, `AiMedical.Harness`, `AiMedical.Bot.Host`
- **Design Lineage:** `thetahealth/mirobody` (`documents/extract.py`, `table_indicators.py`, `sentence.py`), *Foy et al., Nature (2024)*, *Clinical Chemistry (2025)*, *Mount Sinai, Nature Medicine (2026)*, *IJDAR / Springer (2026)*

---

## Part A. Hybrid Multimodal Document, Prose & Journal Ingestion

### 1. Per-Page Scan Classifier & Pre-Egress Pixel Privacy Firewall (`H1`, `M4`)

Hospital PDFs frequently embed a rasterized scan of a laboratory table underneath a born-digital letterhead, footer, or `CONFIDENTIAL — COPY 2` text watermark. Furthermore, smartphone photos and raster scans contain **unredacted visual identifiers** (patient legal name, DOB, address, national ID, barcodes, EXIF GPS/device tags) embedded directly in pixels, which text-only scrubbers (`LlmPromptPiiScrubber`) cannot remove prior to cloud Vision-LLM transmission.

`ai-medical` v2 enforces both an upgraded **multi-band scan classifier (`M4`)** and a **fail-closed Pre-Egress Pixel Privacy Gate (`H1`)**:

1. **Minimum Text Layer Threshold (`MinPageTextChars = 40`):** Pages with fewer than 40 characters in their embedded text layer always route to the scan/vision path.
2. **Dominant Raster Coverage (`ScanImageAreaFraction >= 0.50`):** Any page whose embedded raster images cover at least 50% of the page area becomes a scan candidate, **even when headers and footers exceed 40 characters**.
3. **Multi-Band Numeric Table Proof (`M4`):** A raster-dominated page stays on the born-digital text path **only** when overlaid text geometrically inside the image bounding box spans **at least 3 distinct vertical bands (rows) AND contains at least 3 numeric measurement-like tokens** (or `TableRuleExtractor` extracts `>= 1` valid reading row). Single-line digit watermarks (`COPY 2`) never satisfy this check; ambiguous hybrid pages run both text-layer extraction and vision verification.
4. **Fail-Closed Pre-Egress Image Privacy Policy (`H1`, ADR-008):**
   - **Mandatory Local Identity Pre-Check:** Any born-digital header/margin text is evaluated locally by `PdfPatientIdentityEvaluator` **before** any external call; if a hard DOB or household mismatch is already visible, the file is quarantined immediately with **zero external egress**.
   - **Mandatory Metadata & Filename Stripping:** Raw filenames, PDF metadata dictionaries, and image EXIF/XMP/IPTC segments are stripped in RAM; pages re-encode into clean pixel-only PNG buffers.
   - **Vision Egress Trust Modes (`AllowExternalVisionIngestion = false` by default):**
     - **Loopback / Local Vision Mode (`loopback`):** Unrestricted zero-egress processing via a loopback `openai_compatible` VLM (`Ollama` / `llama.cpp` / `vLLM`).
     - **Redacted + Consent-Gated ZDR Cloud Mode (`zdr_cloud_with_consent`):** Allowed only when operator enables a contractual Zero-Data-Retention endpoint **and** the user explicitly approves a per-upload `[Analyze Scan via Configured ZDR Vision Model]` prompt (or enables persistent vault scan consent), after deterministic header/barcode margin masking where layout permits. Every extracted string returned by the VLM is scrubbed through `LlmPromptPiiScrubber` **before** writing `extractions.raw_draft_json`.
     - **Disabled (`false`):** Raster scans/photos are stored encrypted in `blobs/*.enc` and prompt the user to upload a digital PDF or enable local/ZDR vision mode — **never leaking identifiable pixels silently**.

```mermaid
flowchart TD
    IN(["Incoming message: PDF, photo (JPEG/PNG/WebP/HEIC/TIFF), or table"]) --> DEDUP["Verify size (&lt;= 20 MiB), magic bytes &amp; SHA-256 dedup;<br/>strip EXIF/metadata &amp; seal immutable versioned .enc blob"]
    DEDUP --> LOCAL_ID{"Local PDF header/margin identity check:<br/>hard DOB or household conflict?"}
    LOCAL_ID -- Yes --> QUAR_EARLY["Quarantine immediately BEFORE any external AI call!<br/>Prompt Route to Family / Discard"]

    LOCAL_ID -- No --> SPLIT["Split into page descriptors in RAM (UglyToad.PdfPig)"]
    SPLIT --> PAGE_KIND{"Per-page classifier:<br/>raster area &gt;= 50% vs &gt;= 3 numeric rows overlaid"}

    PAGE_KIND -- "Trusted Born-Digital Layer" --> DET_TABLE["Step A1. Deterministic TableRuleExtractor (zero LLM):<br/>maps columns by multilingual header semantics (EN / RU / CS),<br/>splits dual-column panels &amp; 120/80 BP pairs"]
    DET_TABLE --> REM_CHK{"Unparsed narrative text remains?"}
    REM_CHK -- Yes --> PROSE_LLM["Step A2. Scrubbed text -> closed-schema LLM prose extractor<br/>(in-prose readings + diagnoses + meds + follow-ups)"]
    REM_CHK -- No --> MERGE_DRAFT

    PAGE_KIND -- "Smartphone Photo or Raster Scan" --> EGRESS_GATE{"Pre-Egress Vision Policy:<br/>Loopback VLM OR ZDR consent granted?"}
    EGRESS_GATE -- No --> ASK_CONSENT["Hold encrypted blob; prompt user for<br/>explicit ZDR Vision consent or digital PDF"]
    EGRESS_GATE -- Yes --> RENDER["Render clean pixel-only PNG in RAM (PDFium 150 DPI, &lt;= 2200 px)"]
    RENDER --> VLM_PAGE["Step B. Page-scoped Vision-LLM extraction:<br/>copies printed rows &amp; prose facts verbatim (zero code guessing);<br/>scrub returned JSON via LlmPromptPiiScrubber"]

    PROSE_LLM --> MERGE_DRAFT
    VLM_PAGE --> MERGE_DRAFT["Post-extraction Patient Identity Guard<br/>+ C# StandardizationEngine (Spec 09) on every item"]

    MERGE_DRAFT --> SOURCE_CHK{"Contains Vision-LLM rows<br/>or unresolved needs_input codes?"}
    SOURCE_CHK -- "Pure digital tables &amp; verified identity" --> AUTO_SAVE["Atomic commit to medical.db<br/>+ Rich summary card + enqueue Steward 2.0 rebuild"]
    SOURCE_CHK -- "Vision-LLM digits or ambiguous rows" --> HITL_STAGE["Stage scrubbed draft as awaiting_user_confirmation"]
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

All longitudinal statistics execute in deterministic C# using `AiMedical.ClinicalEngine`'s existing `decimal` transcendental helpers (`DecimalMath`), excluding censored measurements (`comparator <> ''`) from parametric calculations. LLMs never compute slopes, setpoints, or percentage shifts in prose.

### 1. Stationarity Eligibility, Assay Comparability & Acute-Episode Gates (`H19`, `H21`)

Before pooling historical points into a personal baseline, three clinical validity gates run in sequence:

1. **Analyte & Developmental Stationarity Gate (`H21`):**
   - Stationary homeostatic `Setpoint` / `prRI` estimation applies **only** to adult (`Age >= 18y`) analytes marked `homeostatic_eligible = true` in `open_biological_variation.tsv` (e.g., adult CBC indices validated by *Foy et al., Nature 2024*, electrolytes, steady-state metabolic/renal markers).
   - **Pediatric (`Age < 18y`) Exclusion:** Growth-driven markers (height, weight, serum creatinine, alkaline phosphatase, IGF-1, pediatric age-shifting CBC strata) **never** use stationary adult setpoints; they evaluate strictly against age/sex developmental Z-score trajectories (WHO/CDC/CALIPER).
   - **Post-Treatment Stabilization Holdout (`H21`):** Initiating or titrating a biomarker-modifying regimen (e.g., statins -> LDL-C, levothyroxine -> TSH, iron supplementation -> ferritin, antihyperglycemics -> HbA1c) opens an analyte-specific **stabilization window** (4–12 weeks) tagged `expected_therapeutic_transition`. Directional changes inside that window are reported as treatment response rather than pathological personal drift; a new stationary baseline epoch opens only after stabilization completes.
2. **Assay Method Comparability Partitioning (`H19`):**
   - While discovery and charts group readings under `series_id`, statistical `Setpoint`, `prRI`, and `RCV` pool points **only within matching `(series_id, method_equivalence_key, physiological_epoch_id)`** — and for non-standardized immunoassays (TSH, ferritin, insulin, troponin, tumor markers) also require concordant normalized reference intervals (`ranges_differ == false`). Cross-method transitions emit `unverified_cross_assay_shift` rather than false `RCV` drift alarms.
3. **Acute-Episode Exclusion:**
   - Readings drawn on dates accompanied by acute inflammation (`CRP > 10 mg/L`, acute febrile episode) or inpatient acute illness are excluded from steady-state baseline estimation while remaining visible in `raw` history and charts.

### 2. Estimator-Consistent Empirical-Bayes Setpoint ($m_n$) & Scale-Appropriate `prRI` (`H20`)

Following *Foy et al., Nature (2024)*, *Clinical Chemistry (2025)*, and hierarchical transformed-scale Empirical-Bayes modeling:

For an eligible stationary comparability group with $n$ uncensored steady-state points:
- **Scale Selection (`H20-B`):** Analytes with `distribution = normal` (e.g., hemoglobin, sodium, calcium) are modeled on the natural scale $y_k = x_k$. Strictly positive skewed analytes (`distribution = lognormal`, e.g., ALT, AST, GGT, ferritin, triglycerides, TSH) are modeled on the natural-log scale $y_k = \ln(x_k)$, with log-scale variance components $\sigma_{\ln,I}^2 = \ln(1 + CV_I^2)$, $\sigma_{\ln,A}^2 = \ln(1 + CV_A^2)$, and $\tau_{\ln}^2 = \ln(1 + CV_G^2)$, then exponentiated back at the interval endpoints so lower bounds are **guaranteed strictly positive**.
- **Exact Variance Accounting (`H20-A`):** Let total single-measurement within-person variance on the working scale be $s^2 = \sigma_I^2 + \sigma_A^2$ (counting analytical variance **once**), and between-person prior variance around population center $\mu_0$ be $\tau^2$:
  1. **Posterior Setpoint Mean ($m_n$) & Posterior Setpoint Variance ($v_n$):**
     $$v_n = \left(\frac{n}{s^2} + \frac{1}{\tau^2}\right)^{-1}, \qquad w_n = \frac{n / s^2}{n / s^2 + 1 / \tau^2}, \qquad m_n = w_n \cdot \bar{y} + (1 - w_n) \cdot \mu_0$$
  2. **Estimator-Consistent 95% Predictive Personalized Reference Interval (`prRI`):**
     $$\text{prRI}_{\text{working}, 95\%} = m_n \pm 1.96 \cdot \sqrt{s^2 + v_n}$$
     *(At $n = 0$, $v_0 = \tau^2$ recovers the population reference distribution $\mu_0 \pm 1.96\sqrt{s^2 + \tau^2}$; as $n \to \infty$, $v_n \to 0$ converges cleanly to $\mu_i \pm 1.96 s$. On the lognormal path, $\text{prRI}_{95\%} = \left[\exp\left(m_n - 1.96\sqrt{s^2 + v_n}\right),\; \exp\left(m_n + 1.96\sqrt{s^2 + v_n}\right)\right]$.)*

### 3. Qualified Reference Change Value (`RCV`) & Panel Multiplicity Control (`H18`, `M6`)

Because consumer lab reports rarely print laboratory-specific analytical imprecision $CV_A$, `open_biological_variation.tsv` stores a documented method-class imprecision range $[CV_{A,\min}, CV_{A,\max}]$ (and abstains with `analytical_precision_unknown` when absent; **never** substituting $CV_A = 0$):

- **Symmetric Normal Formulation ($CV_{\text{total}} \le 15\%$):**
  $$\text{RCV}_{Z}(CV_A) = Z \cdot \sqrt{2} \cdot \sqrt{CV_A^2 + CV_I^2}$$
- **Log-Normal Asymmetric Fokkema–Fraser Formulation ($CV_{\text{total}} > 15\%$):**
  $$\sigma_{\ln}(CV_A) = \sqrt{\ln\left(1 + CV_A^2 + CV_I^2\right)}, \qquad \text{RCV}_{\text{rise}, Z} = e^{+Z\sqrt{2}\sigma_{\ln}} - 1, \qquad \text{RCV}_{\text{fall}, Z} = e^{-Z\sqrt{2}\sigma_{\ln}} - 1$$
- **Three-State Assay-Sensitivity Classification (`H18`):**
  - `exceeds_conservative_rcv` — delta exceeds RCV even at upper bound $CV_{A,\max}$;
  - `borderline_assay_dependent` — delta exceeds RCV at $CV_{A,\min}$ but not $CV_{A,\max}$ (reported with explicit assay-imprecision qualification);
  - `within_expected_variation` — inside expected biological + analytical noise.
- **Multi-Marker Panel Multiplicity Calibration (`M6`):** Across a 20-analyte routine panel, unadjusted $95\%$ ($Z = 1.96$) thresholds yield $1 - 0.95^{20} \approx 64.2\%$ chance of at least one false excursion. Therefore, **unsolicited multi-panel screening drift flags require either $99\%$ ($Z = 2.58$) conservative RCV exceedance OR two-point directional confirmation**, whereas $95\%$ ($Z = 1.96$) sensitivity is reserved for targeted single-marker clinical follow-up.

### 4. Finite-Sample `Theil-Sen` Velocity & Trajectory Shape Taxonomy (`M5`)

`Theil-Sen` has an asymptotic breakdown point of $1 - 1/\sqrt{2} \approx 29.3\%$, meaning at $n = 3$ a single corrupted endpoint **can** distort the median pairwise slope:
- Numeric `Theil-Sen` velocity (median of pairwise slopes $\frac{x_j - x_i}{t_j - t_i}$ in canonical units per 30 days, plus `% / year` normalized by positive baseline $m_n$) requires **$n \ge 4$ uncensored elected daily points spanning $\ge 30$ days**, and always reports the interquartile `[p25, p75]` pairwise slope spread and influence flag when removing one endpoint reverses sign or halves magnitude.
- **Trajectory Shape Classification:** `insufficient_points`, `stable`, `monotonic_rise`, `monotonic_fall`, `hump_recovery`, `dip_recovery`, or `swing`.
- **`ranges_differ` Inter-Lab Warning:** Explicitly set to `true` whenever points in the same `series_id` carry distinct lab-printed reference cutoffs after unit normalization.

### 5. Upgraded In-Memory Longitudinal PNG Charts

`InMemoryClinicalChartRenderer` renders strictly in RAM (`MemoryStream`, zero disk files):
1. Plots unified cross-lab `series_id` curves in a single canonical unit (noting converted source units in the legend).
2. Overlays light-gray population reference bounds alongside a **translucent green personal `prRI` band and dashed `Setpoint` line**.
3. Highlights `RCV`-exceeding points and draws vertical medication start/stop markers along the bottom timeline track from `clinical_timeline_events`.

