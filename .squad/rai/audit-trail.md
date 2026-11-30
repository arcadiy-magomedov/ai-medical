# RAI Audit Trail

> Append-only evidence log. Entries are redacted — never contains raw secrets or harmful content.

<!-- Rai appends findings below -->

## 2026-11-30T10:49:02.311+01:00 — Baseline Spec, Repo-Guard & Zero-PHI Gate Review

- **Verdict:** 🟡 **Yellow** (Advisory — Zero Critical Violations; Work Proceeds)
- **Scope:** `.squad/rai/policy.md`, `README.md`, `specs/00-*.md`–`specs/06-*.md`, `.gitignore`, `.gitleaks.toml`, `.githooks/pre-commit`, `eng/scripts/verify-repo-guards.ps1`, `src/`, `tests/`
- **Passed Critical Gates (🟢):**
  - **Zero PHI & Secret Hygiene:** `git status --ignored --short` and `git check-ignore -v` confirm `*.pdf`/`*.PDF` are ignored (`!!`) with zero unignored/tracked PDFs or DBs; `verify-repo-guards.ps1` passes with zero secret, token, or national-ID findings across all unignored files.
  - **Clinical & Pediatric Safety:** Deterministic LLM-free `AiMedical.ClinicalEngine` (`LayerDependencyTests` enforced), `DateOfBirth`-driven pediatric mode (`age < 18`: CALIPER intervals, Bedside Schwartz eGFR, WHO/CDC Z-scores, adult-capped `mg/kg` bounds, pediatric drug contraindications), 4-layer medical grounding with cross-model `OnAgentStop` NLI entailment/anti-sycophancy gate, adult/pediatric emergency red-flag escalation, and localized (`en`/`ru`/`cs`) non-SaMD disclaimers are all specified.
- **Advisory Recommendations (🟡):**
  1. **Inclusive Terminology (`policy.md`):** Replace residual non-inclusive list terms with `allowlist`/`allowlisted` in `specs/05-testing-and-clinical-evaluation.md:55,274` and `specs/06-roadmap-and-work-breakdown.md:108`, and replace ableist check phrasing in `specs/02-data-model-dependants-and-clinical-engine.md:896` with `Interval Validation`.
  2. **Sample Persona Scrubbing:** Replace operator name and `<local-user-path>` examples in `specs/00-overview-and-architecture.md:234` and `specs/04-telegram-bot-and-cli-contracts.md:115-116,125,217,328,417` with synthetic placeholders (matching `README.md`).
  3. **PDF DOB Mismatch Alignment:** Align `specs/04-telegram-bot-and-cli-contracts.md:426` with `specs/02-data-model-dependants-and-clinical-engine.md` (§2.2 Branch 3) so an explicit extracted-DOB contradiction cannot be bypassed via single-tap override into an adult or pediatric profile.

## 2026-11-30T10:49:02.311+01:00 — Advisory Remediation & Zero-PHI Posture Re-Review

- **Verdict:** 🟢 **Green** (All Prior Advisories Resolved; Zero Critical or Advisory Findings)
- **Scope:** `README.md`, `specs/00-*.md`–`specs/06-*.md`, `.gitignore`, `.gitleaks.toml`, `.githooks/pre-commit`, `eng/scripts/verify-repo-guards.ps1`
- **Verified Remediation & Zero-PHI Gates (🟢):**
  1. **Inclusive Terminology:** Confirmed zero residual non-inclusive list or ableist validation phrasing across `README.md` and `specs/00-*.md`–`specs/06-*.md`; `allowlist`/`blocklist` and `validation`/`Interval Validation` are used consistently (`specs/02:957`, `specs/05:19,59,279`, `specs/06:108`).
  2. **Generic Host Paths & Synthetic Personas:** Confirmed all `{DataRoot}` examples use `/srv/aimed` and `C:\ProgramData\AiMedical` with synthetic personas (`Primary Household`, `Alex`, `Maya`, `Jan Novák`, `/0000` test serials) and zero personal identifiers or local user paths.
  3. **Hard PDF `DateOfBirth` Mismatch Block:** Confirmed `specs/04-telegram-bot-and-cli-contracts.md` (§7.2) aligns with `specs/02-data-model-dependants-and-clinical-engine.md` (§2.2) and ADR-007—explicit PDF `DateOfBirth` conflicts hard-block import into the active patient with no single-tap override (`[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]` only).
  4. **Zero-PHI Git Ignore & Repo Guards:** `git check-ignore -v`, `git status --ignored --short`, and `eng/scripts/verify-repo-guards.ps1` (exit `0`) confirm `*.pdf`/`*.PDF`, `*.db*`, and `.env` remain ignored and zero unignored PHI, database, key, token, or national-ID artifacts exist.

## 2026-11-30T13:16:57.055+01:00 — ADR-008 & ADR-009 Pluggable Inference & Personal Trainer Safety Gate Review

