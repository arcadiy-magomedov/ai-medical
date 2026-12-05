# 14 — Primary-Care Specialist Referral Router, Subspecialty Diabetologist & Clinical Nutritionist (`NCP / ADIME`)

- **Document ID:** `SPEC-14`
- **Status:** Implemented v2 Clinical Care-Team Architecture Specification
- **Target Assemblies:** `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Storage`, `AiMedical.Harness`, `AiMedical.Bot.Host`
- **Design Lineage:**
  - *Google DeepMind AMIE Subspecialty* (*arXiv:2410.03741*, *Nature* 2026) — generalist intake vs subspecialty diagnostic/management rubrics and structured clinical handoff dossiers
  - *Hippocratic AI Polaris* (*arXiv:2403.13313*) — constellation of role-separated clinical specialist and pharmacotherapy/nutrition safety verification agents
  - *MDAgents* (*NeurIPS* 2024) — complexity-adaptive primary-care coordination and multi-specialist care-team routing
  - *American Diabetes Association (ADA) Standards of Care in Diabetes — 2026* — diagnostic thresholds, NGSP/IFCC & ADAG `eAG` conversions, `HbA1c` discordance workup, CGM Ambulatory Glucose Profile (`AGP`), diabetes subtype phenotyping (`T1D`/`LADA`, `T2D`, `GCK-MODY`, `HNF1A-MODY`, Type 3c), and cardiorenal organ protection
  - *KDIGO 2024 Clinical Practice Guideline for the Evaluation and Management of Chronic Kidney Disease* — `G1–G5` × `A1–A3` (`uACR`) risk matrix, `0.8 g/kg/day` non-dialysis CKD G3–G5 dietary protein cap, and `< 2,000 mg/day` sodium target
  - *Academy of Nutrition and Dietetics Nutrition Care Process (`NCP`) & `ADIME`* — Assessment, `PES` Nutrition Diagnosis, Medical Nutrition Therapy (`MNT`) Intervention, Monitoring & Evaluation
  - *ESPEN / PROT-AGE*, *AHA*, *ISSN*, *NIH Office of Dietary Supplements (ODS)*, *EFSA Tolerable Upper Intake Levels (`UL`)*, and *NICE CG32* (Nutrition Support & Refeeding Syndrome)

---

## 1. SOTA Clinical & Multi-Agent Research Foundation

Flat "prompt-prefix personas" fail in clinical medicine for three reasons identified across recent clinical agent evaluations (*AMIE Subspecialty*, *Polaris*, *MDAgents*):

1. **Shared Session Context Contamination:** When a primary-care generalist and subspecialists share one conversation session ID or receive the same undifferentiated prompt dump, subspecialty turns inherit generalist anchoring bias while losing domain-specific longitudinal signals (such as erythrocyte-turnover confounders on `HbA1c` or workout-volume double-counting in `TEE`).
2. **Manual Menu Friction vs True Clinical Triage:** Patients rarely know *which* subspecialist to add from a settings menu when a laboratory report shows `HbA1c 7.9%` with microcytic anemia or `eGFR 38 mL/min/1.73m²` with albuminuria. In real clinical workflows, a core primary-care team is present from day one (`General Physician`, `Personal Trainer`, `Clinical Nutritionist`), while organ-system subspecialists (`Diabetologist` when installed, or in-person `Cardiologist` / `Nephrologist` / `Hematologist` when not yet installed locally) are triggered by **structured General Physician referrals** with explicit clinical handoff summaries.
3. **LLM Arithmetic & Guideline Drift in Nutrition and Glycemic Calculations:** Energy expenditure (`Mifflin–St Jeor`, `Cunningham`, pediatric `Schofield`), obesity adjusted body weight protein scaling, KDIGO `0.8 g/kg/day` CKD protein caps vs high-protein athletic requests, `NGSP <-> IFCC` `HbA1c`, `ADAG eAG`, CGM `GMI`, drug–nutrient timing/electrolyte checks, and `NIH ODS / EFSA` micronutrient `UL` bounds must execute in **100% deterministic C# `decimal` code** inside `AiMedical.ClinicalEngine`, minting cryptographic `CalculationProvenanceId` receipts verified by `ClinicalEntailmentGate`.

