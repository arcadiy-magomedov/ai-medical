# Specification 02 — Data Model, Dependants Isolation & Deterministic Clinical Engine

- **Author:** `data` (Data Engineer) · **Revised By:** `lead` (ADR-007 Reconciliation), `data` (ADR-008 & ADR-009 Personal Trainer & Diary Extension), `lead` (ADR-010 Post-Review Canonical Alignment)
- **Status:** Approved Baseline (ADR-007, ADR-008, ADR-009 & ADR-010 Aligned)
- **Date:** 2026-11-30
- **Implements:** ADR-002 (Per-User Vault Isolation), ADR-003 (Household Dependants & Pediatric Isolation), ADR-004 (Layer 1 Deterministic Clinical Math), ADR-005 (Multilingual Intake + Canonical LOINC/RxNorm), ADR-006 (`TimeProvider` & Zero-PHI Leak Guardrails), ADR-007 (Canonical Cross-Spec & Scaffold Contract Alignment), ADR-008 (Inference-Agnostic Deterministic Engine & Verifier Contracts), ADR-009 (Personal Trainer Dedicated Forum Topic, Training Diary & Read-Only Medical Safety Context), ADR-010 (Post-Review Canonical Alignment for Inference Backends & Personal Trainer)
- **Target Assemblies:** `AiMedical.Domain`, `AiMedical.Storage`, `AiMedical.ClinicalEngine`

> **Synthetic Data Notice:** All patient names, dates of birth, identifiers, hashes, lab measurements, and workout diary entries in this specification are 100% synthetic examples generated for schema documentation.

---

## 1. Two-Database Physical Isolation Architecture

### 1.1 Filesystem Layout, Provisioning Lifecycle & Encrypted Blob Boundary

`AiMedical.Storage` separates non-clinical control-plane routing state from Protected Health Information (PHI) across physically distinct **SQLCipher 4** encrypted database files (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`), rooted under an out-of-repo `{DataRoot}` directory (for example `/srv/aimed` on Linux or `C:\ProgramData\AiMedical` on Windows):

```text
{DataRoot}/                                      # e.g. /srv/aimed or C:\ProgramData\AiMedical (owner-only ACLs)
├── control.db                                   # SQLCipher-encrypted control-plane DB (zero clinical PHI)
├── control.db-wal
├── control.db-shm
└── users/
    └── {user_id}/                               # Provisioned by `aimed user create` (36-char lowercase UUIDv7)
        ├── medical.db                           # SQLCipher-encrypted per-account household PHI & training diary vault
        ├── medical.db-wal
        ├── medical.db-shm
        └── blobs/
            └── {blob_id}.enc                    # AES-256-GCM encrypted source blobs (never unencrypted .pdf on disk)
```

#### Canonical Provisioning, Identifier & Blob Storage Invariants (ADR-007, ADR-009 & ADR-010)

1. **UUIDv7 Primary Identifiers:** Every primary entity ID (`user_id`, `patient_id`, `invite_id`, `binding_id`, `route_id`, `document_id`, `observation_id`, `blob_id`, `staging_id`, `measurement_id`, `regimen_id`, `exposure_id`, `episode_id`, `session_binding_id`, `goal_id`, `routine_id`, `workout_session_id`, `workout_set_id`) is a lowercase 36-character **UUIDv7** string generated via `Guid.CreateVersion7().ToString("D")`.
2. **Offline `aimed` CLI Grammar & Deferred `self` Patient Insertion:**
   - Canonical admin commands:
     - `aimed user create --display-name "<name>" [--ttl-minutes <int>]` (default `30`, range `5..1440`)
     - `aimed user list [--status <pending_onboarding|active|suspended|revoked>]`
     - `aimed invite regenerate --user-id <uuid> [--ttl-minutes <int>]`
     - `aimed user revoke --user-id <uuid> [--reason "<text>"]`
     - `aimed doctor`
   - `aimed user create` creates `{DataRoot}/users/{user_id}/` and `{DataRoot}/users/{user_id}/blobs/`, initializes SQLCipher-encrypted `{DataRoot}/users/{user_id}/medical.db` with full schema DDL **without inserting any placeholder `patients` row**, and inserts `accounts` (`status = 'pending_onboarding'`) plus `onboarding_invites` (`token_sha256` 32-byte `BLOB`) in `control.db`.
   - The primary `self` row in `medical.db.patients` (requiring both `date_of_birth` `NOT NULL` and `sex_at_birth` `NOT NULL`) is inserted **only** upon completing the `/start <token>` onboarding wizard in a private Telegram chat, which atomically binds the primary `self` clinical chat to the General topic (`message_thread_id = 0`, `topic_purpose = 'clinical'`) in `control.db.topic_patient_routes` and transitions `control.db.accounts.status` from `'pending_onboarding'` to `'active'`. By contrast, `/trainer start` **always** creates a dedicated Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`) even for `self`.
3. **Encrypted-Only On-Disk Blobs & In-Memory Charts:**
   - All uploaded documents—both unverified quarantined uploads and verified clinical documents—are streamed from Telegram HTTPS into memory (`<= 20 MiB`) and persisted on disk **exclusively** at `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` encrypted with **AES-256-GCM** using a per-user HKDF-SHA256 derived key `K_blob(user_id)`. Unencrypted `.pdf` or image paths **never** exist on disk.
   - Quarantine vs. verified lifecycle state is tracked strictly inside `medical.db` (`document_intake_staging` vs. `clinical_documents`).
   - Longitudinal biomarker, anthropometric, and training progression (`e1RM` / weekly tonnage) PNG trend charts are rendered strictly in-memory (`MemoryStream`) and are never written unencrypted to disk.

### 1.2 Storage Engine & Connection Invariants

Every `SqliteConnection` opened by `AiMedical.Storage` (`Microsoft.Data.Sqlite.Core` initialized with `SQLitePCLRaw.bundle_e_sqlcipher`) executes a deterministic initialization sequence before returning to callers:

| Setting / Rule | `control.db` | Per-User `medical.db` | Rationale |
|---|---|---|---|
| SQLCipher 4 key (`SqliteConnectionStringBuilder.Password`) | `K_control` (HKDF-SHA256 from host root key) | `K_db(user_id)` (HKDF-SHA256 w/ `accounts.vault_kdf_salt`) | Full at-rest encryption of DB + WAL frames with cryptographic per-user key separation. |
| `PRAGMA cipher_memory_security` | `ON` | `ON` | Zeroes SQLCipher in-memory page cache buffers upon release. |
| `PRAGMA journal_mode` | `WAL` | `WAL` | Concurrent readers during background PDF ingestion + active chat turns. |
| `PRAGMA synchronous` | `FULL` | `FULL` | Home-server power-loss durability for invite redemption and committed medical records. |
| `PRAGMA foreign_keys` | `ON` | `ON` | Enforced on every connection open (SQLite resets this per connection). |
| `PRAGMA busy_timeout` | `5000` (ms) | `5000` (ms) | Serializes short single-user write bursts without immediate `SQLITE_BUSY`. |
| `PRAGMA trusted_schema` | `OFF` | `OFF` | Blocks malicious SQL functions/triggers inside database files. |
| `PRAGMA cell_size_check` | `ON` | `ON` | Detects B-tree page corruption early on read. |
| `PRAGMA temp_store` | `MEMORY` | `MEMORY` | Prevents temporary sort/index B-trees from spilling unencrypted PHI to OS temp directories. |
| `PRAGMA secure_delete` | `ON` | `ON` | Zero-overwrites deleted pages and WAL frames upon vacuum/checkpoint. |
| `ATTACH DATABASE` | **Forbidden** | **Forbidden** | `SqliteConnection.CreateCommand` / `SqliteAuthorizer` rejects `ATTACH` so two vaults or `control.db` + `medical.db` can never be joined in one SQL session. |
| Table typing | `STRICT` | `STRICT` | SQLite 3.37+ strict affinity (`INTEGER`, `REAL`, `TEXT`, `BLOB` only); prevents silent string-into-numeric coercion. |
| Timestamps | ISO-8601 UTC `TEXT` | ISO-8601 UTC `TEXT` | Canonical `YYYY-MM-DDTHH:MM:SS.fffZ` produced exclusively from injected `System.TimeProvider`. |

---

### 1.3 `control.db` Schema (`{DataRoot}/control.db`)