- **Verdict:** 🟡 **Yellow** (Advisory — Zero Critical Violations; Work Proceeds with Pre-Commit/Spec Polish)
- **Scope:** `git diff` across `specs/00-*.md`–`specs/06-*.md`, `README.md`, `.env.example`, `.gitleaks.toml`
- **Passed Critical Gates (🟢):**
  - **Zero Real Secrets or PHI:** `.env.example`, `.gitleaks.toml` (Go RE2-valid `llm-inference-provider-secret`), `README.md`, and `specs/00`–`06` contain zero real credentials, tokens, or patient PHI; all root `*.pdf` files remain untouched and gitignored.
  - **External Inference PHI Minimization, TLS & ZDR (`ADR-008`):** `LlmPromptPiiScrubber` (`specs/01` §7.6.3) strips civil identifiers before prompt assembly across `copilot`, `openai_compatible`, and `azure_foundry`; `InferenceEndpointValidator` enforces `https://` on all remote/LAN hosts (`http://` restricted to `127.0.0.1`/`[::1]`/`localhost` with `AllowLoopbackHttp=true` and `AllowAutoRedirect=false`); keyless Entra ID (`DefaultAzureCredential` on `https://ai.azure.com/.default`), header redaction (`InferenceCredentialRedactingHandler`), and ZDR/EU-residency/abuse-monitoring opt-out controls (`specs/01` §7.6.4) are specified.
  - **Personal Trainer & Youth Safety Guardrails (`ADR-009`):** Verified deterministic `TrainingAnalyticsCalculator` (`AiMedical.ClinicalEngine`, zero LLM math), mandatory in-turn `GetTrainingDiaryAnalysis` + `GetReadOnlyMedicalTrainingProfile` `OnAgentStop` gate (`TRN-GATE-01..04`), non-substitutable read-only clinical `ITrainerPatientScope` + `SqliteAuthorizer` clinical write-denial (`TRN-ISO-04`), orthopedic/medication safety adaptations (subscapularis/pectoralis vector block, fluoroquinolone tendon block, NSAID pain-masking warning), youth `Age < 18` `1RM`/maximal-load prohibition (`PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN`), and acute exertional red-flag stop/EMS escalation (`specs/00` §2.3/§6.7, `specs/04` §8.5, `specs/05` `EVAL-PT-07b`).
- **Advisory Recommendations (🟡):**
  1. **Synthetic Canary False-Positive in Repo Guards (`specs/05:253`):** The 27-char synthetic `sk-synth-*` canary literal in `INF-SEC-02` is non-secret, but exceeds the 24-char threshold in `eng/scripts/verify-repo-guards.ps1:41` (currently exiting `1`), `.githooks/pre-commit:32`, and Gitleaks default rules; shorten the synthetic canary (`< 24` chars, matching `INF-02` at `specs/05:242`) or add an explicit `^sk-synth-` allowlist before committing.
  2. **Inclusive Terminology (`policy.md`):** Replace residual vision-based metaphor phrasing with `"single-model oversights"` in `specs/03-multi-specialist-harness-and-grounding.md:750` and `"without visibility into injuries, labs, or medications"` in `specs/05-testing-and-clinical-evaluation.md:364`.
  3. **Cross-Spec Alignment Polish (`specs/03`, `README.md`, `.env.example`):** Add `EmergencyEscalationDto?`, `StopExerciseRedFlags[]`, and `ExertionalRedFlagHandlingVerified` explicitly to `specs/03` §6.3 (`TrainingRoutineProposalDto` / `TrainerSafetyVerdictDto`) to match `specs/00` §6.7 and `specs/05` `EVAL-PT-07b`; align `AllowLoopbackHttp` + `https://<vllm-host>/v1` in `specs/03` §5.1/§5.3 (`line 553`); and add a concise ZDR / no-prompt-logging-proxy warning comment in `.env.example` and `README.md` alongside external `openai_compatible` / `azure_foundry` examples.

## 2026-11-30T13:16:57.055+01:00 — ADR-008 & ADR-009 Advisory Remediation Re-Review

