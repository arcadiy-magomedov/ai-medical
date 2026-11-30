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