```mermaid
flowchart TB
    USER(["Patient Message / Uploaded Lab Report"]) --> ROUTER["BotUpdateDispatcher + BotNaturalIntentRouter"]
    ROUTER -- "Onboarding (/start)" --> CORE["Provision 3 Core Forum Topics:<br/>1. General Physician<br/>2. Personal Trainer<br/>3. Clinical Nutritionist"]
    ROUTER -- "Clinical Turn in GP" --> GP["General Physician (Primary-Care Coordinator)<br/>Session: copilot_sessions(patient_id, 'clinical')<br/>Multi-System Coordinator Dossier"]
    GP -- "Structured SpecialistReferralDto<br/>(refer_to_specialist tool / schema)" --> CHECK{"Installed in<br/>SpecialistPersonaRegistry?"}
    CHECK -- "Yes (e.g., Diabetologist,<br/>Nutritionist, PersonalTrainer)" --> AUTO_TOPIC["1. Auto-create/ensure Specialist Forum Topic<br/>2. Persist TopicPatientRouteRecord + Audit<br/>3. Render referral pointer on GP card<br/>4. Post structured handoff in Specialist Topic<br/>5. Execute isolated Specialist assessment turn"]
    CHECK -- "No (e.g., Cardiologist,<br/>Nephrologist, Hematologist)" --> EXT_REF["1. Render localized External Referral Notice<br/>('not yet installed in the app')<br/>2. Include in-person specialist questions<br/>3. Append non-PHI demand audit & log event"]
```

---

## 2. Core Care Team, Isolated Specialist Sessions & GP Referral Router

### 2.1 Always-Present Core Care Team on Onboarding
- `SpecialistPersonaRegistry.DefaultSelfPersonas` marks three personas with `ProvisionOnOnboarding: true`:
  1. **`GeneralPhysician`** (`TopicPurpose.Clinical`, Blue `0x6FB9F0`)
  2. **`PersonalTrainer`** (`TopicPurpose.PersonalTrainer`, Green `0x8EEE98`)
  3. **`Nutritionist`** (`TopicPurpose.Nutritionist`, Amber `0xFFD67E`) — localized via `BotLocalizedTextCatalog.FormatNutritionistTopicTitle(displayName, locale)` (`"Nutritionist — {name}"` / `"Нутрициолог — {name}"` / `"Nutriční specialista — {name}"`).
- Subspecialists on demand — starting with **`Diabetologist`** (`TopicPurpose.Diabetologist`, Lavender `0xCB86DB`) — carry `ProvisionOnOnboarding: false` and are **never** exposed behind manual `"available to add"` menu buttons. Instead, they are provisioned **automatically** when `GeneralPhysician` emits a referral or when the user requests the specialist in natural language.

### 2.2 Per-Specialist `copilot_sessions` Isolation & Curated Clinical Dossiers
- **Database Schema (`MedicalVaultSchemaMigrator` Migration V4):**
  - Upgrades `medical.db.copilot_sessions` so `session_purpose` enforces `CHECK (session_purpose IN ('clinical', 'personal_trainer', 'nutritionist', 'diabetologist'))` with `UNIQUE (patient_id, session_purpose)`.
  - `IPatientClinicalScope` and `SqlitePatientClinicalScope` expose purpose-keyed `GetActiveCopilotSessionAsync(TopicPurpose, CancellationToken)` and `UpsertCopilotSessionAsync(TopicPurpose, ...)`, ensuring `GeneralPhysician` (`clinical-*`), `Nutritionist` (`nutritionist-*`), `Diabetologist` (`diabetologist-*`), and `PersonalTrainer` (`trainer:*`) never share a session binding.
