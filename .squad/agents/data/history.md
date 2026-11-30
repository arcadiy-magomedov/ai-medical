# data — History

## Core Context

- **Role:** Data Engineer
- **Joined:** 2026-11-30

## Learnings

<!-- Append new learnings below -->
### 2026-11-30T10:49:02.311+01:00 — Authored Spec 02 (Data Model, Dependants & Deterministic Clinical Engine)
- **Two-Database Isolation (`specs/02-data-model-dependants-and-clinical-engine.md`):** Designed SQLite `STRICT` + `WAL` schemas separating `{DataRoot}/control.db` (`accounts`, `onboarding_invites`, `telegram_bindings`, `topic_patient_routes`, append-only `security_audit_events`) from per-user `{DataRoot}/users/{user_id}/medical.db` (`patients`, `document_intake_staging`, `clinical_documents`, `anthropometrics_timeseries`, `lab_observations`, `medications_and_supplements`, `dietary_and_trigger_exposures`, `symptom_episodes`, `copilot_sessions`, and `v_patient_clinical_timeline`), forbidding `ATTACH DATABASE` and using composite foreign keys `(patient_id, <entity_id>)` to block intra-household cross-patient contamination at the SQLite constraint layer.
- **Dependants Routing & PDF Identity Guard:** Defined fail-closed `(telegram_chat_id, message_thread_id) -> (user_id, patient_id)` resolution (never defaulting unmapped forum topics to `self`) and a 5-branch pre-commit PDF Identity Verification Guard handling diacritic/Cyrillic normalization, national-ID ephemeral redaction, and sibling/parent re-routing via `document_intake_staging`.
- **Dual-Clock Pediatric vs Adult Clinical Engine:** Distinguished `ObservationAge` (`specimen_collected_at_utc - date_of_birth`) from `CurrentPatientAge` (`TimeProvider.GetUtcNow() - date_of_birth`) across CALIPER/lab-printed reference range resolution, CKD-EPI 2021 vs Bedside Schwartz eGFR, CDC/WHO LMS BMI-for-age Z-scores, HOMA-IR, Non-HDL-C, adult-only FIB-4, OLS longitudinal trends, and adult-capped `mg/kg` liquid/solid pediatric dosing bounds.

### 2026-11-30T10:49:02.311+01:00 — Revised Spec 03 for ADR-007 Alignment (`specs/03-multi-specialist-harness-and-grounding.md`)
- **Strict Assembly DAG & Port Inversion:** Aligned Section 0.1 and specialist tool descriptions strictly to ADR-007 (`AiMedical.Storage -> AiMedical.Domain` only; `AiMedical.Harness -> AiMedical.Domain, AiMedical.ClinicalEngine, AiMedical.Grounding` only with zero `Storage` dependency; `IGroundingCacheRepository` and `IPatientClinicalScope` declared in `AiMedical.Domain`, implemented in `AiMedical.Storage`, and wired via DI in `AiMedical.Bot.Host`).
- **Canonical Shared Domain Contracts & UUIDv7 IDs:** Standardized `PatientExecutionScope`, `IPatientClinicalScope`, `GroundedClinicalAdviceDto`, `EvidenceChunk`, and `EntailmentVerdictDto` (replacing all `VerifierGateResultDto` references) in `AiMedical.Domain`, converted all entity/provenance/claim IDs to lowercase 36-char UUIDv7 (`Guid.CreateVersion7().ToString("D")`), and enforced ADR-007's hard DOB mismatch block and AES-256-GCM encrypted blob rules.
- **Test Suite & Inclusive Hygiene:** Replaced `AiMedical.Harness.Tests` with `AiMedical.UnitTests` and `AiMedical.Architecture.Tests`, scrubbed `/tmp` / non-generic paths in favor of `/srv/aimed` and `C:\ProgramData\AiMedical`, and verified inclusive `allowlist`/`blocklist`/`validation` terminology throughout.

