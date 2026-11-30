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