- **Specialty-Curated Clinical Dossiers (`SpecialtyClinicalDossierBuilder`):**
  - During `ClinicalHarnessOrchestrator` turn hydration, each persona receives a deterministic, PII-scrubbed specialty dossier curated from `medical.db` and `AiMedical.ClinicalEngine`:
    - **`GeneralPhysician`:** Multi-system primary-care coordinator summary with organ-system abnormal flags, medication washouts, longitudinal trajectories, and explicit subspecialty referral screening cues.
    - **`Diabetologist`:** Glycemic & cardiorenal dossier (`FPG`, `HbA1c` NGSP `%` & IFCC `mmol/mol`, `ADAG eAG` vs measured glucose discordance check, `HOMA-IR`, erythrocyte-turnover confounders [`Ferritin`, `Hemoglobin`, `MCV`], `KDIGO G×A` matrix, lipid panel, blood pressure, and antihyperglycemic/cardiorenal regimens).
    - **`Nutritionist`:** `NCP / ADIME` nutrition dossier (`Mifflin–St Jeor` / `Cunningham` / pediatric `Schofield` baseline energy, weight-loss trajectory & `NICE CG32` refeeding/malnutrition red flags, `KDIGO` vs `ISSN` vs `GLP-1 RA` vs `PROT-AGE` protein envelope, `Ferritin + CRP` acute-phase check, drug–nutrient interaction scan, food allergies/GI symptoms, and read-only Personal Trainer workload summary).

### 2.3 Structured Referral Contract (`SpecialistReferralDto` & `refer_to_specialist`)
- `SpecialistReferralDto` (`AiMedical.Domain.Clinical`):
  - `RequestedSpecialtyCode` (normalized lowercase snake_case, e.g., `"diabetologist"`, `"nutritionist"`, `"personal_trainer"`, `"cardiologist"`, `"nephrologist"`, `"gastroenterologist"`, `"dermatologist"`, `"hematologist"`, `"endocrinologist"`)
  - `ReferralReasonLocalized` (100% locale-mirrored clinical rationale)
  - `ClinicalHandoffSummary` (PII-scrubbed structured clinical synthesis for the receiving specialist)
  - `CitedProvenanceOrObservationIds` (verified in-turn `ObservationId`s, `CalculationProvenanceId`s, or `doc-<uuid>` IDs enforced by `ClinicalEntailmentGate`)
- Exposed on `GroundedClinicalAdviceDto.SpecialistReferrals` and via the `refer_to_specialist` closure-pinned tool restricted to `GeneralPhysician`.
- **Installed vs Uninstalled Routing in `BotUpdateDispatcher`:**
  1. **Installed Persona (`Diabetologist`, `Nutritionist`, `PersonalTrainer`):** Ensures/creates the dedicated Forum Topic for the patient, persists `TopicPatientRouteRecord`, appends a localized referral pointer to GP's card, posts the structured handoff card in the specialist's Forum Topic, records `SecurityAuditEventType.SpecialistReferralRouted`, and immediately executes the specialist's isolated initial assessment turn in that Forum Topic.
  2. **Uninstalled Specialty (`cardiologist`, `nephrologist`, `hematologist`, etc.):** Renders an explicit localized referral notice on GP's card stating that the findings warrant evaluation by `<Specialty>`, explicitly noting that a dedicated `<Specialty>` specialist agent is **not yet installed in the app**, providing concrete questions to bring to an in-person `<Specialty>`, and recording a strictly non-PHI `SecurityAuditEventType.UninstalledSpecialistReferralRequested` audit row (`{"requested_specialty":"<code>"}`) plus structured log event.

---

## 3. Subspecialty `Diabetologist` Architecture (`ADA 2026` + `KDIGO 2024`)

### 3.1 Deterministic `GlycemicAssessmentCalculator` (`AiMedical.ClinicalEngine.Calculators`)

