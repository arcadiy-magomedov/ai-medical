# backend — History

## Core Context

- **Role:** Backend Developer
- **Joined:** 2026-11-30

## Learnings

<!-- Append new learnings below -->

### 2026-11-30T10:49:02.311+01:00 — Authored Telegram Bot Host, Admin CLI Contracts & Root README
- Authored `specs/04-telegram-bot-and-cli-contracts.md` defining the offline `aimed` (`AiMedical.Cli`) command grammar, exit codes (`0..7`), SHA-256 single-use invite lifecycle in `control.db`, and owner-only per-user vault provisioning (`{DataRoot}/users/{user_id}/medical.db` + `blobs/`).
- Specified `AiMedical.Bot.Host` outbound long-polling (`Telegram.Bot` `22.10.5` inside `.NET 10` `BackgroundService`), CSPRNG jittered backoff, `update_id` deduplication, and a two-lane concurrency gate combining per-chat `SemaphoreSlim(1, 1)` turn serialization with a fast-path `PendingElicitationCoordinator` so mid-turn `Interaction.OnElicitationRequest` inline/reply wizards never self-deadlock.
- Defined Telegram Bot API 9.4 Private-Chat Forum Topic contracts (`createForumTopic`, strict `1:1` `(chat_id, message_thread_id) -> PatientId` binding, `/dependant add`, `/patients`, `/whoami`, `/export`, `/delete_document`), 64-byte opaque `callback_data` envelopes, streaming `AES-256-GCM` uploads, PDF Name+DOB mismatch quarantine, and in-memory server-side PNG longitudinal charting.
- Authored `README.md` covering topology, `AiMedical.slnx` project boundaries, SOTA `.NET 10` build/format/test/guardrail commands, `specs/` pointers, Squad workflow (`copilot --agent squad`), and PHI/security rules.

### 2026-11-30T10:49:02.311+01:00 — Reconciled `specs/01-onboarding-auth-and-isolation.md` to ADR-007 (Reviewer Rejection Lockout)
- Replaced all non-canonical assembly names (`AiMedical.Worker`, `AiMedical.Control`) with the exact `AiMedical.slnx` assemblies (`AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, `AiMedical.Harness`, `AiMedical.Bot.Host`, `AiMedical.Cli`, `AiMedical.Architecture.Tests`, `AiMedical.UnitTests`) and documented the strict DAG (`Harness` decoupled from `Storage`) and `BannedSymbols` / SQLCipher package pins.
- Aligned the `aimed` CLI surface (`user create --display-name`, `user list --status`, `invite regenerate --user-id`, `user revoke --user-id`, `doctor`), lowercase 36-char UUIDv7 entity IDs (`Guid.CreateVersion7().ToString("D")`), `control.db` schema (`token_sha256` 32-byte `BLOB` with `CryptographicOperations.FixedTimeEquals`, `accounts.status` `'pending_onboarding' | 'active' | 'suspended' | 'revoked'`, `topic_patient_routes`), `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` AES-256-GCM storage, and deferred `medical.db.patients` (`self`) creation upon `/start <token>` onboarding wizard completion.
- Added the silent non-private chat `/start <token>` leak-burn contract (`revoked_leaked_in_group` + `security_audit_events` with zero bot reply), enforced the Hard DOB Mismatch Block, standardized `IPatientClinicalScope` / `PatientExecutionScope` in `AiMedical.Domain`, and scrubbed example paths (`/srv/aimed`, `C:\ProgramData\AiMedical`) and terminology (`VaultRootKey`, `allowlist`/`blocklist`, `validation`).