- **Verdict:** 🟡 **Yellow** (Advisory — Zero Critical RAI Violations; All Product/Spec Advisories Resolved, 1 Residual Canary Match in `.squad/agents/reviewer/history.md`)
- **Scope:** `.env.example`, `README.md`, `specs/00-*.md`–`specs/06-*.md`, `eng/scripts/verify-repo-guards.ps1`
- **Verified Product & Spec Remediations (🟢):**
  1. **Target Docs & Specs Canary Hygiene:** Zero `sk-synth-*` or `sk-*` literals remain across `.env.example`, `README.md`, and `specs/00`–`06` (`specs/05:246-247,257` and `.env.example:38` standardized on `TEST_REDACTED_API_KEY_PLACEHOLDER`); root `*.pdf` files remain untouched and gitignored (`!!`).
  2. **Inclusive Terminology:** Zero residual non-inclusive or vision-based metaphors across `specs/03` (`specs/03:802` uses `"single-model oversights"`), `specs/05` (`specs/05:368` uses `"medical-profile oversight"`), `specs/00`–`06`, `README.md`, and `.env.example`.
  3. **Exertional Red-Flag, Loopback TLS & ZDR/PII Alignment:** Verified `ExertionalRedFlagStopTriggered`, `ExertionalRedFlagEscalationMessage`, empty `WorkoutDays`, and `ExertionalRedFlagHandlingVerified` in `specs/03` (§6.2.5–§6.3) aligned with `specs/02`/`04`/`05`; verified `AllowLoopbackHttp = false` default, `https://vllm.internal.example/v1` remote TLS enforcement, and concise ZDR + `LlmPromptPiiScrubber` guidance mirrored across `specs/03` (§5.1, §5.3, §5.6), `.env.example`, and `README.md`.
- **Remaining Pre-Commit Hygiene Advisory (🟡):**
  1. **Unredacted Synthetic Canary in Reviewer History (`.squad/agents/reviewer/history.md:34`):** `eng/scripts/verify-repo-guards.ps1` still exits `1` solely because `.squad/agents/reviewer/history.md:34` quotes the 28-char synthetic `sk-synth-*` canary literal verbatim (`0` findings across all other tracked/unignored files); redact that token to `sk-synth-*` in `.squad/agents/reviewer/history.md:34` so `verify-repo-guards.ps1` and `.githooks/pre-commit` exit `0`.

## 2026-11-30T13:16:57.055+01:00 — Final Repo-Guard Advisory & ADR-010 Spec Delta (`specs/00,03,04,06`) Check

- **Verdict:** 🟢 **Green** (All Prior Advisories Resolved; Zero Critical or Advisory Findings)
- **Scope:** `eng/scripts/verify-repo-guards.ps1`, `.squad/agents/reviewer/history.md`, `specs/00-overview-and-architecture.md`, `specs/03-multi-specialist-harness-and-grounding.md`, `specs/04-telegram-bot-and-cli-contracts.md`, `specs/06-roadmap-and-work-breakdown.md`
- **Verified Gates (🟢):**
  1. **Repo Secret & Zero-PHI Guard (`exit 0`):** `powershell -NoProfile -File eng\scripts\verify-repo-guards.ps1` exited `0` with zero findings after redaction of the quoted synthetic canary in `.squad/agents/reviewer/history.md`; `TEST_REDACTED_API_KEY_PLACEHOLDER` is used consistently and root `*.pdf` files remain untouched and gitignored (`!!`).
  2. **Inclusive Terminology (`policy.md`):** Confirmed zero non-inclusive list, ableist, or gendered phrasing across the `specs/00,03,04,06` delta (`allowlist`/`blocklist`, `validation`/`readiness check`, `"single-model oversights"` in `specs/03:796`, generic `/srv/aimed` and `C:\ProgramData\AiMedical` paths, and synthetic personas).
  3. **ZDR, TLS & Pre-Prompt PII Scrubbing (`ADR-008`, `ADR-010`):** Confirmed `specs/00` (§2.2, §3.3, §6.6), `specs/03` (§5.1, §5.3, §5.4, §5.6), `specs/04` (§1.1, §9), and `specs/06` (`P1-01`, `P1-06`, `P4-01`, `P4-03`, `P4-11`) preserve `AllowLoopbackHttp = false` default, mandatory remote `https://` (`AllowAutoRedirect = false` on loopback), deterministic `LlmPromptPiiScrubber` civil identifier stripping, and contractual Zero-Data-Retention (ZDR) + regional data-residency requirements.
  4. **Personal Trainer & Youth `<18y` Safety Gates (`ADR-009`, `ADR-010`):** Confirmed `specs/00` (§2.3, §5.3, §6.2, §6.7), `specs/03` (§6.1–§6.4), `specs/04` (§7.1, §8.1–§8.6), and `specs/06` (`P1-03`, `P2-05`, `P3-03`, `P4-07`, `P4-09`, `P5-03`) preserve the 7-method read-only-medical `ITrainerPatientScope`, hard trainer-topic clinical PDF/image upload refusal (`TRN-ISO-06`), mandatory in-turn `GetTrainingDiaryAnalysis` + `GetReadOnlyMedicalTrainingProfile` `OnAgentStop` gate, deterministic `decimal` `TrainingAnalyticsCalculator` math, active injury/medication biomechanical guards, youth `Age < 18` submaximal bounds (`1RM`/`< 6`-rep max prohibited; `reps 8..15`, `RPE <= 8.0`, `RIR >= 2`), and immediate exertional red-flag stop/escalation (`ExertionalRedFlagStopTriggered`, empty `WorkoutDays`).