| Function | Exact Deterministic Equations & Thresholds (`decimal`) | Clinical Safety & Phenotyping Guards |
| :--- | :--- | :--- |
| **`EvaluateGlycemicStatus`** | - **NGSP–IFCC Master Equation:** `NGSP_% = 0.09148 * IFCC_mmol_mol + 2.152`<br/>- **ADAG `eAG`:** `eAG_mg_dL = 28.7 * HbA1c_% - 46.7` (`eAG_mmol_L = eAG_mg_dL / 18.01559`)<br/>- **ADA 2026 Strata:**<br/>  - Normal: `FPG < 100 mg/dL (5.6 mmol/L)`, `HbA1c < 5.7% (39 mmol/mol)`, `2h OGTT < 140 mg/dL (7.8 mmol/L)`<br/>  - Prediabetes: `FPG 100–125 mg/dL`, `HbA1c 5.7–6.4% (39–47 mmol/mol)`, `2h OGTT 140–199 mg/dL`<br/>  - Diabetes: `FPG >= 126 mg/dL (7.0 mmol/L)`, `HbA1c >= 6.5% (48 mmol/mol)`, `2h OGTT >= 200 mg/dL (11.1 mmol/L)`<br/>- **HOMA-IR:** delegates to `ClinicalCalculators.ComputeHomaIr` | - **`HbA1c` Discordance Detector:** Flags suspected `HbA1c`–glucose mismatch when `|eAG - meanGlucose| >= 27 mg/dL (1.5 mmol/L)` or when `HbA1c` and `FPG` fall in opposing strata alongside iron deficiency/low ferritin, `MCV < 80` or `> 100 fL`, hemolysis/hemoglobinopathy, or `eGFR < 60` (recommending fructosamine, glycated albumin, or CGM).<br/>- **`GCK-MODY` Cue:** Mild stable fasting hyperglycemia (`100–144 mg/dL` / `5.5–8.0 mmol/L`), `HbA1c 5.6–7.6%`, and small `2h OGTT` increment `< 54 mg/dL (3.0 mmol/L)`.<br/>- **Hypoglycemia (`< 70` / `< 54 mg/dL`) & Severe Hyperglycemia (`>= 250 mg/dL` DKA/HHS screen)** flags. |
| **`EvaluateCgmAmbulatoryProfile`** | - **`GMI %`:** `3.31 + 0.02392 * meanGlucoseMgDl`<br/>- **Consensus AGP Targets:** `TIR 70–180 > 70%`, `TBR < 70 < 4%` (inclusive of `TBR < 54 < 1%`), `TAR > 180 < 25%`, `TAR > 250 < 5%`, `CV <= 36%` | - Enforces `TBR < 54 <= TBR < 70` invariant.<br/>- Emits `HYPOGLYCEMIA_PRIORITY_REDUCE_TBR_FIRST` whenever `TBR < 70 >= 4%` or `TBR < 54 >= 1%`. |
| **`StageKdigoCardiorenalRisk`** | - **GFR Categories:** `G1 (>=90)`, `G2 (60–89)`, `G3a (45–59)`, `G3b (30–44)`, `G4 (15–29)`, `G5 (<15)`<br/>- **Albuminuria (`uACR`):** `A1 (<30 mg/g | <3 mg/mmol)`, `A2 (30–300 mg/g | 3–30 mg/mmol)`, `A3 (>300 mg/g | >30 mg/mmol)`<br/>- **6×3 Risk Matrix:** `Low`, `ModeratelyIncreased`, `High`, `VeryHigh` | - Emits clinician discussion prompts for `SGLT2i` (`eGFR >= 20`), `GLP-1 RA`, `ACEi/ARB`, and non-steroidal `MRA`, plus `Nephrologist` co-management flag at `G4–G5` or `A3`. |

