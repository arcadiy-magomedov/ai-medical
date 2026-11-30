# ai — History

## Core Context

- **Role:** AI / ML Engineer
- **Joined:** 2026-11-30

## Learnings

<!-- Append new learnings below -->

### 2026-11-30T10:49:02.311+01:00 — Authored `specs/03-multi-specialist-harness-and-grounding.md`
- Defined hardened `Microsoft.Copilot.SDK` v2 runtime configuration in `CopilotClientMode.Empty` (`COPILOT_TELEMETRY_DISABLED=true`, empty jail directory, closure-pinned per-`PatientId` `AIFunction` tool allowlists) and stateless page-by-page PDF extraction (`SendAndWaitAsync<ExtractedDocumentPageDto>`) into SQLite to prevent vision context eviction and cross-patient contamination.
- Specified the MARC-inspired specialist architecture (Intake & Triage Router with emergency red-flag priority and `AskUserVariant.Elicitation`, zero-mental-math Lab & Longitudinal Analyst backed by `AiMedical.ClinicalEngine` including `µkat/L <-> U/L` conversions and biotin/washout correlations, selective Endocrinology/GI-Hepatobiliary-Nutrition/Dermatology-Trichology/mandatory-under-18 Pediatrics specialists, anti-sycophantic Synthesis, and an analytically diverse cross-model `OnAgentStop` Safety & Entailment Verifier).
- Specified the 4-layer medical grounding pipeline (`NLM Clinical Tables` LOINC/RxNorm + `AiMedical.ClinicalEngine`, `MedlinePlus Connect` / `USPSTF` / `NICE` / `PubMed` Practice Guidelines & Systematic Reviews / `NCBI StatPearls` / `DailyMed` / `OpenFDA` / `RxNav` with SHA-256 provenance caching in SQLite, citation-bound `GroundedClinicalAdviceDto`, and cross-model NLI gate) plus the 4-stage multilingual input (`ru`/`en`/`cs`) and 100% same-language output contract.

### 2026-11-30T10:49:02.311+01:00 — Revised `specs/05-testing-and-clinical-evaluation.md` for ADR-007 Alignment
- Aligned the 9-project `AiMedical.slnx` inventory, `NetArchTest` DAG (`Domain -> none`, `ClinicalEngine -> Domain`, `Grounding -> Domain`, `Storage -> Domain`, `Harness -> Domain, ClinicalEngine, Grounding` with zero `Storage`/`Microsoft.Data.Sqlite` coupling, `Bot.Host -> Domain, Harness, Storage`, `Cli -> Domain, Storage`), SQLCipher package pinning (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`), and `BannedApiAnalyzers` rules (`DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, `System.Random`, and `System.Diagnostics.Process` banned across all `src/` projects; `System.Console` banned across all `src/` projects except `AiMedical.Cli`).
- Updated `SEC-01..09` and `ISO-01..07` to enforce the canonical `aimed` CLI grammar (`--ttl-minutes` default `30`, range `5..1440`; `accounts.status` enum `'pending_onboarding' | 'active' | 'suspended' | 'revoked'`), `BLOB(32)` `onboarding_invites.token_sha256` constant-time checks, `SEC-04` silent drop + atomic `'revoked_leaked_in_group'` burn + `security_audit_events` logging, `control.db.topic_patient_routes` routing, `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` AES-256-GCM storage, in-memory PNG chart verification, and the hard PDF `DateOfBirth` mismatch block forbidding any `"Import Anyway"` override.
- Standardized lowercase 36-char UUIDv7 entity IDs, shared `AiMedical.Domain` contract types (`IPatientClinicalScope` / `PatientExecutionScope`, `GroundedClinicalAdviceDto`, `EvidenceChunk`, `EntailmentVerdictDto`), generic non-personal `{DataRoot}` paths (`/srv/aimed`, `C:\ProgramData\AiMedical`), and inclusive terminology (`allowlist`/`blocklist`, `validation`).

### 2026-11-30T13:16:57.055+01:00 — Extended `specs/03-multi-specialist-harness-and-grounding.md` for ADR-008 & ADR-009
- Specified `Microsoft.Copilot.SDK` v2 pluggable inference backend configuration (`LlmInferenceMode`: `Copilot`, `OpenAiCompatible` across OpenAI `gpt-6.2-astra-healthcare` via `responses`, LiteLLM, vLLM, Ollama, and Foundry Local, and `AzureAiFoundry` covering both `Type = "openai"` `/openai/v1/` and `Type = "azure"` `/api/projects/<project>` endpoints with keyless `DefaultAzureCredential` `BearerTokenProvider` on scope `https://ai.azure.com/.default`, static `ApiKey` fallback, file-scoped `MCPSDK001` suppression, and dual `"primary"` + `"verifier"` cross-model entailment routing).
- Specified the `PersonalTrainerSession` specialist harness (`(PatientId, TopicPurpose.PersonalTrainer)` / `session_purpose = 'personal_trainer'`) over read-only clinical / write-scoped training `ITrainerPatientScope` (`AiMedical.Domain`, zero `AiMedical.Storage` reference in `AiMedical.Harness`), its five scoped `AIFunction` tools (`SetTrainingGoal`, `LogWorkoutSession`, `GetTrainingDiaryAnalysis` via `TrainingAnalyticsCalculator`, `GetReadOnlyMedicalTrainingProfile`, `SaveTrainingRoutine`), mechanical `OnAgentStop` gates blocking missing diary/medical reads, diary metric contradictions, unmodified loading of injured structures, and pediatric `1RM` max loads (`Age < 18`), plus ACSM/NSCA/WHO sports-medicine grounding and 100% same-language mirroring (`ADR-005`).

### 2026-11-30T13:16:57.055+01:00 — Aligned Shared `AiMedical.Domain` C# Signatures Across `specs/03` & `specs/04` (ADR-010 Lockout Fix)
- Reconciled `specs/03-multi-specialist-harness-and-grounding.md` verbatim with `specs/02-data-model-dependants-and-clinical-engine.md` (`AiMedical.Domain.Training`) for `ITrainerPatientScope` (`LogWorkoutSessionAsync(LogWorkoutSessionRequestDto request, CancellationToken ct)`, `UpdateWorkoutSetAsync(UpdateWorkoutSetRequestDto request, CancellationToken ct)`, `SaveTrainingRoutineAsync(TrainingRoutineProposalDto proposal, string medicalConstraintsSnapshotJson, CancellationToken ct)`), the 11-parameter `UpdateWorkoutSetRequestDto` (`DurationSeconds`, `DistanceMeters`, `Rir` before `Rpe`), `TrainingRoutineProposalDto` (`Title`, `CalculationProvenanceIds`, `UserLanguageTag`), `PrescribedWorkoutDayDto`, and `PrescribedExerciseDto`, plus all `OnAgentStop` and language-mirroring field references.
- Updated `specs/04-telegram-bot-and-cli-contracts.md` to replace `InferenceAuthKind` with `InferenceAuthMode` on `LlmInferenceOptions.Auth` and aligned all `ITrainerPatientScope`, `UpdateWorkoutSetRequestDto`, and `TrainingRoutineProposalDto` references with `specs/02` and `specs/03`.