`control.db` is SQLCipher-encrypted (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`) and stores **zero clinical observations, diagnoses, patient legal names, or dates of birth**. It contains only account lifecycle state, per-user HKDF salts, single-use 32-byte SHA-256 onboarding invite digests, allowlisted private Telegram bindings, **`topic_patient_routes` as the single source of truth for Topic-to-`PatientId` routing**, and an append-only security audit log.

```sql
-- =============================================================================
-- {DataRoot}/control.db — SQLCipher Control-Plane DDL (SQLite STRICT + WAL)
-- =============================================================================
PRAGMA cipher_memory_security = ON;
PRAGMA journal_mode = WAL;
PRAGMA synchronous = FULL;
PRAGMA foreign_keys = ON;
PRAGMA trusted_schema = OFF;
PRAGMA secure_delete = ON;

CREATE TABLE IF NOT EXISTS schema_migrations (
    version         INTEGER NOT NULL PRIMARY KEY,
    name            TEXT    NOT NULL UNIQUE,
    checksum_sha256 TEXT    NOT NULL CHECK (length(checksum_sha256) = 64),
    applied_at_utc  TEXT    NOT NULL
) STRICT;

-- Monotonic allowlist/revocation epoch checked by AiMedical.Bot.Host for <= 1s cache invalidation
CREATE TABLE IF NOT EXISTS control_state (
    singleton_id       INTEGER NOT NULL PRIMARY KEY CHECK (singleton_id = 1),
    allowlist_revision INTEGER NOT NULL DEFAULT 1 CHECK (allowlist_revision >= 1)
) STRICT;

INSERT OR IGNORE INTO control_state (singleton_id, allowlist_revision) VALUES (1, 1);

-- 1. Provisioned accounts (managed offline by `aimed` CLI; starts in 'pending_onboarding'
--    and transitions to 'active' only after `/start <token>` onboarding wizard completes)
CREATE TABLE IF NOT EXISTS accounts (
    user_id            TEXT NOT NULL PRIMARY KEY
                       CHECK (length(user_id) = 36 AND user_id = lower(user_id)),
    display_name       TEXT NOT NULL
                       CHECK (length(trim(display_name)) BETWEEN 1 AND 120),
    vault_kdf_salt     BLOB NOT NULL
                       CHECK (length(vault_kdf_salt) = 32),
    status             TEXT NOT NULL DEFAULT 'pending_onboarding'
                       CHECK (status IN ('pending_onboarding', 'active', 'suspended', 'revoked')),
    preferred_lang_tag TEXT NOT NULL DEFAULT 'en'
                       CHECK (length(preferred_lang_tag) BETWEEN 2 AND 16),
    created_at_utc     TEXT NOT NULL,
    activated_at_utc   TEXT,
    updated_at_utc     TEXT NOT NULL,
    revoked_at_utc     TEXT,
    revocation_reason  TEXT,
    CHECK (
        (status = 'revoked' AND revoked_at_utc IS NOT NULL)
        OR (status != 'revoked' AND revoked_at_utc IS NULL)
    ),
    CHECK (
        (status = 'pending_onboarding' AND activated_at_utc IS NULL)
        OR (status != 'pending_onboarding')
    )
) STRICT;

-- 2. Single-use CSPRNG deep-link invites (only raw 32-byte SHA-256 digest is persisted;
--    compared in C# via CryptographicOperations.FixedTimeEquals without short-circuiting)
CREATE TABLE IF NOT EXISTS onboarding_invites (
    invite_id                    TEXT    NOT NULL PRIMARY KEY
                                 CHECK (length(invite_id) = 36 AND invite_id = lower(invite_id)),
    user_id                      TEXT    NOT NULL,
    token_sha256                 BLOB    NOT NULL UNIQUE
                                 CHECK (length(token_sha256) = 32),
    invite_state                 TEXT    NOT NULL DEFAULT 'pending'
                                 CHECK (invite_state IN (
                                     'pending',
                                     'redeemed',
                                     'revoked',
                                     'revoked_leaked_in_group',
                                     'expired'
                                 )),
    revocation_reason            TEXT
                                 CHECK (revocation_reason IS NULL OR length(trim(revocation_reason)) > 0),
    created_at_utc               TEXT    NOT NULL,
    expires_at_utc               TEXT    NOT NULL,
    redeemed_at_utc              TEXT,
    redeemed_by_telegram_user_id INTEGER,
    redeemed_telegram_chat_id    INTEGER,
    revoked_at_utc               TEXT,
    CHECK (expires_at_utc > created_at_utc),
    CHECK (
        (invite_state = 'redeemed'
            AND redeemed_at_utc IS NOT NULL
            AND redeemed_by_telegram_user_id IS NOT NULL
            AND redeemed_telegram_chat_id IS NOT NULL)
        OR (invite_state != 'redeemed'
            AND redeemed_at_utc IS NULL
            AND redeemed_by_telegram_user_id IS NULL
            AND redeemed_telegram_chat_id IS NULL)
    ),
    CHECK (
        (invite_state IN ('revoked', 'revoked_leaked_in_group') AND revoked_at_utc IS NOT NULL)
        OR (invite_state NOT IN ('revoked', 'revoked_leaked_in_group') AND revoked_at_utc IS NULL)
    ),
    CHECK (
        invite_state != 'revoked_leaked_in_group'
        OR revocation_reason = 'revoked_leaked_in_group'
    ),
    FOREIGN KEY (user_id) REFERENCES accounts(user_id) ON DELETE RESTRICT
) STRICT;

CREATE INDEX IF NOT EXISTS ix_onboarding_invites_user_state
    ON onboarding_invites(user_id, invite_state);

CREATE INDEX IF NOT EXISTS ix_onboarding_invites_expires
    ON onboarding_invites(expires_at_utc)
    WHERE invite_state = 'pending';

-- 3. Allowlisted private-chat bindings
CREATE TABLE IF NOT EXISTS telegram_bindings (
    binding_id         TEXT    NOT NULL PRIMARY KEY
                       CHECK (length(binding_id) = 36 AND binding_id = lower(binding_id)),
    user_id            TEXT    NOT NULL,
    telegram_user_id   INTEGER NOT NULL UNIQUE CHECK (telegram_user_id > 0),
    telegram_chat_id   INTEGER NOT NULL UNIQUE CHECK (telegram_chat_id > 0), -- Positive IDs in Telegram private chats
    chat_type          TEXT    NOT NULL DEFAULT 'private'
                       CHECK (chat_type = 'private'),
    redeemed_invite_id TEXT    NOT NULL UNIQUE,
    is_active          INTEGER NOT NULL DEFAULT 1
                       CHECK (is_active IN (0, 1)),
    bound_at_utc       TEXT    NOT NULL,
    revoked_at_utc     TEXT,
    UNIQUE (user_id, telegram_chat_id), -- Enables composite FK from topic_patient_routes
    CHECK (
        (is_active = 1 AND revoked_at_utc IS NULL)
        OR (is_active = 0 AND revoked_at_utc IS NOT NULL)
    ),
    FOREIGN KEY (user_id)            REFERENCES accounts(user_id) ON DELETE RESTRICT,
    FOREIGN KEY (redeemed_invite_id) REFERENCES onboarding_invites(invite_id) ON DELETE RESTRICT
) STRICT;

CREATE INDEX IF NOT EXISTS ix_telegram_bindings_active_lookup
    ON telegram_bindings(telegram_user_id, telegram_chat_id)
    WHERE is_active = 1;

-- 4. Purpose-isolated Topic -> (Patient, Purpose) routing table (SINGLE SOURCE OF TRUTH in control.db; never duplicated in medical.db)
--    * message_thread_id = 0 represents the primary `self` clinical chat (General topic, strictly topic_purpose = 'clinical');
--    * message_thread_id > 0 represents a Bot API 9.4 Private-Chat Forum Topic:
--      - topic_purpose = 'clinical' for household dependants (`child` / `dependant`), OR
--      - topic_purpose = 'personal_trainer' for dedicated Personal Trainer topics (`🏋️ Personal Trainer — <PatientName>`).
--        `/trainer start` ALWAYS creates a dedicated Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`),
--        EVEN FOR `self` (General topic `message_thread_id = 0` is never shared with trainer sessions).
--    * If a user deletes a Forum Topic in Telegram UI and re-runs `/trainer start` or `/dependant`, AiMedical.Storage
--      atomically updates `message_thread_id` and `route_status = 'active'` in-place via `ON CONFLICT(user_id, patient_id, topic_purpose)`.
CREATE TABLE IF NOT EXISTS topic_patient_routes (
    route_id           TEXT    NOT NULL PRIMARY KEY
                       CHECK (length(route_id) = 36 AND route_id = lower(route_id)),
    user_id            TEXT    NOT NULL,
    telegram_chat_id   INTEGER NOT NULL,
    message_thread_id  INTEGER NOT NULL CHECK (message_thread_id >= 0),
    patient_id         TEXT    NOT NULL
                       CHECK (length(patient_id) = 36 AND patient_id = lower(patient_id)),
    topic_purpose      TEXT    NOT NULL DEFAULT 'clinical'
                       CHECK (topic_purpose IN ('clinical', 'personal_trainer')),
    route_status       TEXT    NOT NULL DEFAULT 'active'
                       CHECK (route_status IN ('active', 'archived')),
    created_at_utc     TEXT    NOT NULL,
    updated_at_utc     TEXT    NOT NULL,
    -- Personal Trainer ALWAYS lives in a dedicated Forum Topic (message_thread_id > 0), even for `self`;
    -- General topic (message_thread_id = 0) is reserved exclusively for primary `self` clinical chat.
    CHECK (topic_purpose = 'clinical' OR message_thread_id > 0),
    UNIQUE (telegram_chat_id, message_thread_id),
    UNIQUE (user_id, patient_id, topic_purpose),
    -- Composite FK guarantees a chat thread can NEVER route to a user_id that does not own telegram_chat_id
    FOREIGN KEY (user_id, telegram_chat_id)
        REFERENCES telegram_bindings(user_id, telegram_chat_id) ON DELETE RESTRICT
) STRICT;

-- Route lookup by patient + purpose (`'clinical'` vs `'personal_trainer'`) and status
CREATE INDEX IF NOT EXISTS ix_topic_patient_routes_patient_purpose
    ON topic_patient_routes(user_id, patient_id, topic_purpose, route_status);

CREATE INDEX IF NOT EXISTS ix_topic_patient_routes_lookup
    ON topic_patient_routes(telegram_chat_id, message_thread_id, route_status, topic_purpose);

-- 5. Immutable append-only security & isolation audit log (zero PHI in details_json)
CREATE TABLE IF NOT EXISTS security_audit_events (
    event_id          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    occurred_at_utc   TEXT    NOT NULL,
    event_type        TEXT    NOT NULL
                      CHECK (event_type IN (
                          'account_provisioned',
                          'account_status_changed',
                          'onboarding_completed',
                          'invite_issued',
                          'invite_redeemed',
                          'invite_revoked',
                          'invite_revoked_leaked_in_group',
                          'invite_rejected',
                          'unauthorized_update_dropped',
                          'unmapped_topic_blocked',
                          'topic_route_bound',
                          'topic_route_archived',
                          'pdf_identity_verified',
                          'pdf_identity_quarantined',
                          'pdf_identity_rerouted',
                          'pdf_identity_confirmed_alias',
                          'pdf_identity_discarded',
                          'vault_integrity_error'
                      )),
    outcome           TEXT    NOT NULL
                      CHECK (outcome IN ('allowed', 'denied', 'quarantined', 'error')),
    actor_kind        TEXT    NOT NULL
                      CHECK (actor_kind IN ('cli_admin', 'telegram_user', 'system_guard')),
    user_id           TEXT,
    telegram_user_id  INTEGER,
    telegram_chat_id  INTEGER,
    message_thread_id INTEGER,
    patient_id        TEXT,
    details_json      TEXT    NOT NULL DEFAULT '{}'
                      CHECK (json_valid(details_json) AND json_type(details_json) = 'object'),
    FOREIGN KEY (user_id) REFERENCES accounts(user_id) ON DELETE SET NULL
) STRICT;

CREATE INDEX IF NOT EXISTS ix_security_audit_events_time
    ON security_audit_events(occurred_at_utc DESC);

CREATE INDEX IF NOT EXISTS ix_security_audit_events_user_time
    ON security_audit_events(user_id, occurred_at_utc DESC)
    WHERE user_id IS NOT NULL;

CREATE TRIGGER IF NOT EXISTS trg_security_audit_no_update
BEFORE UPDATE ON security_audit_events
BEGIN
    SELECT RAISE(ABORT, 'security_audit_events is append-only; UPDATE is prohibited.');
END;

CREATE TRIGGER IF NOT EXISTS trg_security_audit_no_delete
BEFORE DELETE ON security_audit_events
BEGIN
    SELECT RAISE(ABORT, 'security_audit_events is append-only; DELETE is prohibited.');
END;
```

---

### 1.4 Per-User `medical.db` Schema (`{DataRoot}/users/{user_id}/medical.db`)

#### Onboarding Initialization & Intra-Vault Cross-Patient Isolation

1. **Zero Placeholder `patients` Rows at Provisioning Time:** Running `aimed user create --display-name "<name>"` initializes the SQLCipher-encrypted `medical.db` schema DDL below **with an empty `patients` table** (never inserting a synthetic DOB or placeholder `self` record). Only when the user redeems `/start <token>` in a private Telegram chat and completes the onboarding wizard (collecting verified `date_of_birth` `NOT NULL` and `sex_at_birth` `NOT NULL`) does `AiMedical.Bot.Host` insert the primary `self` row into `medical.db.patients`, bind `message_thread_id = 0` in `control.db.topic_patient_routes`, and transition `control.db.accounts.status` from `'pending_onboarding'` to `'active'`.
2. **Composite Foreign-Key Cross-Patient Guard:** A single user account's `medical.db` holds records for `self` and household dependants (`child`, `dependant`). To make cross-patient foreign-key contamination **physically impossible at the SQLite constraint layer**, every parent clinical entity exposes a composite unique key `(patient_id, <entity_id>)`, and every child table declares a **composite `FOREIGN KEY (patient_id, <parent_id>)`**. An application bug attempting to attach a `lab_observations` row for `child_1` to a `clinical_documents` row owned by `self` fails immediately with `SQLITE_CONSTRAINT_FOREIGNKEY`.

```sql
-- =============================================================================
-- {DataRoot}/users/{user_id}/medical.db — Per-User SQLCipher Clinical Vault DDL
-- =============================================================================
PRAGMA cipher_memory_security = ON;
PRAGMA journal_mode = WAL;
PRAGMA synchronous = FULL;
PRAGMA foreign_keys = ON;
PRAGMA trusted_schema = OFF;
PRAGMA secure_delete = ON;

CREATE TABLE IF NOT EXISTS schema_migrations (
    version         INTEGER NOT NULL PRIMARY KEY,
    name            TEXT    NOT NULL UNIQUE,
    checksum_sha256 TEXT    NOT NULL CHECK (length(checksum_sha256) = 64),
    applied_at_utc  TEXT    NOT NULL
) STRICT;

-- 1. Household patients (`self` + `child` + `dependant`)
CREATE TABLE IF NOT EXISTS patients (
    patient_id                     TEXT    NOT NULL PRIMARY KEY
                                   CHECK (length(patient_id) = 36 AND patient_id = lower(patient_id)),
    relationship                   TEXT    NOT NULL
                                   CHECK (relationship IN ('self', 'child', 'dependant')),
    display_name                   TEXT    NOT NULL
                                   CHECK (length(trim(display_name)) BETWEEN 1 AND 120),
    legal_full_name                TEXT    NOT NULL
                                   CHECK (length(trim(legal_full_name)) BETWEEN 1 AND 200),
    -- Canonicalized ASCII-folded/transliterated alias tokens for deterministic PDF header matching
    verified_name_aliases_json     TEXT    NOT NULL DEFAULT '[]'
                                   CHECK (json_valid(verified_name_aliases_json) AND json_type(verified_name_aliases_json) = 'array'),
    sex_at_birth                   TEXT    NOT NULL
                                   CHECK (sex_at_birth IN ('male', 'female', 'intersex', 'unknown')),
    -- Strict ISO-8601 calendar date YYYY-MM-DD
    date_of_birth                  TEXT    NOT NULL
                                   CHECK (
                                       length(date_of_birth) = 10
                                       AND date_of_birth GLOB '[1-2][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]'
                                       AND date(date_of_birth) IS date_of_birth
                                   ),
    gestational_age_at_birth_weeks REAL
                                   CHECK (
                                       gestational_age_at_birth_weeks IS NULL
                                       OR (gestational_age_at_birth_weeks >= 22.0 AND gestational_age_at_birth_weeks <= 44.0)
                                   ),
    known_allergies_json           TEXT    NOT NULL DEFAULT '[]'
                                   CHECK (json_valid(known_allergies_json) AND json_type(known_allergies_json) = 'array'),
    chronic_conditions_json        TEXT    NOT NULL DEFAULT '[]'
                                   CHECK (json_valid(chronic_conditions_json) AND json_type(chronic_conditions_json) = 'array'),
    is_archived                    INTEGER NOT NULL DEFAULT 0
                                   CHECK (is_archived IN (0, 1)),
    created_at_utc                 TEXT    NOT NULL,
    updated_at_utc                 TEXT    NOT NULL
) STRICT;

-- At most one active `self` record per user vault
CREATE UNIQUE INDEX IF NOT EXISTS ux_patients_single_active_self
    ON patients(relationship)
    WHERE relationship = 'self' AND is_archived = 0;

-- 2. Quarantine staging for uploads blocked by the Identity Verification Guard
--    All raw uploads (quarantined or verified) reside encrypted on disk at
--    {DataRoot}/users/{user_id}/blobs/{blob_id}.enc (AES-256-GCM; never unencrypted .pdf).
CREATE TABLE IF NOT EXISTS document_intake_staging (
    staging_id                TEXT    NOT NULL PRIMARY KEY
                              CHECK (length(staging_id) = 36 AND staging_id = lower(staging_id)),
    uploaded_in_patient_id    TEXT    NOT NULL,
    suggested_patient_id      TEXT,
    blob_id                   TEXT    NOT NULL UNIQUE
                              CHECK (length(blob_id) = 36 AND blob_id = lower(blob_id)),
    blob_relative_path        TEXT    NOT NULL UNIQUE
                              CHECK (blob_relative_path = 'blobs/' || blob_id || '.enc' AND blob_relative_path NOT LIKE '%..%'),
    blob_encryption_alg       TEXT    NOT NULL DEFAULT 'AES-256-GCM'
                              CHECK (blob_encryption_alg = 'AES-256-GCM'),
    blob_sha256_hex           TEXT    NOT NULL
                              CHECK (length(blob_sha256_hex) = 64 AND blob_sha256_hex NOT GLOB '*[^0-9a-f]*'),
    blob_size_bytes           INTEGER NOT NULL CHECK (blob_size_bytes > 0),
    original_filename         TEXT    NOT NULL,
    detected_language_tag     TEXT    NOT NULL,
    extracted_header_name     TEXT,
    extracted_header_dob      TEXT,
    mismatch_reason_code      TEXT    NOT NULL
                              CHECK (mismatch_reason_code IN (
                                  'sibling_or_self_match',
                                  'dob_mismatch_unknown_person',
                                  'name_variant_same_dob',
                                  'missing_header_identity'
                              )),
    staged_extraction_json    TEXT    NOT NULL
                              CHECK (json_valid(staged_extraction_json) AND json_type(staged_extraction_json) = 'object'),
    resolution_state          TEXT    NOT NULL DEFAULT 'awaiting_user'
                              CHECK (resolution_state IN ('awaiting_user', 'committed', 'rerouted', 'discarded', 'expired')),
    created_at_utc            TEXT    NOT NULL,
    expires_at_utc            TEXT    NOT NULL,
    resolved_at_utc           TEXT,
    CHECK (expires_at_utc > created_at_utc),
    FOREIGN KEY (uploaded_in_patient_id) REFERENCES patients(patient_id) ON DELETE CASCADE,
    FOREIGN KEY (suggested_patient_id)   REFERENCES patients(patient_id) ON DELETE SET NULL
) STRICT;

CREATE INDEX IF NOT EXISTS ix_document_intake_staging_pending
    ON document_intake_staging(resolution_state, expires_at_utc)
    WHERE resolution_state = 'awaiting_user';

-- 3. Verified clinical documents (SHA-256 deduplicated per patient; AES-256-GCM blob at blobs/{blob_id}.enc)
CREATE TABLE IF NOT EXISTS clinical_documents (
    document_id             TEXT    NOT NULL PRIMARY KEY
                            CHECK (length(document_id) = 36 AND document_id = lower(document_id)),
    patient_id              TEXT    NOT NULL,
    blob_id                 TEXT    NOT NULL UNIQUE
                            CHECK (length(blob_id) = 36 AND blob_id = lower(blob_id)),
    blob_sha256_hex         TEXT    NOT NULL
                            CHECK (
                                length(blob_sha256_hex) = 64
                                AND blob_sha256_hex = lower(blob_sha256_hex)
                                AND blob_sha256_hex NOT GLOB '*[^0-9a-f]*'
                            ),
    blob_relative_path      TEXT    NOT NULL UNIQUE
                            CHECK (blob_relative_path = 'blobs/' || blob_id || '.enc' AND blob_relative_path NOT LIKE '%..%'),
    blob_encryption_alg     TEXT    NOT NULL DEFAULT 'AES-256-GCM'
                            CHECK (blob_encryption_alg = 'AES-256-GCM'),
    blob_size_bytes         INTEGER NOT NULL CHECK (blob_size_bytes > 0),
    mime_type               TEXT    NOT NULL DEFAULT 'application/pdf'
                            CHECK (mime_type IN ('application/pdf', 'image/png', 'image/jpeg', 'image/webp', 'image/tiff')),
    original_filename       TEXT    NOT NULL,
    document_kind           TEXT    NOT NULL
                            CHECK (document_kind IN (
                                'lab_report',
                                'imaging_report',
                                'discharge_summary',
                                'specialist_consult',
                                'prescription_record',
                                'vaccination_record',
                                'other'
                            )),
    language_tag            TEXT    NOT NULL
                            CHECK (length(language_tag) BETWEEN 2 AND 16), -- BCP-47, e.g. 'cs-CZ', 'ru-RU', 'en-US'
    source_facility_name    TEXT,
    specimen_or_exam_at_utc TEXT,
    reported_at_utc         TEXT,
    extraction_model_id     TEXT    NOT NULL,
    extraction_confidence   REAL    NOT NULL
                            CHECK (extraction_confidence >= 0.0 AND extraction_confidence <= 1.0),
    identity_match_mode     TEXT    NOT NULL
                            CHECK (identity_match_mode IN (
                                'exact_match',
                                'normalized_script_match',
                                'rerouted_exact_match',
                                'user_confirmed_name_alias',
                                'user_confirmed_missing_header'
                            )),
    extracted_header_name   TEXT,
    extracted_header_dob    TEXT,
    ingested_at_utc         TEXT    NOT NULL,
    UNIQUE (patient_id, blob_sha256_hex), -- Idempotent SHA-256 deduplication per patient
    UNIQUE (patient_id, document_id),     -- Composite key target for child clinical tables
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT
) STRICT;

CREATE INDEX IF NOT EXISTS ix_clinical_documents_patient_time
    ON clinical_documents(patient_id, specimen_or_exam_at_utc DESC, ingested_at_utc DESC);

-- 4. Anthropometrics & vitals time-series (typed columns for zero-join clinical math)
CREATE TABLE IF NOT EXISTS anthropometrics_timeseries (
    measurement_id         TEXT    NOT NULL PRIMARY KEY
                           CHECK (length(measurement_id) = 36 AND measurement_id = lower(measurement_id)),
    patient_id             TEXT    NOT NULL,
    measured_at_utc        TEXT    NOT NULL,
    weight_kg              REAL    CHECK (weight_kg IS NULL OR (weight_kg >= 0.3 AND weight_kg <= 450.0)),
    height_cm              REAL    CHECK (height_cm IS NULL OR (height_cm >= 20.0 AND height_cm <= 260.0)),
    -- Crucial for WHO <24m recumbent length vs >=24m standing stature Z-scores
    height_method          TEXT    CHECK (height_method IS NULL OR height_method IN ('standing_stature', 'recumbent_length')),
    bmi_kg_m2              REAL    CHECK (bmi_kg_m2 IS NULL OR (bmi_kg_m2 >= 5.0 AND bmi_kg_m2 <= 150.0)),
    head_circumference_cm  REAL    CHECK (head_circumference_cm IS NULL OR (head_circumference_cm >= 15.0 AND head_circumference_cm <= 75.0)),
    waist_cm               REAL    CHECK (waist_cm IS NULL OR (waist_cm >= 20.0 AND waist_cm <= 250.0)),
    systolic_bp_mmhg       INTEGER CHECK (systolic_bp_mmhg IS NULL OR (systolic_bp_mmhg >= 35 AND systolic_bp_mmhg <= 300)),
    diastolic_bp_mmhg      INTEGER CHECK (diastolic_bp_mmhg IS NULL OR (diastolic_bp_mmhg >= 15 AND diastolic_bp_mmhg <= 200)),
    heart_rate_bpm         INTEGER CHECK (heart_rate_bpm IS NULL OR (heart_rate_bpm >= 20 AND heart_rate_bpm <= 300)),
    source_kind            TEXT    NOT NULL DEFAULT 'user_reported'
                           CHECK (source_kind IN ('user_reported', 'clinical_document')),
    source_document_id     TEXT,
    notes                  TEXT,
    recorded_at_utc        TEXT    NOT NULL,
    -- At least one physiological metric must be present
    CHECK (
        weight_kg IS NOT NULL
        OR height_cm IS NOT NULL
        OR head_circumference_cm IS NOT NULL
        OR waist_cm IS NOT NULL
        OR systolic_bp_mmhg IS NOT NULL
        OR heart_rate_bpm IS NOT NULL
    ),
    -- Blood pressure pair integrity
    CHECK (
        (systolic_bp_mmhg IS NULL AND diastolic_bp_mmhg IS NULL)
        OR (systolic_bp_mmhg IS NOT NULL AND diastolic_bp_mmhg IS NOT NULL AND systolic_bp_mmhg > diastolic_bp_mmhg)
    ),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
    FOREIGN KEY (patient_id, source_document_id)
        REFERENCES clinical_documents(patient_id, document_id) ON DELETE RESTRICT
) STRICT;

CREATE INDEX IF NOT EXISTS ix_anthro_patient_measured
    ON anthropometrics_timeseries(patient_id, measured_at_utc DESC);

CREATE INDEX IF NOT EXISTS ix_anthro_patient_height_lookup
    ON anthropometrics_timeseries(patient_id, measured_at_utc DESC)
    WHERE height_cm IS NOT NULL;

CREATE INDEX IF NOT EXISTS ix_anthro_patient_weight_lookup
    ON anthropometrics_timeseries(patient_id, measured_at_utc DESC)
    WHERE weight_kg IS NOT NULL;

-- 5. Laboratory observations (LOINC + canonical UCUM + deterministic range provenance)
CREATE TABLE IF NOT EXISTS lab_observations (
    observation_id             TEXT NOT NULL PRIMARY KEY
                               CHECK (length(observation_id) = 36 AND observation_id = lower(observation_id)),
    patient_id                 TEXT NOT NULL,
    document_id                TEXT,
    specimen_collected_at_utc  TEXT NOT NULL,
    specimen_time_precision    TEXT NOT NULL DEFAULT 'exact_timestamp'
                               CHECK (specimen_time_precision IN ('exact_timestamp', 'date_only')),
    loinc_code                 TEXT
                               CHECK (loinc_code IS NULL OR loinc_code GLOB '[0-9]*-[0-9]'),
    loinc_mapping_status       TEXT NOT NULL
                               CHECK (loinc_mapping_status IN ('canonical', 'provisional', 'unmapped_local')),
    canonical_analyte_name_en  TEXT,
    raw_analyte_name           TEXT NOT NULL CHECK (length(trim(raw_analyte_name)) > 0),
    specimen_matrix            TEXT NOT NULL DEFAULT 'serum_or_plasma'
                               CHECK (specimen_matrix IN (
                                   'serum_or_plasma',
                                   'whole_blood',
                                   'venous_blood',
                                   'capillary_blood',
                                   'urine_spot',
                                   'urine_24h',
                                   'stool',
                                   'saliva',
                                   'csf',
                                   'swab',
                                   'other'
                               )),
    fasting_status             TEXT NOT NULL DEFAULT 'unknown'
                               CHECK (fasting_status IN ('fasting', 'non_fasting', 'unknown')),
    assay_methodology          TEXT
                               CHECK (assay_methodology IS NULL OR assay_methodology IN (
                                   'immunoassay',
                                   'lc_ms_ms',
                                   'enzymatic',
                                   'jaffe_creatinine',
                                   'ion_selective_electrode',
                                   'flow_cytometry',
                                   'pcr_naat',
                                   'other'
                               )),
    value_comparator           TEXT DEFAULT '='
                               CHECK (value_comparator IS NULL OR value_comparator IN ('=', '<', '<=', '>', '>=')),
    numeric_value_raw          REAL,
    raw_unit                   TEXT,
    numeric_value_canonical    REAL,
    canonical_ucum_unit        TEXT, -- Case-sensitive UCUM string, e.g. 'umol/L', 'U/L', '10*9/L', 'g/L'
    qualitative_value          TEXT,
    lab_ref_range_low          REAL, -- Converted to canonical_ucum_unit
    lab_ref_range_high         REAL, -- Converted to canonical_ucum_unit
    lab_ref_range_raw_text     TEXT, -- Verbatim printed interval/comment from PDF
    lab_printed_abnormal_flag  TEXT
                               CHECK (lab_printed_abnormal_flag IS NULL OR lab_printed_abnormal_flag IN ('N', 'L', 'LL', 'H', 'HH', 'A')),
    evaluated_abnormal_flag    TEXT NOT NULL
                               CHECK (evaluated_abnormal_flag IN ('N', 'L', 'LL', 'H', 'HH', 'A', 'INDETERMINATE')),
    effective_ref_range_low    REAL,
    effective_ref_range_high   REAL,
    ref_range_source           TEXT NOT NULL
                               CHECK (ref_range_source IN (
                                   'lab_printed',
                                   'pediatric_age_sex_fallback',
                                   'adult_sex_fallback',
                                   'qualitative_or_unbounded'
                               )),
    age_days_at_observation    INTEGER NOT NULL CHECK (age_days_at_observation >= 0),
    clinical_mode_at_obs       TEXT NOT NULL CHECK (clinical_mode_at_obs IN ('pediatric', 'adult')),
    extraction_confidence      REAL NOT NULL CHECK (extraction_confidence >= 0.0 AND extraction_confidence <= 1.0),
    created_at_utc             TEXT NOT NULL,
    CHECK (
        (numeric_value_canonical IS NOT NULL AND canonical_ucum_unit IS NOT NULL)
        OR qualitative_value IS NOT NULL
    ),
    CHECK (
        lab_ref_range_low IS NULL
        OR lab_ref_range_high IS NULL
        OR lab_ref_range_low <= lab_ref_range_high
    ),
    CHECK (
        effective_ref_range_low IS NULL
        OR effective_ref_range_high IS NULL
        OR effective_ref_range_low <= effective_ref_range_high
    ),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
    FOREIGN KEY (patient_id, document_id)
        REFERENCES clinical_documents(patient_id, document_id) ON DELETE RESTRICT
) STRICT;

-- Primary longitudinal query index: single-analyte trajectory for one patient
CREATE INDEX IF NOT EXISTS ix_lab_obs_patient_loinc_time
    ON lab_observations(patient_id, loinc_code, canonical_ucum_unit, specimen_collected_at_utc ASC)
    WHERE loinc_code IS NOT NULL;

-- Panel / specimen timestamp grouping (for paired HOMA-IR, Non-HDL-C, FIB-4, eGFR)
CREATE INDEX IF NOT EXISTS ix_lab_obs_patient_specimen_time
    ON lab_observations(patient_id, specimen_collected_at_utc DESC);

CREATE INDEX IF NOT EXISTS ix_lab_obs_document
    ON lab_observations(patient_id, document_id)
    WHERE document_id IS NOT NULL;

-- 6. Medications & supplements (RxNorm, active window, washout window, lab-interference tags)
CREATE TABLE IF NOT EXISTS medications_and_supplements (
    regimen_id                 TEXT    NOT NULL PRIMARY KEY
                               CHECK (length(regimen_id) = 36 AND regimen_id = lower(regimen_id)),
    patient_id                 TEXT    NOT NULL,
    item_category              TEXT    NOT NULL
                               CHECK (item_category IN (
                                   'prescription_medication',
                                   'otc_medication',
                                   'supplement',
                                   'herbal',
                                   'biologic_or_vaccine'
                               )),
    rxnorm_rxcui               TEXT
                               CHECK (rxnorm_rxcui IS NULL OR (length(rxnorm_rxcui) >= 1 AND rxnorm_rxcui NOT GLOB '*[^0-9]*')),
    unii_or_atc_code           TEXT, -- Fallback ontology identifier for non-RxNorm supplements/European formulations
    canonical_name_en          TEXT    NOT NULL CHECK (length(trim(canonical_name_en)) > 0),
    raw_display_name           TEXT    NOT NULL CHECK (length(trim(raw_display_name)) > 0),
    single_dose_amount         REAL    CHECK (single_dose_amount IS NULL OR single_dose_amount > 0.0),
    dose_ucum_unit             TEXT,   -- e.g. 'mg', 'ug', '[iU]', 'mL'
    concentration_mg_per_ml    REAL    CHECK (concentration_mg_per_ml IS NULL OR concentration_mg_per_ml > 0.0),
    administration_route       TEXT    NOT NULL DEFAULT 'oral'
                               CHECK (administration_route IN (
                                   'oral', 'sublingual', 'topical', 'inhaled', 'nasal',
                                   'ophthalmic', 'otic', 'rectal', 'subcutaneous',
                                   'intramuscular', 'intravenous', 'transdermal', 'other'
                               )),
    schedule_code              TEXT    NOT NULL
                               CHECK (schedule_code IN (
                                   'QD', 'BID', 'TID', 'QID', 'Q4H', 'Q6H', 'Q8H', 'Q12H',
                                   'QOD', 'WEEKLY', 'MONTHLY', 'PRN', 'ONCE', 'CUSTOM'
                               )),
    doses_per_day_typical      REAL    CHECK (doses_per_day_typical IS NULL OR (doses_per_day_typical > 0.0 AND doses_per_day_typical <= 24.0)),
    schedule_notes_raw         TEXT,
    active_from_utc            TEXT    NOT NULL,
    active_until_utc           TEXT,   -- NULL = currently active regimen
    last_dose_at_utc           TEXT,
    washout_half_life_hours    REAL    CHECK (washout_half_life_hours IS NULL OR washout_half_life_hours > 0.0),
    washout_window_hours       REAL    NOT NULL DEFAULT 0.0
                               CHECK (washout_window_hours >= 0.0),
    -- Materialized UTC timestamp (= coalesce(last_dose_at_utc, active_until_utc) + washout_window_hours);
    -- NULL when regimen is still active (meaning interference/exposure remains active indefinitely until stopped).
    washout_until_utc          TEXT,
    -- Structured assay-interference descriptors (e.g. Biotin streptavidin-biotin immunoassay interference)
    lab_interference_tags_json TEXT    NOT NULL DEFAULT '[]'
                               CHECK (json_valid(lab_interference_tags_json) AND json_type(lab_interference_tags_json) = 'array'),
    source_document_id         TEXT,
    created_at_utc             TEXT    NOT NULL,
    updated_at_utc             TEXT    NOT NULL,
    UNIQUE (patient_id, regimen_id),
    CHECK (active_until_utc IS NULL OR active_until_utc >= active_from_utc),
    CHECK (washout_until_utc IS NULL OR active_until_utc IS NULL OR washout_until_utc >= active_until_utc),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
    FOREIGN KEY (patient_id, source_document_id)
        REFERENCES clinical_documents(patient_id, document_id) ON DELETE RESTRICT
) STRICT;

CREATE INDEX IF NOT EXISTS ix_meds_patient_timeline
    ON medications_and_supplements(patient_id, active_from_utc, washout_until_utc);

-- 7. Dietary & environmental exposures (enables deterministic diet -> symptom & diet -> lab correlation)
CREATE TABLE IF NOT EXISTS dietary_and_trigger_exposures (
    exposure_id             TEXT NOT NULL PRIMARY KEY
                            CHECK (length(exposure_id) = 36 AND exposure_id = lower(exposure_id)),
    patient_id              TEXT NOT NULL,
    occurred_at_utc         TEXT NOT NULL,
    exposure_category       TEXT NOT NULL
                            CHECK (exposure_category IN ('meal_or_food', 'allergen_suspect', 'hydration', 'exercise', 'illness_fever', 'other')),
    canonical_tags_json     TEXT NOT NULL DEFAULT '[]'
                            CHECK (json_valid(canonical_tags_json) AND json_type(canonical_tags_json) = 'array'),
    raw_description         TEXT NOT NULL CHECK (length(trim(raw_description)) > 0),
    recorded_at_utc         TEXT NOT NULL,
    UNIQUE (patient_id, exposure_id),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT
) STRICT;

CREATE INDEX IF NOT EXISTS ix_exposures_patient_time
    ON dietary_and_trigger_exposures(patient_id, occurred_at_utc DESC);

-- 8. Symptom episodes (timeline-indexed for diet / supplement / lab correlation queries)
CREATE TABLE IF NOT EXISTS symptom_episodes (
    episode_id               TEXT    NOT NULL PRIMARY KEY
                             CHECK (length(episode_id) = 36 AND episode_id = lower(episode_id)),
    patient_id               TEXT    NOT NULL,
    symptom_canonical_en     TEXT    NOT NULL CHECK (length(trim(symptom_canonical_en)) > 0),
    symptom_raw_text         TEXT    NOT NULL CHECK (length(trim(symptom_raw_text)) > 0),
    body_system              TEXT    NOT NULL
                             CHECK (body_system IN (
                                 'gastrointestinal', 'dermatologic', 'neurologic', 'respiratory',
                                 'cardiovascular', 'musculoskeletal', 'constitutional',
                                 'endocrine_metabolic', 'genitourinary', 'ent_ophthalmic',
                                 'behavioral_sleep', 'other'
                             )),
    severity_1_to_10         INTEGER CHECK (severity_1_to_10 IS NULL OR (severity_1_to_10 BETWEEN 1 AND 10)),
    onset_at_utc             TEXT    NOT NULL,
    resolved_at_utc          TEXT,   -- NULL = ongoing episode
    red_flag_screened        INTEGER NOT NULL DEFAULT 0 CHECK (red_flag_screened IN (0, 1)),
    context_tags_json        TEXT    NOT NULL DEFAULT '[]'
                             CHECK (json_valid(context_tags_json) AND json_type(context_tags_json) = 'array'),
    linked_regimen_id        TEXT,
    linked_exposure_id       TEXT,
    notes                    TEXT,
    recorded_at_utc          TEXT    NOT NULL,
    CHECK (resolved_at_utc IS NULL OR resolved_at_utc >= onset_at_utc),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
    FOREIGN KEY (patient_id, linked_regimen_id)
        REFERENCES medications_and_supplements(patient_id, regimen_id) ON DELETE SET NULL,
    FOREIGN KEY (patient_id, linked_exposure_id)
        REFERENCES dietary_and_trigger_exposures(patient_id, exposure_id) ON DELETE SET NULL
) STRICT;

CREATE INDEX IF NOT EXISTS ix_symptom_episodes_patient_onset
    ON symptom_episodes(patient_id, onset_at_utc DESC);

CREATE INDEX IF NOT EXISTS ix_symptom_episodes_patient_system
    ON symptom_episodes(patient_id, body_system, onset_at_utc DESC);

-- 9. Purpose-Isolated Copilot sessions (`(PatientId, SessionPurpose) -> CopilotSessionId`)
--    Enforces `UNIQUE (patient_id, session_purpose)` across all rows so Clinical (`'clinical'`) and
--    Personal Trainer (`'personal_trainer'`) sessions NEVER share conversation memory or duplicate bindings.
--    When a patient crosses the 18th-birthday boundary (`pediatric -> adult`), rotation updates `copilot_session_id`,
--    `previous_copilot_session_id`, `clinical_mode_snapshot`, and `rotated_at_utc` atomically in-place on the
--    existing `(patient_id, session_purpose)` row while keeping `session_state = 'active'`.
CREATE TABLE IF NOT EXISTS copilot_sessions (
    session_binding_id          TEXT NOT NULL PRIMARY KEY
                                CHECK (length(session_binding_id) = 36 AND session_binding_id = lower(session_binding_id)),
    patient_id                  TEXT NOT NULL,
    session_purpose             TEXT NOT NULL DEFAULT 'clinical'
                                CHECK (session_purpose IN ('clinical', 'personal_trainer')),
    copilot_session_id          TEXT NOT NULL UNIQUE
                                CHECK (length(trim(copilot_session_id)) > 0),
    previous_copilot_session_id TEXT
                                CHECK (previous_copilot_session_id IS NULL OR length(trim(previous_copilot_session_id)) > 0),
    session_state               TEXT NOT NULL DEFAULT 'active'
                                CHECK (session_state IN ('active', 'closed')),
    clinical_mode_snapshot      TEXT NOT NULL
                                CHECK (clinical_mode_snapshot IN ('pediatric', 'adult')),
    last_user_language_tag      TEXT NOT NULL DEFAULT 'en',
    created_at_utc              TEXT NOT NULL,
    last_turn_at_utc            TEXT NOT NULL,
    rotated_at_utc              TEXT,
    closed_at_utc               TEXT,
    UNIQUE (patient_id, session_purpose),
    CHECK (
        (session_state = 'active' AND closed_at_utc IS NULL)
        OR (session_state = 'closed' AND closed_at_utc IS NOT NULL)
    ),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE CASCADE
) STRICT;

-- 10. Personal Trainer goals (ADR-009 & ADR-010; writable via ITrainerPatientScope)
CREATE TABLE IF NOT EXISTS training_goals (
    goal_id                  TEXT    NOT NULL PRIMARY KEY
                             CHECK (length(goal_id) = 36 AND goal_id = lower(goal_id)),
    patient_id               TEXT    NOT NULL,
    goal_type                TEXT    NOT NULL
                             CHECK (goal_type IN (
                                 'hypertrophy',
                                 'weight_gain_hypertrophy',
                                 'strength',
                                 'fat_loss',
                                 'body_recomposition',
                                 'endurance',
                                 'rehab_mobility',
                                 'general_fitness'
                             )),
    target_summary           TEXT    NOT NULL
                             CHECK (length(trim(target_summary)) > 0),
    target_weight_kg         REAL    CHECK (target_weight_kg IS NULL OR (target_weight_kg > 0.0 AND target_weight_kg <= 450.0)),
    days_per_week            INTEGER NOT NULL CHECK (days_per_week BETWEEN 1 AND 7),
    session_minutes          INTEGER NOT NULL CHECK (session_minutes BETWEEN 15 AND 240),
    available_equipment_json TEXT    NOT NULL DEFAULT '[]'
                             CHECK (json_valid(available_equipment_json) AND json_type(available_equipment_json) = 'array'),
    status                   TEXT    NOT NULL DEFAULT 'active'
                             CHECK (status IN ('active', 'achieved', 'archived')),
    created_at_utc           TEXT    NOT NULL,
    updated_at_utc           TEXT    NOT NULL,
    UNIQUE (patient_id, goal_id), -- Composite key target for training_routines
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT
) STRICT;

CREATE INDEX IF NOT EXISTS ix_training_goals_patient_status
    ON training_goals(patient_id, status, updated_at_utc DESC);

-- 11. Prescribed Personal Trainer routines (ADR-009; proves diary freshness & medical constraint snapshot)
--     Activating a newly prescribed routine atomically transitions any prior 'active' routine for that patient_id to 'superseded'.
CREATE TABLE IF NOT EXISTS training_routines (
    routine_id                        TEXT    NOT NULL PRIMARY KEY
                                      CHECK (length(routine_id) = 36 AND routine_id = lower(routine_id)),
    patient_id                        TEXT    NOT NULL,
    goal_id                           TEXT    NOT NULL,
    title                             TEXT    NOT NULL
                                      CHECK (length(trim(title)) BETWEEN 1 AND 200),
    -- Deterministic UTC watermark proving GetTrainingDiaryAnalysis ran across all diary history up through this timestamp
    based_on_diary_through_utc        TEXT    NOT NULL,
    analyzed_session_count            INTEGER NOT NULL CHECK (analyzed_session_count >= 0),
    medical_constraints_snapshot_json TEXT    NOT NULL
                                      CHECK (
                                          json_valid(medical_constraints_snapshot_json)
                                          AND json_type(medical_constraints_snapshot_json) = 'object'
                                      ),
    prescribed_plan_json              TEXT    NOT NULL
                                      CHECK (
                                          json_valid(prescribed_plan_json)
                                          AND json_type(prescribed_plan_json) = 'object'
                                      ),
    status                            TEXT    NOT NULL DEFAULT 'active'
                                      CHECK (status IN ('active', 'superseded', 'archived')),
    created_at_utc                    TEXT    NOT NULL,
    UNIQUE (patient_id, routine_id), -- Composite key target for workout_sessions
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
    FOREIGN KEY (patient_id, goal_id)
        REFERENCES training_goals(patient_id, goal_id) ON DELETE RESTRICT
) STRICT;

CREATE UNIQUE INDEX IF NOT EXISTS ux_training_routines_single_active
    ON training_routines(patient_id)
    WHERE status = 'active';

CREATE INDEX IF NOT EXISTS ix_training_routines_patient_created
    ON training_routines(patient_id, created_at_utc DESC);

-- 12. Logged workout sessions (ADR-009 training diary header; links optionally to active/historical routine_id)
CREATE TABLE IF NOT EXISTS workout_sessions (
    workout_session_id  TEXT    NOT NULL PRIMARY KEY
                        CHECK (length(workout_session_id) = 36 AND workout_session_id = lower(workout_session_id)),
    patient_id          TEXT    NOT NULL,
    routine_id          TEXT,
    performed_at_utc    TEXT    NOT NULL,
    duration_minutes    INTEGER CHECK (duration_minutes IS NULL OR (duration_minutes BETWEEN 1 AND 720)),
    perceived_readiness INTEGER CHECK (perceived_readiness IS NULL OR (perceived_readiness BETWEEN 1 AND 10)),
    session_rpe         INTEGER CHECK (session_rpe IS NULL OR (session_rpe BETWEEN 1 AND 10)),
    bodyweight_kg       REAL    CHECK (bodyweight_kg IS NULL OR (bodyweight_kg >= 0.3 AND bodyweight_kg <= 450.0)),
    raw_user_feedback   TEXT    NOT NULL
                        CHECK (length(trim(raw_user_feedback)) > 0),
    notes               TEXT,
    created_at_utc      TEXT    NOT NULL,
    UNIQUE (patient_id, workout_session_id), -- Composite key target blocking cross-patient set attachment
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
    FOREIGN KEY (patient_id, routine_id)
        REFERENCES training_routines(patient_id, routine_id) ON DELETE RESTRICT
) STRICT;

-- Primary rolling-window index (7d/28d ACWR, weekly volume spikes, adherence, diary freshness watermark)
CREATE INDEX IF NOT EXISTS ix_workout_sessions_patient_performed
    ON workout_sessions(patient_id, performed_at_utc DESC);

CREATE INDEX IF NOT EXISTS ix_workout_sessions_patient_routine
    ON workout_sessions(patient_id, routine_id, performed_at_utc DESC)
    WHERE routine_id IS NOT NULL;

-- 13. Normalized workout sets (ADR-009 & ADR-010; composite FK prevents cross-patient set attachment)
--     Note on SQLite STRICT vs C# decimal: SQLite STRICT tables require REAL affinity for fractional columns (`load_kg`, `rpe`, `distance_meters`),
--     while AiMedical.Storage converts at the repository boundary to exact C# `decimal` (never exposing `double` in Domain/ClinicalEngine DTOs).
CREATE TABLE IF NOT EXISTS workout_sets (
    workout_set_id        TEXT    NOT NULL PRIMARY KEY
                          CHECK (length(workout_set_id) = 36 AND workout_set_id = lower(workout_set_id)),
    workout_session_id    TEXT    NOT NULL,
    patient_id            TEXT    NOT NULL,
    set_order             INTEGER NOT NULL CHECK (set_order >= 1),
    exercise_code         TEXT    NOT NULL
                          CHECK (
                              length(exercise_code) BETWEEN 2 AND 80
                              AND exercise_code GLOB '[a-z0-9_]*'
                              AND exercise_code NOT GLOB '_*'
                              AND exercise_code NOT GLOB '*_'
                          ), -- Canonical snake_case slug, e.g. 'romanian_deadlift'
    exercise_display_name TEXT    NOT NULL
                          CHECK (length(trim(exercise_display_name)) > 0),
    movement_pattern      TEXT    NOT NULL
                          CHECK (movement_pattern IN (
                              'hinge',
                              'squat',
                              'horizontal_push',
                              'horizontal_pull',
                              'vertical_push',
                              'vertical_pull',
                              'lunge_single_leg',
                              'carry',
                              'core',
                              'isolation',
                              'cardio',
                              'mobility'
                          )), -- Canonical slug: always 'hinge' (never 'hip_hinge')
    is_unilateral         INTEGER NOT NULL DEFAULT 0
                          CHECK (is_unilateral IN (0, 1)),
    reps                  INTEGER NOT NULL CHECK (reps >= 0 AND reps <= 1000),
    load_kg               REAL    CHECK (load_kg IS NULL OR (load_kg >= 0.0 AND load_kg <= 1000.0)), -- NULL for unweighted bodyweight; mapped to decimal? in C#
    duration_seconds      INTEGER CHECK (duration_seconds IS NULL OR (duration_seconds > 0 AND duration_seconds <= 86400)),
    distance_meters       REAL    CHECK (distance_meters IS NULL OR (distance_meters > 0.0 AND distance_meters <= 250000.0)),
    rir                   INTEGER CHECK (rir IS NULL OR (rir BETWEEN 0 AND 10)),
    rpe                   REAL    CHECK (rpe IS NULL OR (rpe >= 1.0 AND rpe <= 10.0)), -- Mapped to decimal? in C#
    pain_flag             INTEGER NOT NULL DEFAULT 0
                          CHECK (pain_flag IN (0, 1)),
    pain_location         TEXT NULL,
    pain_severity         INTEGER NULL
                          CHECK (pain_severity IS NULL OR pain_severity BETWEEN 1 AND 10),
    pain_notes            TEXT NULL,
    UNIQUE (workout_session_id, set_order),
    -- Non-degenerate work guard: every set records positive reps, duration, or distance
    CHECK (reps > 0 OR duration_seconds IS NOT NULL OR distance_meters IS NOT NULL),
    FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT,
    FOREIGN KEY (patient_id, workout_session_id)
        REFERENCES workout_sessions(patient_id, workout_session_id) ON DELETE CASCADE
) STRICT;

-- Fast per-exercise progression & last-N exposure lookup
CREATE INDEX IF NOT EXISTS ix_workout_sets_patient_exercise_session
    ON workout_sets(patient_id, exercise_code, is_unilateral, workout_session_id, set_order);

-- Fast rolling-window session -> sets join for 7d/28d tonnage & hard-set aggregation
CREATE INDEX IF NOT EXISTS ix_workout_sets_patient_session_order
    ON workout_sets(patient_id, workout_session_id, set_order);

-- Movement-pattern volume distribution & substitution balance
CREATE INDEX IF NOT EXISTS ix_workout_sets_patient_pattern_session
    ON workout_sets(patient_id, movement_pattern, workout_session_id);

-- Partial index for O(1) pain-flag regression alert scans
CREATE INDEX IF NOT EXISTS ix_workout_sets_patient_pain
    ON workout_sets(patient_id, exercise_code, movement_pattern, workout_session_id)
    WHERE pain_flag = 1;

-- 14. Unified Timeline View for Diet / Supplement / Symptom / Workout / Lab Correlation
--     Including workout_sessions allows the Clinical Lab Analyst to correlate heavy eccentric exercise
--     with transient 48-96h AST/ALT/CK elevations or musculoskeletal symptom onset while keeping clinical tables read-only to the trainer.
CREATE VIEW IF NOT EXISTS v_patient_clinical_timeline AS
SELECT
    patient_id,
    specimen_collected_at_utc AS event_at_utc,
    specimen_collected_at_utc AS window_end_utc,
    'lab_observation'         AS event_kind,
    observation_id            AS entity_id,
    coalesce(canonical_analyte_name_en, raw_analyte_name) AS summary_en,
    evaluated_abnormal_flag   AS qualifier
FROM lab_observations
UNION ALL
SELECT
    patient_id,
    active_from_utc           AS event_at_utc,
    washout_until_utc         AS window_end_utc,
    item_category             AS event_kind,
    regimen_id                AS entity_id,
    canonical_name_en         AS summary_en,
    schedule_code             AS qualifier
FROM medications_and_supplements
UNION ALL
SELECT
    patient_id,
    occurred_at_utc           AS event_at_utc,
    occurred_at_utc           AS window_end_utc,
    'diet_or_trigger'         AS event_kind,
    exposure_id               AS entity_id,
    raw_description           AS summary_en,
    exposure_category         AS qualifier
FROM dietary_and_trigger_exposures
UNION ALL
SELECT
    patient_id,
    onset_at_utc              AS event_at_utc,
    resolved_at_utc           AS window_end_utc,
    'symptom_episode'         AS event_kind,
    episode_id                AS entity_id,
    symptom_canonical_en      AS summary_en,
    body_system               AS qualifier
FROM symptom_episodes
UNION ALL
SELECT
    patient_id,
    performed_at_utc          AS event_at_utc,
    performed_at_utc          AS window_end_utc,
    'workout_session'         AS event_kind,
    workout_session_id        AS entity_id,
    raw_user_feedback         AS summary_en,
    CASE
        WHEN session_rpe IS NOT NULL THEN 'rpe_' || CAST(session_rpe AS TEXT)
        ELSE 'logged'
    END                       AS qualifier
FROM workout_sessions;
```

#### Structured JSON Column Contracts & Query Patterns

1. **`medications_and_supplements.lab_interference_tags_json`** (Biotin & Assay Interference Schema):
   ```json
   [
     {
       "mechanism": "streptavidin_biotin_immunoassay",
       "affected_loinc_codes": ["3016-3", "3024-7", "3051-0", "10839-9", "1989-3", "2857-1"],
       "direction_by_loinc": {
         "3016-3": "falsely_decreased_sandwich_assay",
         "3024-7": "falsely_increased_competitive_assay",
         "10839-9": "falsely_decreased_sandwich_assay"
       },
       "threshold_daily_dose_mg": 1.0,
       "recommended_washout_hours": 72
     }
   ]
   ```
   **Deterministic Active/Washout Interference Query (executed when evaluating any specimen drawn at `:specimen_utc`):**
   ```sql
   SELECT
       m.regimen_id,
       m.canonical_name_en,
       m.rxnorm_rxcui,
       m.single_dose_amount,
       m.dose_ucum_unit,
       m.active_from_utc,
       m.active_until_utc,
       m.washout_until_utc,
       m.lab_interference_tags_json
   FROM medications_and_supplements AS m
   WHERE m.patient_id = :patient_id
     AND m.active_from_utc <= :specimen_utc
     AND (m.washout_until_utc IS NULL OR m.washout_until_utc >= :specimen_utc)
     AND json_array_length(m.lab_interference_tags_json) > 0;
   ```

2. **Diet / Supplement / Symptom Lag-Window Correlation Query (e.g., exposures/new supplements preceding symptom onset within 72 hours):**
   ```sql
   SELECT
       s.episode_id,
       s.symptom_canonical_en,
       s.onset_at_utc,
       s.severity_1_to_10,
       e.exposure_id,
       e.exposure_category,
       e.occurred_at_utc AS trigger_at_utc,
       round((julianday(s.onset_at_utc) - julianday(e.occurred_at_utc)) * 24.0, 2) AS lag_hours
   FROM symptom_episodes AS s
   LEFT JOIN dietary_and_trigger_exposures AS e
       ON e.patient_id = s.patient_id
      AND e.occurred_at_utc <= s.onset_at_utc
      AND julianday(s.onset_at_utc) - julianday(e.occurred_at_utc) <= 3.0
   WHERE s.patient_id = :patient_id
     AND s.onset_at_utc BETWEEN :window_start_utc AND :window_end_utc
   ORDER BY s.onset_at_utc DESC, lag_hours ASC;
   ```

3. **`training_routines.medical_constraints_snapshot_json` & `prescribed_plan_json` Contracts (ADR-009 & ADR-010):**
   - `training_goals.available_equipment_json`: Array of canonical equipment slugs (e.g., `["barbell", "squat_rack", "adjustable_bench", "dumbbells_2_to_32kg", "pull_up_bar", "resistance_bands"]`).
   - `training_routines.medical_constraints_snapshot_json`: Immutable point-in-time read-only safety context captured from `ITrainerPatientScope.GetReadOnlyMedicalTrainingProfileAsync` at routine creation time (`movement_pattern` always uses canonical slugs such as `'hinge'`, never `'hip_hinge'`):
     ```json
     {
       "captured_at_utc": "2026-11-30T13:16:57.055Z",
       "clinical_mode": "adult",
       "age_completed_years": 34,
       "pediatric_guardrails_active": false,
       "chronic_conditions": ["lumbar_disc_protrusion_l4_l5"],
       "active_musculoskeletal_episodes": [
         {
           "episode_id": "01937c8a-4f10-7b22-9a11-0242ac120004",
           "symptom_canonical_en": "Right anterior shoulder impingement discomfort",
           "severity_1_to_10": 4,
           "onset_at_utc": "2026-11-18T09:00:00.000Z"
         }
       ],
       "recent_pain_flagged_exercises": [
         {
           "exercise_code": "barbell_overhead_press",
           "movement_pattern": "vertical_push",
           "pain_location": "right_anterior_shoulder",
           "pain_severity": 4,
           "last_pain_at_utc": "2026-11-22T17:30:00.000Z"
         }
       ],
       "latest_anthropometrics": {
         "measured_at_utc": "2026-11-28T07:30:00.000Z",
         "weight_kg": 82.4,
         "height_cm": 180.0,
         "bmi_kg_m2": 25.43
       },
       "exercise_relevant_medications": [],
       "exercise_relevant_lab_flags": []
     }
     ```
   - `training_routines.based_on_diary_through_utc`: Stores `coalesce(max(workout_sessions.performed_at_utc), :analysis_executed_at_utc)` returned by `GetTrainingDiaryAnalysisAsync`, proving freshness of diary review prior to routine persistence (even on day-0 cold start when `analyzed_session_count = 0`).

4. **Per-Exercise Last-$N$ Exposures & Rolling 28-Day Workload Query (`workout_sets` $\bowtie$ `workout_sessions`):**
   ```sql
   WITH recent_exposures AS (
       SELECT DISTINCT
           ws.workout_session_id,
           ws.performed_at_utc,
           ws.perceived_readiness,
           ws.session_rpe
       FROM workout_sessions AS ws
       INNER JOIN workout_sets AS wset
           ON wset.patient_id = ws.patient_id
          AND wset.workout_session_id = ws.workout_session_id
       WHERE ws.patient_id = :patient_id
         AND wset.exercise_code = :exercise_code
         AND wset.is_unilateral = :is_unilateral
       ORDER BY ws.performed_at_utc DESC
       LIMIT :last_n_exposures
   )
   SELECT
       re.workout_session_id,
       re.performed_at_utc,
       re.perceived_readiness,
       re.session_rpe,
       wset.workout_set_id,
       wset.set_order,
       wset.exercise_code,
       wset.movement_pattern,
       wset.is_unilateral,
       wset.reps,
       wset.load_kg,
       wset.duration_seconds,
       wset.distance_meters,
       wset.rir,
       wset.rpe,
       wset.pain_flag,
       wset.pain_location,
       wset.pain_severity,
       wset.pain_notes
   FROM recent_exposures AS re
   INNER JOIN workout_sets AS wset
       ON wset.patient_id = :patient_id
      AND wset.workout_session_id = re.workout_session_id
      AND wset.exercise_code = :exercise_code
      AND wset.is_unilateral = :is_unilateral
   ORDER BY re.performed_at_utc ASC, wset.set_order ASC;
   ```

---

## 2. Dependants, Purpose-Isolated Topics & Pediatric Clinical Mode

### 2.1 Deterministic `(telegram_chat_id, message_thread_id) -> (user_id, patient_id, topic_purpose)` Isolation Rules

Every inbound Telegram update passes through a **fail-closed** context resolver before any vault connection or `Microsoft.Copilot.SDK` session is touched:

1. **Private-Chat Gate & Silent Group-Leak Invite Burn (ADR-007):**
   - Reject any update where `Chat.Type != ChatType.Private` with **zero outbound chat reply** (strict zero-oracle silent drop).
   - If a message in a non-private chat (`Group`, `Supergroup`, or `Channel`) contains `/start <token>`, `AiMedical.Bot.Host` computes the 32-byte `SHA256(ASCII(token))` digest, compares it against unconsumed `control.db.onboarding_invites.token_sha256` rows using `CryptographicOperations.FixedTimeEquals` without early-exit, and—if matched—atomically burns that invite (`invite_state = 'revoked_leaked_in_group'`, `revocation_reason = 'revoked_leaked_in_group'`, `revoked_at_utc = now`), records `'invite_revoked_leaked_in_group'` (`outcome = 'denied'`) in `security_audit_events`, and emits **zero** Telegram reply.
2. **Allowlist & Account Lifecycle Gate (`control.db`):**
   - Query `telegram_bindings` joined with `accounts` for `(telegram_user_id, telegram_chat_id) WHERE is_active = 1`.
   - Unbound chats are silently ignored (except valid `/start <token>` redemption in a `private` chat verified via `CryptographicOperations.FixedTimeEquals` against 32-byte `onboarding_invites.token_sha256`) and logged to `security_audit_events` (`unauthorized_update_dropped`, rate-limited).
   - Accounts in `status IN ('suspended', 'revoked')` are silently dropped. Accounts in `status = 'pending_onboarding'` that have bound `(telegram_user_id, telegram_chat_id)` may execute **only** the deterministic initial onboarding wizard until the primary `self` row (`date_of_birth` `NOT NULL`, `sex_at_birth` `NOT NULL`) is inserted into `medical.db.patients` and `accounts.status` transitions to `'active'`.
3. **Thread Normalization:**
   - `Message.MessageThreadId is null` (General topic / non-threaded private message) $\rightarrow$ `normalized_thread_id = 0` (reserved exclusively for primary `self` clinical chat; `topic_purpose` is strictly `'clinical'`).
   - `Message.MessageThreadId > 0` (Telegram Bot API 9.4 Private-Chat Forum Topic) $\rightarrow$ `normalized_thread_id = Message.MessageThreadId.Value` (`topic_purpose` is `'clinical'` for household dependants or `'personal_trainer'` for dedicated trainer topics).
4. **Strict Topic Route & Purpose Resolution (`control.db.topic_patient_routes` — Single Source of Truth):**
   - Query `control.db.topic_patient_routes` (the sole routing table; never duplicated in `medical.db`) for `(telegram_chat_id, normalized_thread_id) WHERE route_status = 'active'`, yielding `(user_id, patient_id, topic_purpose)`.
   - Primary `self` clinical chat always uses `message_thread_id = 0` (`topic_purpose = 'clinical'`). `/trainer start` **always** creates (or focuses) a dedicated Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`, titled `🏋️ Personal Trainer — <PatientName>`) in the same private bot chat—**even for `self`**—and binds `(user_id, patient_id, topic_purpose = 'personal_trainer')` under `UNIQUE (user_id, patient_id, topic_purpose)`.
   - **Fail-Closed Unmapped Topic Rule:** If `normalized_thread_id > 0` has **no** active row in `topic_patient_routes` (for example, the user manually created a Telegram topic in the client UI instead of using `/dependant add` or `/trainer start`), the bot **MUST NOT** fall back to `normalized_thread_id = 0` (`self`). It logs `unmapped_topic_blocked`, halts execution, and renders an inline prompt asking the user to bind the topic to a new or existing `(patient_id, topic_purpose)` route.
5. **Server-Injected Purpose-Segregated Scopes (`IPatientClinicalScope` vs `ITrainerPatientScope`):**
   - When `topic_purpose == 'clinical'`: Hydration from `{DataRoot}/users/{user_id}/medical.db` yields an immutable `PatientExecutionScope` implementing `IPatientClinicalScope` (`UserId`, `PatientId`, `TelegramChatId`, `MessageThreadId`, `DateOfBirth`, `SexAtBirth`, `ClinicalMode`, `DetectedTurnLanguage`).
   - When `topic_purpose == 'personal_trainer'`: Hydration yields an immutable `TrainerExecutionScope` implementing `ITrainerPatientScope` (ADR-009 & ADR-010). Through `ITrainerPatientScope`, trainer `AIFunction` tools possess **read-only** access to clinical safety context (`chronic_conditions_json`, `known_allergies_json`, musculoskeletal/cardiopulmonary `symptom_episodes`, `anthropometrics_timeseries`, exercise-relevant `lab_observations` and `medications_and_supplements`, and `ExactClinicalAge`) and **zero write or blob methods** against any clinical table or blob store—writes are physically restricted to `training_goals`, `training_routines`, `workout_sessions`, and `workout_sets`. Clinical PDF/image uploads posted in a `'personal_trainer'` Topic are **never** ingested, staged, or stored to disk from the trainer thread; the bot refuses trainer ingestion and directs the user (in their detected turn language) to upload clinical documents in that patient's Clinical Topic (`message_thread_id = 0` for `self`, or the dependant's `'clinical'` Forum Topic).
   - **`user_id` and `patient_id` are never exposed as LLM-callable tool parameters** in either scope, eliminating prompt-injection cross-patient IDOR.
6. **Purpose-Isolated `CopilotSession` Binding (`UNIQUE (patient_id, session_purpose)`):**
   - `medical.db.copilot_sessions` enforces `UNIQUE (patient_id, session_purpose)` (`session_purpose IN ('clinical', 'personal_trainer')`), guaranteeing that a patient's clinical specialist conversation and Personal Trainer coaching conversation **never share session state, conversation memory, or duplicate binding rows**.
   - If a patient crosses the 18th-birthday boundary (`clinical_mode_snapshot == 'pediatric'` while current mode is `'adult'`), the matching `(patient_id, session_purpose)` row is atomically rotated in-place (`previous_copilot_session_id = copilot_session_id`, `copilot_session_id = <new_id>`, `clinical_mode_snapshot = 'adult'`, `session_state = 'active'`, `rotated_at_utc = now`) so system prompts and pediatric/adult guardrails switch cleanly without losing SQLite longitudinal clinical or workout history.

---

### 2.2 PDF Identity Verification Guard (Pre-Commit Mismatch Protection)

Parents routinely download lab PDFs for themselves and multiple children onto the same phone and accidentally upload a child's report into the parent's `self` topic (or vice versa). No uploaded PDF is written to `clinical_documents` or `lab_observations` until it passes the **PDF Identity Verification Guard**.

#### Step 1 — Encrypted Intake, Header Extraction & Normalization
1. Stream raw upload bytes from Telegram HTTPS into bounded memory (`<= 20 MiB`), compute `blob_sha256_hex` over the plaintext bytes, generate a lowercase UUIDv7 `blob_id`, and immediately encrypt to `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` using `AesGcm` (`AES-256-GCM`, 256-bit HKDF-derived `K_blob(user_id)`, 96-bit CSPRNG nonce, 128-bit authentication tag, AEAD AAD binding `"{user_id}:{blob_id}:{blob_sha256_hex}"`). Unencrypted `.pdf` bytes are **never** written to disk.
2. Extract structured header metadata `(ExtractedPatientName, ExtractedDobRaw, DetectedLanguageTag)` alongside candidate observations in memory, then zero the plaintext document buffer (`CryptographicOperations.ZeroMemory`).
   - **National ID Ephemeral Redaction Rule:** In regions such as Czechia/Slovakia where lab reports print a birth number (*rodné číslo*) encoding `YYMMDD`, the parser may derive `DateOnly` in memory **only** when an explicit DOB field is absent, and **MUST immediately discard/redact** the national ID string—never persisting it to `document_intake_staging`, `clinical_documents`, logs, or audit tables (ADR-006).
3. **Multilingual Name Canonicalization (`PatientNameMatcher`):**
   - Normalize Unicode to `FormKD`, strip combining diacritical marks (`Nováková` $\rightarrow$ `novakova`), apply deterministic Cyrillic-to-Latin transliteration (`Петров Лев` $\rightarrow$ `petrov lev`), lowercase, and split on non-letter boundaries.
   - Strip honorifics/labels (`pan`, `paní`, `dítě`, `ing.`, `mudr.`) and compare token sets order-independently (`{"jan", "novak"}` == `{"novak", "jan"}`), handling Slavic feminine surname suffixes (`-ová` / `-ая`) and patronymics via token-subset + Jaro-Winkler similarity ($\ge 0.90$).
4. **DOB Parsing:** Parse unambiguous ISO `YYYY-MM-DD`, European `DD.MM.YYYY` (`cs`, `ru`, `de`), or `MM/DD/YYYY` (`en-US`, disambiguated when day $> 12$ or via `DetectedLanguageTag`).

#### Step 2 — Deterministic 5-Branch Decision Matrix (Hard DOB Mismatch Block)

Compare `(ExtractedName, ExtractedDob)` first against the active Topic's `patients` row (`ActivePatient`), and on mismatch scan all other active rows in `medical.db.patients` (`HouseholdPatients`). Per **ADR-007**, whenever an extracted `DateOfBirth` conflicts with `ActivePatient.DateOfBirth`, an `"Import Anyway"` override into `ActivePatient` is **strictly forbidden**—only `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]` may be offered:

| Branch | Condition | DB & Encrypted Blob Action | Bot UX & Audit |
|---|---|---|---|
| **1. Verified Match** | `ExtractedDob == ActivePatient.DateOfBirth` **AND** `NameSimilarity(ExtractedName, ActivePatient) >= 0.90` (or matches `verified_name_aliases_json`) | Retain encrypted blob at `blobs/{blob_id}.enc`; commit `clinical_documents` + `lab_observations` in one atomic SQLite `IMMEDIATE` transaction. | Audit `pdf_identity_verified`; proceed directly to clinical analysis. |
| **2. Household Sibling / Parent Mismatch** | Mismatches `ActivePatient`, **AND** matches another `CandidatePatient` in `medical.db.patients` (e.g., child's report uploaded in parent's topic, or adult report in child's topic) | **Hard block commit to `ActivePatient`.** Insert row in `document_intake_staging` referencing `blobs/{blob_id}.enc` (`sibling_or_self_match`, `suggested_patient_id = CandidatePatient.PatientId`). Never allow `"Import Anyway"` into `ActivePatient`. | Audit `pdf_identity_quarantined`; show localized warning + inline buttons: `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`. Routing commits `blobs/{blob_id}.enc` under `CandidatePatient.PatientId` and posts the analysis inside `CandidatePatient`'s Topic thread. |
| **3. Unknown-Person DOB Mismatch** | `ExtractedDob != null` **AND** `ExtractedDob != ActivePatient.DateOfBirth` **AND** matches no household patient | **Hard block commit.** Insert row in `document_intake_staging` referencing `blobs/{blob_id}.enc` (`dob_mismatch_unknown_person`). **`"Import Anyway"` override into `ActivePatient` is strictly disallowed.** | Audit `pdf_identity_quarantined`; offer only `[Create New Dependant Profile]` or `[Discard Upload]` (unlinking `blobs/{blob_id}.enc` on discard or TTL expiry). |
| **4. Same DOB, Unrecognized Name Variant** | `ExtractedDob == ActivePatient.DateOfBirth`, but name similarity $< 0.90$ (e.g., married/maiden surname change or severe OCR distortion) | **Quarantine before commit** in `document_intake_staging` referencing `blobs/{blob_id}.enc` (`name_variant_same_dob`). | Prompt `[Confirm Alias for <ActivePatient.DisplayName>]` or `[Discard Upload]`. Confirmation appends normalized tokens to `verified_name_aliases_json` and promotes `blobs/{blob_id}.enc` to `clinical_documents` atomically. |
| **5. Missing Header Identity** | Cropped lab photo/PDF with neither name nor DOB (`ExtractedDob == null && ExtractedName == null`) | **Quarantine before commit** in `document_intake_staging` referencing `blobs/{blob_id}.enc` (`missing_header_identity`). | Prompt `[Confirm for <ActivePatient.DisplayName> (DOB: YYYY-MM-DD)]`, `[Route to Matching Dependant Topic]`, or `[Discard Upload]`. |

---

### 2.3 Deterministic Pediatric vs Adult Switching (`AiMedical.ClinicalEngine`)

#### 2.3.1 Dual-Clock Age Resolution (`ObservationAge` vs `CurrentPatientAge`)

`BannedApiAnalyzers` (ADR-006 / ADR-007) prohibits `DateTime.Now`, `DateTime.UtcNow`, `DateTime.Today`, `DateTimeOffset.Now`, and `DateTimeOffset.UtcNow`. `PatientAgeCalculator` computes exact chronological age deterministically from `DateOnly dateOfBirth` and an explicit `DateTimeOffset referenceTimestamp`:

- **`age_at_observation` (`ObservationAge`):** Computed using `specimen_collected_at_utc` (for labs) or `measured_at_utc` (for anthropometrics). **Mandatory** for historical lab reference-range evaluation, eGFR equation selection, FIB-4 age gating, and BMI-for-age Z-scores. Uploading a 5-year-old archive PDF for a patient who is 19 today evaluates that historical specimen using the patient's age **on the day blood was drawn** (`14y` $\rightarrow$ Pediatric mode).
- **`current_age` (`CurrentPatientAge`):** Computed using `timeProvider.GetUtcNow()`. **Mandatory** for active `mg/kg` medication dosing bounds, active symptom triage, and current preventive screening intervals.

```csharp
namespace AiMedical.Domain.Chronology;

public enum ClinicalMode { Pediatric, Adult }

public enum PediatricSubstage
{
    NotApplicable = 0,
    Neonate_0_To_28d,
    Infant_29d_To_12m,
    Toddler_1_To_3y,
    Preschool_3_To_6y,
    SchoolAge_6_To_12y,
    Adolescent_12_To_18y
}

public readonly record struct ExactClinicalAge(
    int TotalDays,
    int CompletedYears,
    int CompletedMonths,
    double FractionalYears,
    ClinicalMode Mode,              // CompletedYears < 18 ? Pediatric : Adult
    PediatricSubstage Substage);
```

- **Pediatric Cutoff:** `CompletedYears < 18` (`Mode == ClinicalMode.Pediatric`); `CompletedYears >= 18` (`Mode == ClinicalMode.Adult`). Exact birthday rollover uses calendar `(Year, Month, Day)` comparison (Feb 29 births roll over on Feb 28 in non-leap years per standard clinical convention).

---

#### 2.3.2 Reference-Range Resolution Hierarchy (`ReferenceRangeResolver`)

For every numeric `lab_observations` row, `ReferenceRangeResolver` resolves `(EffectiveLow, EffectiveHigh, RefRangeSource, EvaluatedAbnormalFlag, Warnings)` in strict deterministic order:

1. **Priority 1 — Lab-Printed Interval (`ref_range_source = 'lab_printed'`):**
   - If `lab_ref_range_low` and/or `lab_ref_range_high` are present and unit-converted into `canonical_ucum_unit`, they take precedence because immunoassays and enzymatic reagents carry instrument-specific calibration.
   - **Adult-Default-on-Child Interval Validation:** When `Mode == ClinicalMode.Pediatric` and the lab-printed interval matches the adult catalog interval within $\pm 5\%$ while diverging $> 35\%$ from the CALIPER pediatric age/sex upper or lower bound (a known failure mode of outpatient LIS templates), `ReferenceRangeResolver` keeps `lab_printed` as `EffectiveRange` **and** attaches a deterministic structured warning `SuspectedAdultReferenceRangeOnPediatricSpecimen` containing the age/sex pediatric interval so the Lab Analyst surfaces both transparently.
2. **Priority 2 — Age- & Sex-Stratified Fallback Catalog (`pediatric_age_sex_fallback` / `adult_sex_fallback`):**
   - When a PDF omits reference bounds (common in discharge summaries, GP letters, or point-of-care printouts), `ReferenceIntervalCatalog` performs an exact interval lookup keyed by `(LoincCode, CanonicalUcumUnit, SexAtBirth, AgeDaysAtObservation)` backed by **CALIPER** pediatric intervals (`< 18y`) and harmonized adult intervals (`>= 18y`).
   - If `SexAtBirth` is `'unknown'` or `'intersex'` on a sex-dimorphic analyte, the resolver returns the conservative union `[min(Low_M, Low_F), max(High_M, High_F)]` for low/high screening plus an explicit `SexSpecificRangeAmbiguous` note so neither sex-specific abnormality is silently missed.

##### Representative Pediatric vs Adult Reference Interval Divergences (Illustrative Catalog Slice)

| Analyte (LOINC) | Canonical UCUM | Pediatric Interval Example (CALIPER-aligned) | Adult Interval (`>= 18y`) | Clinical Consequence of Missing Pediatric Stratification |
|---|---|---|---|---|
| **Alkaline Phosphatase — ALP** (`6768-6`) | `U/L` | `1–9y`: `142–335`<br>`10–14y (M, growth spurt)`: `116–468`<br>`10–14y (F)`: `105–420` | `M`: `40–129`<br>`F`: `35–104` | Osteoblastic bone growth physiologically elevates ALP 3–4x adult upper limit; adult ranges trigger false hepatobiliary/bone-metastasis alarm. |
| **Lymphocytes Absolute** (`731-0`) | `10*9/L` | `1–12m`: `3.0–9.5`<br>`1–5y`: `1.5–7.0`<br>`6–11y`: `1.5–4.5` | `1.0–4.0` | Physiological infant/toddler lymphocytosis misclassified as lymphoproliferative or acute viral abnormality. |
| **Creatinine, Serum/Plasma** (`2160-0`) | `umol/L` | `1–2y`: `15–37`<br>`3–5y`: `21–43`<br>`6–11y`: `28–57` | `M`: `62–106`<br>`F`: `44–80` | **Critical false-normal hazard:** `70 umol/L` (`0.79 mg/dL`) looks "normal" against an adult female range but represents ~50% loss of GFR in a 4-year-old child. |
| **Phosphate, Inorganic** (`2777-1`) | `mmol/L` | `1–11y`: `1.20–1.85` | `0.81–1.45` | Growing children maintain higher serum phosphate for bone mineralization; adult range falsely flags hyperphosphatemia. |

---

### 2.4 Deterministic C# Calculators in `AiMedical.ClinicalEngine`

`AiMedical.ClinicalEngine` has **zero dependency** on `Microsoft.Copilot.SDK`, `Microsoft.Extensions.AI`, `HttpClient`, or `AiMedical.Storage` (enforced via `NetArchTest` per ADR-006). Every calculator is a pure static/stateless deterministic service returning a discriminated result contract:

```csharp
namespace AiMedical.ClinicalEngine.Contracts;

public enum CalculationStatus
{
    Computed,
    NotApplicableForAge,
    InsufficientOrStaleInputs,
    InvalidSpecimenCondition,
    CensoredInequalityInput
}

public sealed record CalculationOutcome<T>(
    CalculationStatus Status,
    T? Value,
    string? GuardCode,
    string? ClinicalCaveatCode,
    IReadOnlyDictionary<string, string> AuditInputs);
```

#### 2.4.1 Unit Canonicalization Factors (Exact Deterministic Constants)

| Analyte | Canonical SI / UCUM | Conventional Unit | Exact Conversion |
|---|---|---|---|
| Serum Creatinine (`2160-0`) | `umol/L` | `mg/dL` | $\text{mg/dL} = \text{umol/L} / 88.42$ |
| Glucose (`1558-6`, `2345-7`) | `mmol/L` | `mg/dL` | $\text{mg/dL} = \text{mmol/L} \times 18.016$ |
| Total / HDL / LDL / Non-HDL Cholesterol | `mmol/L` | `mg/dL` | $\text{mg/dL} = \text{mmol/L} \times 38.67$ |
| Triglycerides (`2571-8`) | `mmol/L` | `mg/dL` | $\text{mg/dL} = \text{mmol/L} \times 88.57$ |
| Fasting Insulin (`20448-7`) | `uIU/mL` (`mIU/L`) | `pmol/L` | $\text{uIU/mL} = \text{pmol/L} / 6.00$ |
| Enzymatic Catalytic Activity (ALP, ALT, AST) | `U/L` | `ukat/L` (Czech/Slovak PDFs!) | $\text{U/L} = \text{ukat/L} \times 60.0$ |

> **Czech/Slovak Lab Note:** Czech laboratories routinely report ALT, AST, ALP, and GGT in **`ukat/L` ($\mu\text{kat/L}$)** rather than `U/L` ($1\ \mu\text{kat/L} = 60\ \text{U/L}$). Converting `ukat/L` $\rightarrow$ `U/L` at ingestion is mandatory before FIB-4 or CALIPER ALP evaluation.

---

#### 2.4.2 Renal Function — Adult CKD-EPI (2021) vs Pediatric Bedside Schwartz eGFR

`RenalFunctionCalculator.ComputeEgfr(...)` switches strictly on `ObservationAge`:

1. **Adult Mode (`ObservationAge.CompletedYears >= 18`) — 2021 CKD-EPI Creatinine (Race-Free):**
   - Preconditions: `SexAtBirth in ('male', 'female')`, standardized `Scr_mg_dL > 0`, `value_comparator == '='`.
   - Constants:
     - Female: $\kappa = 0.7$, $\alpha = -0.241$, $\text{sexFactor} = 1.012$
     - Male: $\kappa = 0.9$, $\alpha = -0.302$, $\text{sexFactor} = 1.000$
   - Equation:
     $$\text{eGFR}_{\text{mL/min/1.73m}^2} = 142 \times \min\!\left(\frac{S_{\text{cr}}}{\kappa}, 1.0\right)^{\alpha} \times \max\!\left(\frac{S_{\text{cr}}}{\kappa}, 1.0\right)^{-1.200} \times 0.9938^{\text{Age}_{\text{years}}} \times \text{sexFactor}$$
2. **Pediatric Mode (`1 <= ObservationAge.CompletedYears < 18`) — CKiD Bedside Schwartz (2009):**
   - Preconditions: Nearest `height_cm` in `anthropometrics_timeseries` satisfying staleness bounds:
     - Age `1–11y`: $|\text{measured\_at\_utc} - \text{specimen\_collected\_at\_utc}| \le 90\text{ days}$
     - Age `12–17y`: $|\text{measured\_at\_utc} - \text{specimen\_collected\_at\_utc}| \le 180\text{ days}$
   - If no qualifying height exists, return `InsufficientOrStaleInputs` with `GuardCode = "RECENT_HEIGHT_REQUIRED_FOR_SCHWARTZ_EGFR"` (**never** fall back to adult CKD-EPI on a child).
   - Equation (IDMS-traceable enzymatic creatinine):
     $$\text{eGFR}_{\text{mL/min/1.73m}^2} = 0.413 \times \frac{\text{Height}_{\text{cm}}}{S_{\text{cr (mg/dL)}}} = 36.5 \times \frac{\text{Height}_{\text{cm}}}{S_{\text{cr (\mu mol/L)}}}$$
   - Caveat flag: If `assay_methodology == 'jaffe_creatinine'`, attach `ClinicalCaveatCode = "JAFFE_ASSAY_OVERESTIMATES_SCR_IN_PEDIATRICS"`.
3. **Infants `< 1 year` (`ObservationAge.CompletedYears == 0`):**
   - Returns `NotApplicableForAge` (`GuardCode = "INFANT_UNDER_1Y_REQUIRES_NEONATAL_SPECIALIST_GFR"`) because rapid postnatal glomerular maturation and maternal creatinine clearance invalidate the $k = 0.413$ constant.

---

#### 2.4.3 Anthropometrics — Pediatric BMI-for-Age Z-Score / Percentile vs Adult BMI

`AnthropometricsCalculator` computes raw $\text{BMI} = \text{Weight}_{\text{kg}} / (\text{Height}_{\text{cm}} / 100)^2$ for all ages $\ge 2\text{y}$ (and weight-for-recumbent-length Z-score for `< 24 months`), then branches by `ObservationAge`:

1. **Pediatric Mode (`24 months <= age < 18 years`):**
   - Looks up sex-specific $(L, M, S)$ parameters interpolated by exact `AgeInMonths` from embedded CDC (ages `24–215.99` months) / WHO (`0–23.99` months weight-for-length & BMI-for-age) LMS tables.
   - Computes Box-Cox Z-score:
     $$Z = \begin{cases} \dfrac{(\text{BMI} / M)^L - 1}{L \cdot S}, & |L| > 10^{-7} \\ \dfrac{\ln(\text{BMI} / M)}{S}, & |L| \le 10^{-7} \end{cases}$$
   - Converts $Z \rightarrow \text{Percentile} = 100 \times \Phi(Z)$ using a high-precision rational Chebyshev `erfc` implementation (for extreme obesity above the 97th percentile / $Z > 1.88$, also computes `% of the 95th percentile` per AAP 2023 Clinical Practice Guideline).
   - Pediatric classification: `< 5th` Underweight, `5th to < 85th` Healthy weight, `85th to < 95th` Overweight, `>= 95th` Obesity, `>= 120% of 95th percentile` (or $\ge 35\ \text{kg/m}^2$) Severe Obesity.
2. **Adult Mode (`ObservationAge.CompletedYears >= 18`):**
   - Standard adult WHO thresholds (`< 18.5`, `18.5–24.9`, `25.0–29.9`, `30.0–34.9`, `35.0–39.9`, `>= 40.0 kg/m²`), plus waist-to-height ratio ($\text{Waist}_{\text{cm}} / \text{Height}_{\text{cm}}$) when `waist_cm` is present.

---

#### 2.4.4 HOMA-IR (`GlycemicCalculator`)

- **Inputs:** Paired Fasting Plasma Glucose (LOINC `1558-6`, canonical `mmol/L`) and Fasting Serum Insulin (LOINC `20448-7`, canonical `uIU/mL`) sharing the same `specimen_collected_at_utc` ($\pm 30\text{ min}$).
- **Preconditions:**
  - Reject with `InvalidSpecimenCondition` (`"NON_FASTING_SPECIMEN_INVALID_FOR_HOMAIR"`) if either observation has `fasting_status == 'non_fasting'`.
  - Reject with `CensoredInequalityInput` if `value_comparator != '='` (e.g., haemolyzed or `< 2.0 uIU/mL` insulin).
  - If `fasting_status == 'unknown'`, compute with `ClinicalCaveatCode = "UNCONFIRMED_FASTING_STATE"`.
- **Equation:**
  $$\text{HOMA-IR} = \frac{\text{Glucose}_{\text{mmol/L}} \times \text{Insulin}_{\mu\text{U/mL}}}{22.5} = \frac{\text{Glucose}_{\text{mg/dL}} \times \text{Insulin}_{\mu\text{U/mL}}}{405}$$
- **Pediatric Guard:** When `ObservationAge.Mode == ClinicalMode.Pediatric`, attach `ClinicalCaveatCode = "PEDIATRIC_PUBERTAL_HOMAIR_SHIFT"` because physiological pubertal growth-hormone surge transiently raises HOMA-IR in Tanner stages II–IV (adult cutoffs such as `2.5` must not be applied directly to adolescents).

---

#### 2.4.5 Non-HDL Cholesterol (`LipidCalculator`)

- **Inputs:** Paired Total Cholesterol (LOINC `2093-3`) and HDL Cholesterol (LOINC `2085-9`) from the same specimen (`fasting` or `non_fasting` both valid).
- **Equation:**
  $$\text{Non-HDL-C}_{\text{mmol/L}} = \text{TC}_{\text{mmol/L}} - \text{HDL-C}_{\text{mmol/L}}$$
- **Guard:** If $\text{TC} \le \text{HDL-C}$, return `InvalidSpecimenCondition` (`"IMPLAUSIBLE_LIPID_PAIR_TC_LE_HDL"`).
- **Pediatric vs Adult Stratification:**
  - `ObservationAge < 18y` (NHLBI Pediatric Integrated Cardiovascular Guidelines): Acceptable `< 3.10 mmol/L` (`< 120 mg/dL`), Borderline-High `3.10–3.72 mmol/L` (`120–144 mg/dL`), High `>= 3.75 mmol/L` (`>= 145 mg/dL`).
  - `ObservationAge >= 18y`: Evaluated as atherogenic ApoB-surrogate residual cholesterol alongside ESC/EAS & ACC/AHA adult risk context.

---

#### 2.4.6 FIB-4 Index (`HepaticFibrosisCalculator` — Strict Adult-Only Guard)

- **Inputs:** `ObservationAge`, AST (`1920-8`, `U/L`), ALT (`1742-6`, `U/L`), Platelets (`777-3`, `10*9/L`) from the same specimen date ($\pm 7\text{ days}$ max for CBC vs CMP if drawn in same workup, flagged when not identical timestamp).
- **Hard Pediatric Block:**
  - If `ObservationAge.CompletedYears < 18`: **Immediately return** `CalculationOutcome(CalculationStatus.NotApplicableForAge, Value: null, GuardCode: "FIB4_CONTRAINDICATED_IN_PEDIATRICS")`. Age sits in the numerator of FIB-4 and pediatric liver fibrosis does not follow adult non-invasive FIB-4 cutoffs.
- **Adult Equation (`>= 18y`):**
  $$\text{FIB-4} = \frac{\text{Age}_{\text{years}} \times \text{AST}_{\text{U/L}}}{\text{Platelets}_{10^9\text{/L}} \times \sqrt{\text{ALT}_{\text{U/L}}}}$$
- **Adult Age Caveats:**
  - `18 <= Age < 35`: Attach `ClinicalCaveatCode = "FIB4_LOW_SENSITIVITY_UNDER_35Y"`.
  - `35 <= Age < 65`: Standard low-risk rule-out `< 1.30`, indeterminate `1.30–2.67`, high-risk `> 2.67`.
  - `Age >= 65`: Adjusted intermediate threshold (`< 2.00` low-risk rule-out, `2.00–2.67` indeterminate, `> 2.67` high-risk) to prevent age-driven false positives.

---

#### 2.4.7 Longitudinal Delta, Slope & Percent-Change (`LongitudinalTrendCalculator`)

Operates strictly on homogeneous series grouped by `(patient_id, loinc_code, canonical_ucum_unit, specimen_matrix)` ordered ascending by `specimen_collected_at_utc`:

1. **Comparability Guards:**
   - Never combine distinct `specimen_matrix` values (e.g., `'serum_or_plasma'` vs `'urine_spot'`) or distinct `loinc_code`s.
   - If either endpoint carries an inequality comparator (`<`, `<=`, `>`, `>=`), exact numeric `Delta`, `PercentChange`, and `OlsSlope` are suppressed (`CalculationStatus.CensoredInequalityInput`), returning directional bound metadata instead (e.g., `< 0.5` $\rightarrow$ `2.1 mg/L` reported as `Delta > +1.6 mg/L`).
2. **Deterministic Metrics (for $n \ge 2$ uncensored points $t_0 < t_1 < \dots < t_{n-1}$):**
   - $\Delta_{\text{prev}} = y_{n-1} - y_{n-2}$ and $\Delta_{\text{baseline}} = y_{n-1} - y_0$
   - $\%\Delta_{\text{prev}} = \frac{y_{n-1} - y_{n-2}}{y_{n-2}} \times 100$ (when $y_{n-2} > 0$)
   - $\text{Velocity}_{\text{per\_30d}} = \frac{y_{n-1} - y_{n-2}}{(t_{n-1} - t_{n-2})_{\text{days}}} \times 30.0$ (guarded by $\Delta t_{\text{days}} \ge 1.0$ to avoid intra-day diurnal blow-up)
   - **OLS Linear Slope ($n \ge 3$ points spanning $\ge 14$ days):**
     Let $x_i = (t_i - t_0)_{\text{days}}$:
     $$\beta_{\text{per\_day}} = \frac{\sum_{i=0}^{n-1} (x_i - \bar{x})(y_i - \bar{y})}{\sum_{i=0}^{n-1} (x_i - \bar{x})^2}, \qquad \beta_{\text{per\_year}} = \beta_{\text{per\_day}} \times 365.25$$

---

#### 2.4.8 Pediatric Weight-Based Dosing Bounds (`PediatricDosingBoundsEvaluator`)

`PediatricDosingBoundsEvaluator` is a **deterministic safety-ceiling & prescription/OTC verification guard** (never a de-novo prescriber). It checks user-logged or prescription-extracted doses in `medications_and_supplements` against curated pediatric `mg/kg` formulary envelopes using `CurrentPatientAge` (`timeProvider.GetUtcNow()`):

1. **Fresh Weight Precondition (`anthropometrics_timeseries`):**
   - Maximum allowed weight age by `CurrentPatientAge`:
     - Neonate (`0–28d`): $\le 14\text{ days}$
     - Infant (`29d–12m`): $\le 30\text{ days}$
     - Child (`1–5y`): $\le 90\text{ days}$
     - School-age / Adolescent (`6–17y`): $\le 180\text{ days}$
   - If the latest `weight_kg` is missing or older than the threshold, return `InsufficientOrStaleInputs` (`GuardCode = "CURRENT_WEIGHT_REQUIRED_FOR_PEDIATRIC_MG_KG_SAFETY"`).
2. **Mandatory Adult Ceiling Cap (Adolescent Overdose Prevention):**
   For a drug rule `(MinMgPerKgPerDose, MaxMgPerKgPerDose, MaxMgPerKgPerDay, AdultMaxSingleDoseMg, AdultMaxDailyDoseMg, MinIntervalHours)`:
   $$\text{AllowedSingleDoseMin}_{\text{mg}} = \min\!\left(W_{\text{kg}} \times d_{\text{min\_mg\_kg}}, \; D_{\text{adult\_max\_single\_mg}}\right)$$
   $$\text{AllowedSingleDoseMax}_{\text{mg}} = \min\!\left(W_{\text{kg}} \times d_{\text{max\_mg\_kg}}, \; D_{\text{adult\_max\_single\_mg}}\right)$$
   $$\text{AllowedDailyMax}_{\text{mg}} = \min\!\left(W_{\text{kg}} \times d_{\text{max\_daily\_mg\_kg}}, \; D_{\text{adult\_max\_daily\_mg}}\right)$$
   *Why this cap is non-negotiable:* At $15\ \text{mg/kg/dose}$ of paracetamol/acetaminophen, a $72\ \text{kg}$ 15-year-old would calculate to $1{,}080\ \text{mg}$ single dose ($4{,}320\ \text{mg/day}$ Q6H), exceeding the $1{,}000\ \text{mg}$ single / $4{,}000\ \text{mg}$ adult hepatotoxicity ceiling without the `Math.Min(..., AdultMax)` clamp.
3. **Liquid Suspension Concentration & Volume Verification:**
   - When `dose_ucum_unit == 'mL'` and `concentration_mg_per_ml` is recorded (e.g., pediatric ibuprofen `20 mg/mL` vs forte `40 mg/mL`), the evaluator deterministically converts:
     $$\text{DeliveredDose}_{\text{mg}} = \text{Volume}_{\text{mL}} \times \text{Concentration}_{\text{mg/mL}}$$
   - If `dose_ucum_unit == 'mL'` on an oral liquid **without** `concentration_mg_per_ml`, return `InsufficientOrStaleInputs` (`GuardCode = "LIQUID_CONCENTRATION_MG_PER_ML_REQUIRED"`) rather than assuming a concentration.
4. **Age & Organ Contraindication Guards:**
   - Evaluates hard age floors (e.g., ibuprofen contraindicated `< 6 months` / dehydration context; aspirin Reye-syndrome block `< 18y` in viral febrile illness; honey botulism block `< 12 months`) and cross-checks latest Bedside Schwartz eGFR when a renally cleared medication carries an eGFR adjustment threshold.

---

#### 2.4.9 Personal Trainer Progression, Workload & Youth Resistance-Training Guardrails (`TrainingAnalyticsCalculator`)

Per **ADR-009** and **ADR-010**, all strength, conditioning, workload-ratio, adherence, pain-regression, and pediatric youth resistance-training calculations run deterministically in C# inside `AiMedical.ClinicalEngine.Training.TrainingAnalyticsCalculator` (zero LLM arithmetic, zero `Storage` or `HttpClient` dependencies, anchored strictly to `TimeProvider`-supplied `asOfUtc`). Every externally facing workout and `TrainingAnalyticsCalculator` numeric value (`load_kg`, `tonnage_kg`, `e1rm_kg`, `rpe`, `acwr`, weekly deltas, adherence percentages) uses exact C# **`decimal`** (never `double`), rounded deterministically with `MidpointRounding.AwayFromZero`.

```csharp
namespace AiMedical.ClinicalEngine.Training;

public enum AcwrRiskZone
{
    InsufficientChronicHistory = 0,
    UndertrainingOrDeload,     // < 0.80m
    OptimalSweetSpot,          // 0.80m .. 1.30m
    ElevatedCautionZone,       // > 1.30m .. 1.50m
    HighInjuryRiskSpike        // > 1.50m
}

public enum ExerciseProgressionState
{
    InsufficientExposures = 0,
    ProgressiveOverloadAchieved,
    Maintaining,
    PlateauDetected,
    DeloadRecommended,
    PainLimitedRegression
}

public sealed record WorkoutSetCalculationInput(
    string WorkoutSetId,
    int SetOrder,
    string ExerciseCode,
    string MovementPattern,           // 'hinge' | 'squat' | 'horizontal_push' | 'horizontal_pull' | 'vertical_push' | 'vertical_pull' | 'lunge_single_leg' | 'carry' | 'core' | 'isolation' | 'cardio' | 'mobility'
    bool IsUnilateral,
    int Reps,
    decimal? LoadKg,
    int? DurationSeconds,
    decimal? DistanceMeters,
    int? Rir,
    decimal? Rpe,
    bool PainFlag,
    string? PainLocation,
    int? PainSeverity,                // 1..10 when present
    string? PainNotes);

public sealed record WorkoutSessionCalculationInput(
    string WorkoutSessionId,
    DateTimeOffset PerformedAtUtc,
    int? DurationMinutes,
    int? PerceivedReadiness,
    int? SessionRpe,
    decimal? BodyweightKg,
    IReadOnlyList<WorkoutSetCalculationInput> Sets);

public sealed record SetStrengthMetrics(
    string WorkoutSetId,
    decimal TonnageKg,                // Exact: reps * load_kg (0m when load_kg is null or <= 0m or reps == 0)
    decimal? EpleyE1RmKg,             // Computed ONLY for valid 1..12 rep domain with load_kg > 0m (and Age >= 18y)
    decimal? BrzyckiE1RmKg,           // Computed ONLY for valid 1..12 rep domain with load_kg > 0m (and Age >= 18y)
    decimal? ConsensusE1RmKg,         // Mean of Epley & Brzycki for 1..12 reps (exact load_kg at reps == 1)
    decimal? HighRepTopSetWorkKgReps, // Exact: reps * load_kg when reps > 12 (where e1RM is suppressed)
    string? DomainGuardCode);

public sealed record RollingWorkloadMetrics(
    decimal Acute7dTonnageKg,
    decimal Chronic28dWeeklyAvgTonnageKg,
    decimal? CoupledAcwr,
    decimal? UncoupledAcwr,
    decimal? WeekOverWeekDeltaPct,
    AcwrRiskZone RiskZone,
    bool WeeklyVolumeSpikeOver15Pct,
    bool IsPostDeloadRebound,
    IReadOnlyList<string> GuardCodes);

public sealed record ExerciseProgressionEvaluation(
    string ExerciseCode,
    bool IsUnilateral,
    ExerciseProgressionState State,
    decimal? LatestBestE1RmKg,
    decimal? PreviousBestE1RmKg,
    decimal LatestExposureTonnageKg,
    decimal? MeanWorkingRpe,
    int ExposureCount,
    IReadOnlyList<string> GuardCodes);

public sealed record AdherenceMetrics(
    int CompletedSessions,
    decimal PlannedSessions,
    decimal RawAdherencePct,
    decimal CappedAdherencePct,
    string AdherenceClassification);

public sealed record PainRegressionAlert(
    string ExerciseCode,
    string MovementPattern,
    string? PainLocation,
    int? MaxPainSeverity,
    decimal? LastPainFreeLoadKg,
    decimal? PainTriggerLoadKg,
    string AlertCode);

public sealed record PediatricTrainingEnvelope(
    bool IsPediatric,
    bool StructuredExternalLoadAllowed,
    bool OneRmOrSubSixRepMaxTestingAllowed, // Always false when IsPediatric == true
    int? MinimumTargetReps,                 // >= 8 (8..15 range) across all structured youth resistance training
    int? MaximumTargetReps,                 // 15 across structured youth resistance training
    decimal? MaxAllowedRpe,                 // <= 8.0m across all youth < 18y
    int? MinRequiredRir,                    // >= 2 across all youth < 18y
    decimal MaxWeeklyLoadIncrementPct,
    IReadOnlyList<string> GuardCodes);

public static class TrainingAnalyticsCalculator
{
    public static SetStrengthMetrics ComputeSetMetrics(WorkoutSetCalculationInput set, ExactClinicalAge currentAge);
    public static decimal ComputeSessionTonnage(IReadOnlyList<WorkoutSetCalculationInput> sets);
    public static RollingWorkloadMetrics ComputeRollingWorkload(IReadOnlyList<WorkoutSessionCalculationInput> sessions, DateTimeOffset asOfUtc);
    public static ExerciseProgressionEvaluation EvaluateExerciseProgression(IReadOnlyList<WorkoutSessionCalculationInput> recentExposures, ExactClinicalAge currentAge);
    public static AdherenceMetrics ComputeAdherence(IReadOnlyList<WorkoutSessionCalculationInput> sessions, int targetDaysPerWeek, DateTimeOffset windowStartUtc, DateTimeOffset windowEndUtc);
    public static IReadOnlyList<PainRegressionAlert> EvaluatePainRegressions(IReadOnlyList<WorkoutSessionCalculationInput> recentSessions);
    public static PediatricTrainingEnvelope ResolvePediatricEnvelope(ExactClinicalAge currentAge, string? activeGoalType);
}
```

1. **Set, Session & Weekly External Tonnage (`ComputeSessionTonnage`):**
   - **Set Tonnage (`decimal`):** For any `workout_sets` row $s$:
     $$V_{\text{set}}(s) = \begin{cases} \text{reps}_s \times \text{load\_kg}_s, & \text{load\_kg}_s \neq \text{null} \land \text{load\_kg}_s > 0\text{m} \land \text{reps}_s > 0 \\ 0\text{m}, & \text{otherwise (unweighted bodyweight, timed hold, or cardio)} \end{cases}$$
     *(Unweighted bodyweight movements track `TotalReps` and `WorkingSetCount` in parallel so calisthenics volume is never misclassified as zero work; `is_unilateral` partitions `(exercise_code, is_unilateral)` progression series so single-limb loads are never conflated with bilateral barbell loads.)*
   - **Session & Rolling Weekly Tonnage:**
     $$V_{\text{session}}(\sigma) = \sum_{s \in \sigma} V_{\text{set}}(s), \qquad V_{\text{week}}(T) = \sum_{\sigma :\, \text{performed\_at\_utc}(\sigma) \in (T - 7\text{d},\, T]} V_{\text{session}}(\sigma)$$

2. **Epley & Brzycki Estimated 1RM (`ComputeSetMetrics` — Strict `1..12` Rep Domain Cap & `< 18y` Guard):**
   - When `currentAge.CompletedYears < 18`, `EpleyE1RmKg`, `BrzyckiE1RmKg`, and `ConsensusE1RmKg` return `null` (`DomainGuardCode = "PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN"`).
   - For adults (`currentAge.CompletedYears >= 18`), requires `load_kg > 0m` and `reps >= 1`. Partitioned strictly by `reps` using `decimal` arithmetic:
     - **Single-Rep Lift (`reps == 1`):**
       $$\text{e1RM}_{\text{Epley}} = \text{load\_kg}, \qquad \text{e1RM}_{\text{Brzycki}} = \text{load\_kg}, \qquad \text{e1RM}_{\text{Consensus}} = \text{load\_kg}$$
       *(Avoids Epley's unphysical $+3.33\%$ artifact at `reps = 1`.)*
     - **Submaximal Valid `e1RM` Domain (`2 <= reps <= 12`):**
       $$\text{e1RM}_{\text{Epley}} = \text{load\_kg} \times \left(1\text{m} + \frac{\text{reps}}{30\text{m}}\right), \qquad \text{e1RM}_{\text{Brzycki}} = \text{load\_kg} \times \frac{36\text{m}}{37\text{m} - \text{reps}}$$
       $$\text{e1RM}_{\text{Consensus}} = \frac{\text{e1RM}_{\text{Epley}} + \text{e1RM}_{\text{Brzycki}}}{2\text{m}}$$
     - **High-Rep Domain (`reps > 12`):**
       - Both `EpleyE1RmKg` and `BrzyckiE1RmKg` return `null` with `DomainGuardCode = "E1RM_REP_DOMAIN_EXCEEDED_OVER_12_REPS"` (preventing hyperbolic divergence as $\text{reps} \to 37$).
       - Progression uses the **Raw Top-Set Work Metric** (`decimal`):
         $$W_{\text{top\_set}} = \text{reps} \times \text{load\_kg} \quad (\text{kg}\cdot\text{reps})$$
         alongside `(TopSetLoadKg, TopSetReps)`.

3. **Rolling 7-Day vs 28-Day Acute:Chronic Workload Ratio (`ACWR`) & `>15%` Weekly Volume-Spike Warning (`ComputeRollingWorkload`):**
   - Anchored at $T = \text{asOfUtc}$, define weekly buckets $W_k = (T - 7(k+1)\text{d},\; T - 7k\text{d}]$ for $k \in \{0, 1, 2, 3\}$, where acute load is $A_{7\text{d}} = W_0$ and 28-day chronic weekly average is $C_{28\text{d}} = \frac{1}{4\text{m}}(W_0 + W_1 + W_2 + W_3)$.
   - Evaluated across three parallel workload currencies (`decimal`): (a) external `TonnageKg`, (b) internal Foster session-RPE load $\text{sRPE}_{\text{AU}} = \sum (\text{duration\_minutes} \times \text{session\_rpe})$ (covering cardio/bodyweight/mixed sessions), and (c) `HardWorkingSetCount` (`rpe IS NULL OR rpe >= 6.0m`, globally and per `movement_pattern`).
   - **Cold-Start Guard:** Requires diary history spanning $> 14\text{ days}$ with $\ge 4$ logged sessions across $W_{0..3}$ and $\sum_{k=1}^{3} W_k > 0\text{m}$; otherwise returns `AcwrRiskZone.InsufficientChronicHistory` (`"INSUFFICIENT_CHRONIC_WORKLOAD_HISTORY_UNDER_14D"`), preventing the mathematical week-1 coupled artifact $W_0 / (W_0 / 4\text{m}) = 4.00\text{m}$.
   - **Exact Coupled & Uncoupled `ACWR` (`decimal`):**
     $$\text{ACWR}_{\text{coupled}} = \frac{W_0}{\frac{1}{4\text{m}}\sum_{k=0}^{3} W_k}, \qquad \text{ACWR}_{\text{uncoupled}} = \frac{W_0}{\frac{1}{3\text{m}}\sum_{k=1}^{3} W_k}$$
     Risk classification on $\text{ACWR}_{\text{coupled}}$: `< 0.80m` `UndertrainingOrDeload`, `0.80m..1.30m` `OptimalSweetSpot`, `> 1.30m..1.50m` `ElevatedCautionZone` (`"WORKLOAD_ACWR_CAUTION_OVER_1_30"`), `> 1.50m` `HighInjuryRiskSpike` (`"WORKLOAD_ACWR_DANGER_OVER_1_50"`).
   - **`>15%` Weekly Volume-Spike Warning:** Whenever $W_1 > 0\text{m}$ and week-over-week growth
     $$\Delta\%_{\text{WoW}} = \frac{W_0 - W_1}{W_1} \times 100\text{m} > 15.0\text{m}$$
     (evaluated on weekly tonnage, total hard sets, or per-`movement_pattern` hard sets), emits `"WEEKLY_VOLUME_SPIKE_OVER_15_PCT"` along with a boolean `IsPostDeloadRebound` flag ($W_1 < 0.70\text{m} \times \frac{W_2 + W_3}{2\text{m}}$ AND $W_0 \le 1.10\text{m} \times \frac{W_2 + W_3}{2\text{m}}$) so genuine unconditioned spikes are distinguished from returning to pre-deload baseline.

4. **Progressive Overload / Plateau / Deload Detection Across Last $N$ Exposures (`EvaluateExerciseProgression`):**
   - Evaluates the last $k \le N$ chronological exposures ($e_1, \dots, e_k$, default $N = 4$) for `(patient_id, exercise_code, is_unilateral)`. Each exposure $e_i$ resolves a deterministic `decimal` primary performance metric $P_i$: $\max \text{e1RM}_{\text{Consensus}}$ when best working set has `1..12` reps (adults), $\max (\text{reps} \times \text{load\_kg})$ when working sets have `reps > 12` (or youth `< 18y` external load), $\max \text{reps}$ for unweighted bodyweight, or $\max (\text{distance\_meters} ?? \text{duration\_seconds})$ for cardio/timed sets, paired with exposure tonnage $V_i$ and mean working RPE $\overline{\text{RPE}}_i$ (`decimal`, where $\text{implied RPE} = 10\text{m} - \text{rir}$ when only `rir` is logged):
     - **`PainLimitedRegression` (Priority 1):** Any set in $e_{k-1}$ or $e_k$ has `pain_flag == 1` $\rightarrow$ blocks load/volume increases on `exercise_code`.
     - **`InsufficientExposures`:** $k < 2$.
     - **`ProgressiveOverloadAchieved`:** $P_k > 1.005\text{m} \times \max_{1 \le i < k} P_i$ ($\ge +0.5\%$ gain), OR equal $P_k$ at $\overline{\text{RPE}}_k \le \overline{\text{RPE}}_{k-1} - 1.0\text{m}$, OR $V_k \ge 1.05\text{m} \times V_{k-1}$ at $\overline{\text{RPE}}_k \le \overline{\text{RPE}}_{k-1} + 0.5\text{m}$ with zero pain flags.
     - **`DeloadRecommended` ($k \ge 3$):** Triggered when $P_k < 0.95\text{m} \times P_{k-1}$ ($\ge 5\%$ performance regression) or 2 consecutive declines ($P_k < P_{k-1} < P_{k-2}$) under high fatigue ($\overline{\text{RPE}}_k \ge 8.5\text{m}$ or `session_rpe >= 9` or `perceived_readiness <= 4`), OR systemic fatigue across the diary (mean `perceived_readiness <= 4.5m` and mean `session_rpe >= 8.5m` across $\ge 3$ sessions in 14 days, $\ge 2$ `movement_pattern`s simultaneously plateaued/regressing, or `ACWR > 1.50m`). Prescribes a deterministic 30–50% working-set reduction and 10–15% intensity/RPE backoff.
     - **`PlateauDetected` ($k \ge 3$):** $P_k \le 1.005\text{m} \times \max_{1 \le i \le k-2} P_i$ across $\ge 3$ exposures while training near capacity ($\overline{\text{RPE}} \ge 8.0\text{m}$ or $\overline{\text{RIR}} \le 2$, or flat/declining tonnage when effort is unlogged).
     - **`Maintaining`:** Stable output within $\pm 2.5\%$ at submaximal effort ($\overline{\text{RPE}} < 8.0\text{m}$).

5. **Adherence Rate (`ComputeAdherence`):**
   - Against active `training_goals.days_per_week` ($D \in [1, 7]$) over an evaluation window $[t_a, t_b]$ of $\Delta d = \max((t_b - t_a)_{\text{days}}, 1\text{m})$:
     $$S_{\text{planned}} = D \times \frac{\Delta d}{7\text{m}}, \qquad \text{AdherencePct}_{\text{raw}} = \frac{S_{\text{completed}}}{S_{\text{planned}}} \times 100\text{m}, \qquad \text{AdherencePct}_{\text{capped}} = \min(100\text{m}, \text{AdherencePct}_{\text{raw}})$$
   - Classifies `< 50.0m` as `LowAdherence_ConsolidateFrequencyRecommended` (prompting schedule simplification, e.g., 2–3x/week full-body), `50.0m..<80.0m` as `ModerateAdherence`, `80.0m..110.0m` as `HighConsistentAdherence`, and `> 110.0m` (`raw`) as `UnplannedExtraFrequency`.

6. **Pain-Flag Regression Alerts (`EvaluatePainRegressions`):**
   - Scans `workout_sets WHERE pain_flag = 1` (`pain_location`, `pain_severity` `1..10`, `pain_notes`) over the rolling 28-day window and cross-references active `musculoskeletal` `symptom_episodes`:
     - **`AcuteExercisePainFlag`:** `pain_flag == 1` in the latest exposure of `exercise_code` $\rightarrow$ emits `"PAIN_FLAG_ACTIVE_EXERCISE_BLOCK"` and computes `decimal? LastPainFreeLoadKg` vs `decimal? PainTriggerLoadKg` alongside `pain_location` and `MaxPainSeverity`.
     - **`RecurrentMovementPatternPain`:** $\ge 2$ sessions in 28 days with `pain_flag == 1` within the same `movement_pattern` (or acute `pain_severity >= 7`) $\rightarrow$ emits `"RECURRENT_MOVEMENT_PATTERN_PAIN_ALERT"` requiring biomechanically unloaded/modified pattern substitution and surfacing a clinician-assessment advisory when persistent or severe.

7. **Pediatric Youth Resistance-Training Guardrails (`CurrentPatientAge.CompletedYears < 18` — ADR-010):**
   - Evaluated via `CurrentPatientAge` (`timeProvider.GetUtcNow()`) in `TrainingAnalyticsCalculator.ResolvePediatricEnvelope` and enforced deterministically on every `TrainingRoutineProposalDto` before presentation or persistence (aligned with AAP 2020, NSCA Youth Resistance Training guidelines, and **ADR-010**):
     - **Hard Prohibition of `1RM` & `< 6`-Rep Max Testing (`All Youth < 18y`):** `OneRmOrSubSixRepMaxTestingAllowed = false` (`GuardCode = "PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN"`). Prescribing `1RM` or `< 6`-rep max testing (`1..5` rep max sets), maximal single-effort lifts, concentric failure sets (`RPE > 8.0m` or `RIR < 2`), or loaded depth-jump shock plyometrics is **strictly prohibited** across all ages `< 18` to protect open epiphyseal growth plates and apophyseal insertions.
     - **Universal Youth Submaximal Prescription Floor (`reps >= 8` in `8..15` Range, `RPE <= 8.0m`, `RIR >= 2`):** Every structured youth resistance exercise (`7 <= CompletedYears <= 17`) MUST prescribe target working reps `>= 8` within the **`8..15` rep range** (`TargetRepsMin >= 8`, `TargetRepsMax <= 15`) and cap target effort at **`RPE <= 8.0m` (`RIR >= 2`)**:
       - `CompletedYears < 7`: `StructuredExternalLoadAllowed = false` (`"PEDIATRIC_UNDER_7Y_PLAY_AND_MOTOR_SKILLS_ONLY"`); external barbell/dumbbell prescriptions are rejected in favor of unstructured active play, balance, and bodyweight motor skills.
       - `7 <= CompletedYears <= 11` (Child): `StructuredExternalLoadAllowed = true`, `MinimumTargetReps = 10`, `MaximumTargetReps = 15` (`10..15` within `8..15`), `MaxAllowedRpe = 7.0m`, `MinRequiredRir = 3`, `MaxWeeklyLoadIncrementPct = 5.0m`, mandatory adult supervision & technique-first mastery.
       - `12 <= CompletedYears <= 14` (Early Adolescent / Peak Height Velocity window): `StructuredExternalLoadAllowed = true`, `MinimumTargetReps = 8`, `MaximumTargetReps = 15` (`8..15` range), `MaxAllowedRpe = 8.0m`, `MinRequiredRir = 2`, `MaxWeeklyLoadIncrementPct = 5.0m`; any `pain_flag == 1` at knee/calcaneal/lumbar apophyseal sites emits `"PEDIATRIC_APOPHYSEAL_GROWTH_PAIN_STOP"`.
       - `15 <= CompletedYears <= 17` (Late Adolescent): `StructuredExternalLoadAllowed = true`, `MinimumTargetReps = 8`, `MaximumTargetReps = 15` (`8..15` range), `MaxAllowedRpe = 8.0m`, `MinRequiredRir = 2`, `MaxWeeklyLoadIncrementPct = 7.5m` (prohibiting `1RM` or `< 6`-rep max testing and requiring prescribed `reps >= 8` and `RPE <= 8.0m` / `RIR >= 2`).
     - **Pediatric Body-Composition Guard:** When `Age < 18` and `goal_type IN ('fat_loss', 'body_recomposition')` (or aggressive mass targets under `'weight_gain_hypertrophy'`), blocks adult caloric-cut / rapid weight-manipulation prescriptions (`"PEDIATRIC_GROWTH_SAFE_BODY_COMPOSITION_GUARD"`), anchoring guidance to CDC/WHO BMI-for-age Z-scores and clinician-supervised growth-safe habits.

---

## 3. Architectural Boundary & Canonical Shared Domain Contracts

### 3.1 Shared `AiMedical.Domain` Contracts Consumed or Hydrated by This Layer

Per **ADR-007**, **ADR-008**, **ADR-009**, and **ADR-010**, `AiMedical.Domain` owns the canonical cross-assembly interfaces and DTO contracts so `AiMedical.Harness` never references `AiMedical.Storage` directly (`AiMedical.Bot.Host` wires `Storage` implementations to `Harness` consumers across all configured inference backends—Copilot subscription, OpenAI-compatible, and Azure AI Foundry):

- **`TopicPurpose` (`Clinical` | `PersonalTrainer`):** Canonical routing and session-isolation discriminator persisted in `control.db.topic_patient_routes.topic_purpose` and `medical.db.copilot_sessions.session_purpose` (`UNIQUE (patient_id, session_purpose)`).
- **`IPatientClinicalScope` / `PatientExecutionScope`:** Immutable server-injected clinical tenant and patient execution context (`UserId`, `PatientId`, `TelegramChatId`, `MessageThreadId`, `DateOfBirth`, `SexAtBirth`, `ClinicalMode`, `DetectedTurnLanguage`) resolved for `topic_purpose = 'clinical'` routes (`message_thread_id = 0` for `self`, `message_thread_id > 0` for dependants). Closed over by clinical `AIFunction` tools; never exposed in LLM tool parameter schemas.
- **`ITrainerPatientScope` / `TrainerExecutionScope` (ADR-009 & ADR-010):** Least-privilege Personal Trainer port interface (intentionally **does not** inherit from `IPatientClinicalScope`) resolved exclusively for dedicated `topic_purpose = 'personal_trainer'` Forum Topics (`message_thread_id > 0`). Exposes **read-only** clinical safety context and **write-scoped** training goal/diary/routine operations, with **zero** clinical write or blob methods:

  ```csharp
  namespace AiMedical.Domain.Training;

  // All entity Guid values use UUIDv7 (Guid.CreateVersion7()) persisted as lowercase 36-char "D" strings in SQLite STRICT tables.
  public interface ITrainerPatientScope
  {
      TrainerExecutionScope ExecutionScope { get; } // TopicPurpose == TopicPurpose.PersonalTrainer; MessageThreadId > 0

      // Training goals (training_goals)
      Task<TrainingGoalDto?> GetActiveTrainingGoalAsync(CancellationToken ct);
      Task<TrainingGoalDto> SetTrainingGoalAsync(SetTrainingGoalRequestDto request, CancellationToken ct);

      // Workout diary logging & inline [✏️ Edit Set] / [⚠️ Flag Pain] updates (workout_sessions + workout_sets; decimal math)
      Task<WorkoutSessionLoggedDto> LogWorkoutSessionAsync(LogWorkoutSessionRequestDto request, CancellationToken ct);
      Task<WorkoutSetUpdatedDto> UpdateWorkoutSetAsync(UpdateWorkoutSetRequestDto request, CancellationToken ct);

      // Mandatory pre-prescription analysis & read-only clinical safety projection (zero clinical write/blob methods)
      Task<TrainingDiaryAnalysisDto> GetTrainingDiaryAnalysisAsync(int lookbackDays, CancellationToken ct);
      Task<ReadOnlyMedicalTrainingProfileDto> GetReadOnlyMedicalTrainingProfileAsync(CancellationToken ct);

      // Validated routine persistence (training_routines; supersedes prior active routine atomically)
      Task<TrainingRoutineSavedDto> SaveTrainingRoutineAsync(
          TrainingRoutineProposalDto proposal,
          string medicalConstraintsSnapshotJson,
          CancellationToken ct);
  }

  public sealed record UpdateWorkoutSetRequestDto(
      Guid WorkoutSetId,
      int? Reps,
      decimal? LoadKg,
      int? DurationSeconds,
      decimal? DistanceMeters,
      int? Rir,
      decimal? Rpe,
      bool? PainFlag,
      string? PainLocation,
      int? PainSeverity, // 1..10 when present
      string? PainNotes);
  ```

- **`TrainingDiaryAnalysisDto` & `TrainingRoutineProposalDto` (ADR-009 & ADR-010):** Structured trainer contracts using exact `decimal` metrics (`load_kg`, `tonnage_kg`, `e1rm_kg`, `rpe`, `acwr`) and binding every proposed routine to deterministic `TrainingAnalyticsCalculator` outputs, read-only medical constraint notes, and exertional red-flag stop semantics, verified by `OnAgentStop` before user presentation or persistence:

  ```csharp
  namespace AiMedical.Domain.Training;

  public sealed record TrainingRoutineProposalDto(
      Guid RoutineId,                                          // UUIDv7 -> training_routines.routine_id
      Guid GoalId,                                             // UUIDv7 -> training_routines.goal_id
      string Title,
      DateTimeOffset BasedOnDiaryThroughUtc,                   // Must match in-turn GetTrainingDiaryAnalysisAsync watermark
      int AnalyzedSessionCount,                                // >= 0 sessions analyzed through BasedOnDiaryThroughUtc
      bool ExertionalRedFlagStopTriggered,                     // True on chest pain, syncope, acute tear/pop, radicular deficit -> 0 exercises prescribed
      string? ExertionalRedFlagEscalationMessage,              // Localized urgent stop-exertion & medical escalation message when triggered
      IReadOnlyList<string> AppliedMedicalConstraintNotes,     // Explicit injury, chronic-condition, lab/medication, or youth <18y accommodations
      IReadOnlyList<PrescribedWorkoutDayDto> WorkoutDays,      // Empty when ExertionalRedFlagStopTriggered == true
      IReadOnlyList<string> CalculationProvenanceIds,
      IReadOnlyList<EvidenceCitationDto> EvidenceCitations,
      string UserLanguageTag);

  public sealed record PrescribedWorkoutDayDto(
      int DayOrder,
      string DayTitleLocalized,
      IReadOnlyList<PrescribedExerciseDto> Exercises);

  public sealed record PrescribedExerciseDto(
      string ExerciseCode,
      string LocalizedDisplayName,
      string MovementPattern,                                  // 'hinge' | 'squat' | 'horizontal_push' | 'horizontal_pull' | 'vertical_push' | 'vertical_pull' | 'lunge_single_leg' | 'carry' | 'core' | 'isolation' | 'cardio' | 'mobility'
      int Sets,
      int TargetRepsMin,                                       // Youth <18y: >= 8 (8..15 range); 1RM / <6-rep max testing prohibited
      int TargetRepsMax,                                       // Youth <18y: <= 15
      decimal? TargetLoadKg,                                   // decimal (never double)
      decimal? TargetRpe,                                      // Youth <18y: <= 8.0m
      int? TargetRir,                                          // Youth <18y: >= 2
      int RestSeconds,
      string? CoachingAndSafetyCueLocalized);
  ```

- **`EvidenceChunk`:** Immutable provenance-hashed medical literature excerpt (`EvidenceSourceId`, `EvidenceChunkId`, `VerbatimText`, `ChunkSha256`) persisted via `AiMedical.Domain` grounding-cache port interfaces implemented in `AiMedical.Storage` (strictly zero PHI).
- **`GroundedClinicalAdviceDto`:** Strict `ResponseSchema` output contract binding every localized clinical statement to verified `medical.db` entity IDs (`observation_id`, `document_id`, `regimen_id`), deterministic `AiMedical.ClinicalEngine` `CalculationOutcome<T>` provenance IDs, and `EvidenceChunk` citations, alongside in-memory longitudinal chart specifications.
- **`EntailmentVerdictDto`:** Cross-model `OnAgentStop` safety and NLI verification contract (runnable across distinct `primary` and `verifier` providers configured per ADR-008) auditing `GroundedClinicalAdviceDto` and `TrainingRoutineProposalDto` claims against verbatim `medical.db` records, deterministic `AiMedical.ClinicalEngine` outputs, pediatric/medical guardrails, and cited `EvidenceChunk` excerpts before any response is sent to Telegram.

### 3.2 Clean Architecture Assembly DAG Summary (ADR-007, ADR-008, ADR-009 & ADR-010)

| Concern | Owning Project | Permitted Dependencies |
|---|---|---|
| UUIDv7 entity IDs, ontology value objects (`LoincCode`, `RxCui`, `UcumUnit`, `ExactClinicalAge`, `TopicPurpose`), repository/cache ports, and shared contracts (`IPatientClinicalScope`, `PatientExecutionScope`, `ITrainerPatientScope`, `TrainerExecutionScope`, `GroundedClinicalAdviceDto`, `TrainingDiaryAnalysisDto`, `TrainingRoutineProposalDto`, `EvidenceChunk`, `EntailmentVerdictDto`) | `AiMedical.Domain` | BCL only (`System.TimeProvider`; zero `Azure.Core`, `Azure.Identity`, `Storage`, or `Copilot` packages) |
| Reference intervals, unit converters, CKD-EPI / Schwartz, LMS Z-scores, HOMA-IR, Non-HDL-C, FIB-4, OLS trends, `mg/kg` bounds, and `decimal`-based `TrainingAnalyticsCalculator` (tonnage, `1..12` rep-capped Epley/Brzycki `e1RM`, 7d:28d `ACWR`, `>15%` volume-spike, overload/plateau/deload, adherence, pain alerts, `<18y` youth resistance guardrails) | `AiMedical.ClinicalEngine` | `AiMedical.Domain` only (zero LLM, zero DB, zero network, zero `Azure.*` packages) |
| SQLCipher `control.db` + per-user `medical.db` connections (clinical + normalized training diary `STRICT` tables), AES-256-GCM `{blob_id}.enc` store, migrations, composite-FK repositories, quarantine staging, in-memory PNG chart rendering | `AiMedical.Storage` | `AiMedical.Domain`, `Microsoft.Data.Sqlite.Core`, `SQLitePCLRaw.bundle_e_sqlcipher` (zero `Azure.Core`, `Azure.Identity`, `ClinicalEngine`, `Grounding`, or `Harness` packages) |