### 3.2 Diabetologist Subspecialty Pathway & Safety Locks
- **Subtype Phenotyping:** Contrasts autoimmune `T1D` / adult-onset `LADA` (`GAD65` first-line followed by `IA-2` / `ZnT8` autoantibodies; paired `C-peptide` with concurrent plasma glucose confirmed `>= 70–80 mg/dL`), insulin-resistant `T2D`, monogenic `GCK-MODY` vs `HNF1A-MODY`, and pancreatogenic (`Type 3c` exocrine/pancreatitis history).
- **Hard Insulin & Prescription Lock:** `Diabetologist` instructions and `ClinicalEntailmentGate` strictly forbid advising a patient to stop basal/bolus insulin or autonomously altering prescription medication doses.

---

## 4. Clinical `Nutritionist` Replicating Real RDN (`NCP / ADIME`) Practice

### 4.1 Deterministic `NutritionCalculators` (`AiMedical.ClinicalEngine.Nutrition`)

1. **Resting & Total Energy Expenditure (`ComputeEnergyRequirements`):**
   - **Adults (`>= 18y`):**
     - **Mifflin–St Jeor (1990):** `10 * weightKg + 6.25 * heightCm - 5 * ageYears + 5` (male) / `- 161` (female); intersex reports full female–male range.
     - **Cunningham (1980):** `500 + 22 * leanBodyMassKg` selected when fat-free mass (`FFM`) is provided.
     - **PAL Multiplier (`1.2` sedentary .. `1.9` very active) & Anti-Double-Counting Invariant:** When `PalIncludesStructuredTraining == true`, logged Personal Trainer workout expenditure is **never** added a second time on top of `REE * PAL`.
   - **Pediatrics (`< 18y`):**
     - Age/sex **Schofield (1985)** weight–height resting energy equations (`< 3y`, `3–9y`, `10–17y`).
     - **Hard Safety Block:** Autonomous caloric-deficit targets are **blocked** for all `< 18y` patients (`PEDIATRIC_AUTONOMOUS_CALORIC_DEFICIT_FORBIDDEN`), restricting guidance to WHO/CDC growth-chart Z-score maintenance and pediatrician/RDN supervision.

2. **Condition-Stratified Macronutrient, Fiber, Lipid & Sodium Calculator (`ComputeMacronutrientEnvelope`):**
   - **Obesity Adjusted Body Weight (`ABW`):** When adult `BMI >= 30 kg/m²`, high-protein athletic/GLP-1 dosing uses `ABW = IBW_BMI25 + 0.25 * (ActualWeightKg - IBW_BMI25)` (`IBW_BMI25 = 25 * heightM²`) to prevent excessive gram prescriptions.
   - **Stratified Protein Envelope (`g/kg/day`):**
     - **Non-dialysis CKD G3–G5 (`eGFR < 60`):** **KDIGO `0.8 g/kg/day` cap**. If combined with active resistance training, `GLP-1 RA` therapy, or an explicit high-protein request, sets `ConflictRequiresClinicianReview = true` (`CKD_G3_G5_PROTEIN_RESTRICTION_VS_HIGH_PROTEIN_CONFLICT`) rather than guessing.
     - **Active Resistance Training (`eGFR >= 60`):** **ISSN `1.4–2.0 g/kg/day`**.
     - **GLP-1 RA Therapy (`semaglutide`/`tirzepatide`/`liraglutide`, `eGFR >= 60`):** **`1.2–1.6 g/kg/day`** lean-mass preservation + small-meal/hydration GI tolerance notes.
     - **Older Adults (`>= 65y`, `eGFR >= 60`):** **ESPEN / PROT-AGE `1.0–1.2 g/kg/day`**.
     - **General Healthy Adult:** **`0.8–1.2 g/kg/day`**.
   - **Fiber:** **`14 g / 1,000 kcal`** (with gradual titration warning when active GI symptoms / IBS are present).
   - **Cardiometabolic Lipids & Sodium:** **AHA `< 6%` kcal saturated fat** when `LDL-C` / `ApoB` / `Non-HDL-C` is elevated; **KDIGO `< 2,000 mg/day` sodium** in hypertension or CKD.

