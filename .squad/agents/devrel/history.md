# devrel — History

## Core Context

- **Role:** Developer Relations (`devrel`)
- **Joined:** 2026-11-30

## Learnings

<!-- Append new learnings below -->

### 2026-11-30T10:49:02.311+01:00 — Reconciled `specs/04-telegram-bot-and-cli-contracts.md` & `README.md` with ADR-007
- Replaced all `usr_`/`pat_` prefixed identifiers with canonical lowercase 36-char UUIDv7 (`Guid.CreateVersion7().ToString("D")`), aligned `control.db.accounts.status` to `'pending_onboarding' | 'active' | 'suspended' | 'revoked'`, aligned `onboarding_invites.token_sha256` to `BLOB(32)` with `CryptographicOperations.FixedTimeEquals`, consolidated Topic routing solely in `control.db.topic_patient_routes`, and corrected `aimed user create` (`--ttl-minutes` `5..1440`) so the primary `self` row in `medical.db.patients` (`date_of_birth` and `sex_at_birth` `NOT NULL`) is inserted only upon completing the Telegram `/start <token>` onboarding wizard.
- Removed the unsafe `"Import Anyway"` override on PDF `DateOfBirth` conflicts (hard-blocking active-patient import and offering only `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`), and specified silent-drop + atomic `revoked_leaked_in_group` invite burn (`security_audit_events`) for non-private `/start <token>` leaks.
- Updated `README.md` and `specs/04-telegram-bot-and-cli-contracts.md` with the exact ADR-007 dependency DAG (`Harness` has no reference to `Storage`; `Storage` depends only on `Domain`), SQLCipher (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`), generic operator names/paths (`/srv/aimed`, `C:\ProgramData\AiMedical`, `Alex`), and inclusive terminology (`allowlist`/`blocklist`, `validation`, `root keyring`).

### 2026-11-30T13:16:57.055+01:00 — Reconciled `specs/04-telegram-bot-and-cli-contracts.md`, `README.md`, and `.env.example` with ADR-010 & RAI Advisories
- Updated `.env.example` and `README.md` to declare `AIMED__INFERENCE__ALLOWLOOPBACKHTTP=false` explicitly, enforce `https://` for all non-loopback endpoint examples (e.g., `https://vllm.internal.example/v1`), use `TEST_REDACTED_API_KEY_PLACEHOLDER` as the synthetic key canary, and document Zero-Data-Retention (ZDR) plus pre-inference PII-scrubbing requirements for external OpenAI-compatible and Azure AI Foundry endpoints.
- Aligned `specs/04-telegram-bot-and-cli-contracts.md` and `README.md` on `LlmInferenceOptions` (`AllowLoopbackHttp`, `snake_case` enum values, `/openai/v1/` & Foundry `/models` -> `Type = "openai"` vs native Azure resource & `/api/projects/<project>` -> `Type = "azure"`, and `Azure.Core`/`Azure.Identity` permitted in `AiMedical.Harness`, `AiMedical.Bot.Host`, and `AiMedical.Cli` for `aimed doctor` Entra ID token checks while forbidden in `Domain`, `ClinicalEngine`, `Grounding`, and `Storage`).
- Aligned Personal Trainer UX and data contracts in `specs/04-telegram-bot-and-cli-contracts.md` with ADR-010: `self` clinical chat on `message_thread_id = 0` (`topic_purpose = 'clinical'`) vs `/trainer start` always creating a dedicated Bot API 9.4 Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`) even for `self` (`UNIQUE (patient_id, session_purpose)` in `medical.db.copilot_sessions`), refusal of trainer-thread clinical PDF/image uploads with same-language redirect to the patient's Clinical Topic, canonical `training_goals` (`goal_type` 8-value enum including `weight_gain_hypertrophy` & `body_recomposition`, `session_minutes` `15..240`), `workout_sets` (`movement_pattern` using `'hinge'` plus `pain_flag`, `pain_location`, `pain_severity` `1..10`, `pain_notes`), `ITrainerPatientScope` (`UpdateWorkoutSetAsync` on `[✏️ Edit Set]` / `[⚠️ Flag Pain]`), youth `< 18y` bounds (`reps >= 8`, `RPE <= 8.0`, no `1RM`/`< 6`-rep max), `TrainingRoutineProposalDto` fields, `decimal` progression metrics, and inclusive terminology.
- **2026-12-02T11:31:07.847+01:00:** Stripped architectural decision records, project DAG tables, analyzer lists, and Squad prose from `README.md`, replacing it with a concise ~72-line quickstart covering only overview, prerequisites, configuration, `aimed` user onboarding, and source/Linux launch commands.