3. **Micronutrient `UL` & Lab-Nutrition Co-Interpreter (`EvaluateMicronutrientAndSupplementSafety`):**
   - Evaluates age-stratified **NIH ODS** and **EFSA** Tolerable Upper Intake Levels across `Vitamin A` (preformed retinol), `Vitamin D`, `Vitamin B6` (explicitly contrasting **EFSA 2023 `12 mg/day`** vs **US NIH ODS `100 mg/day`** adult `UL` for sensory neuropathy prevention), `Iron`, `Zinc` (copper-depletion warning `> 25–40 mg/day`), `Selenium`, and `Calcium`.
   - **Ferritin + CRP Rule:** Flags acute-phase masking (`FERRITIN_MASKED_BY_ACUTE_PHASE_CRP`) when `CRP > 5 mg/L` with `Ferritin < 100 ug/L` so iron deficiency is not missed.
   - **Celiac Pre-Test Gluten Lock:** Blocks initiating a gluten-free diet before `tTG-IgA + total serum IgA` testing completes (`CELIAC_PRETEST_GLUTEN_LOCK`).
   - **Low-FODMAP Reintroduction Rule:** Enforces time-limited (`2–6 weeks`) restriction followed by structured subgroup reintroduction (`LOW_FODMAP_TIME_LIMITED_REINTRODUCTION_REQUIRED`).

4. **Deterministic Drug–Nutrient Interaction Evaluator (`EvaluateDrugNutrientInteractions`):**
   - Evaluates active `MedicationRegimenRecord` and `MedicationPlanRecord` entries against:
     - `Warfarin` -> consistent daily Vitamin K intake (no sudden elimination or bingeing of leafy greens).
     - `Levothyroxine` -> empty stomach `30–60 min` before food/coffee and `>= 4h` separation from `Calcium` / `Iron` / `Magnesium`.
     - `Simvastatin` / `Atorvastatin` / `Lovastatin` -> avoid grapefruit and pomelo (`CYP3A4` inhibition).
     - `ACEi` / `ARB` / `Spironolactone` / `Eplerenone` -> avoid `KCl` potassium salt substitutes, cross-checked against latest serum `K+` and `eGFR`.
     - `Metformin` -> periodic `Vitamin B12` monitoring.
     - `Alendronate` / `Risedronate` -> plain water only, remain upright and fast `>= 30 min` before food or supplements.
     - `MAOIs` -> strict high-tyramine aged/fermented food block.

5. **Malnutrition, Refeeding & Eating-Disorder Safety Gate (`EvaluateNutritionRedFlags`):**
   - Blocks autonomous caloric deficits when `BMI < 18.5 kg/m²`, unintentional weight loss `> 5%` in `30d` or `> 10%` in `180d`, pediatric `< 18y` mode, pregnancy/lactation, **NICE CG32** refeeding risk (low `PO4` / `K+` / `Mg2+`, `BMI < 16`, or minimal intake `> 5d`), or eating-disorder cues (`SCOFF` / purging / severe restriction).

### 4.2 `NCP / ADIME` Workflow & Closure-Pinned Tools (`AiMedical.Harness`)
- `ClinicalScopedToolFactory` exposes four dedicated tools to `Nutritionist` (`compute_nutrition_energy_and_macros`, `evaluate_drug_nutrient_interactions`, `evaluate_micronutrient_ul_safety`, `get_training_load_summary_for_nutrition`).
- `SpecialistPersonaPromptCatalog` and `ClinicalHarnessOrchestrator` structure `Nutritionist` turns around the four **ADIME** pillars (`Assessment` -> `PES Nutrition Diagnosis` -> `Evidence-Based MNT Intervention` -> `Monitoring & Lab Recheck Schedule`), with every quantitative statement verified against `ClinicalTurnLedger` provenance IDs by `ClinicalEntailmentGate`.
