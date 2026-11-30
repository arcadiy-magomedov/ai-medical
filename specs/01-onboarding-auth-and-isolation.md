# Spec 01 — Cryptographic Onboarding, Telegram Allowlisting, Vault Isolation & PHI Hygiene

- **Status:** Approved Baseline Specification (Reconciled to ADR-007)
- **Owner:** `security` (Security Engineer; ADR-007 cross-spec alignment by `backend`)
- **Date:** 2026-11-30
- **Governing ADRs:** ADR-001 (Zero-inbound-port home-server topology), ADR-002 (CLI-provisioned single-use deep-link onboarding & per-user vault isolation), ADR-003 (Household dependants via Telegram Private-Chat Topics), ADR-004 (`Microsoft.Copilot.SDK` `CopilotClientMode.Empty` & 4-layer medical grounding), ADR-005 (Canonical English/LOINC retrieval), ADR-006 (`.NET 10` build, analyzer, and secret/PHI guardrails), ADR-007 (Canonical cross-spec & scaffold contract alignment)

---

## 1. Repository Guardrail Audit Baseline

Before authoring feature code, the repository's secret, PHI, and static-analysis guardrails were audited and verified:

| Control Artifact | Scope | Audit Findings & Remediations Applied |
| :--- | :--- | :--- |
| `.gitignore` | Working-tree exclusion | **Pass.** Blocks `*.pdf`/`*.PDF`, `*.dcm`/`*.dicom`, `*.hl7`, `*.fhir.json` (except `tests/fixtures/synthetic/**`), `data/`, `users/`, `vault/`, `*.db*`, `*.sqlite*`, `.env*` (except `.env.example`), `*.pem`/`*.key`/`*.pfx`/`*.p12`/`*.kdbx`, `appsettings.*local.json`, `secrets.json`, and `.squad/` runtime logs/sessions. |
| `.gitleaks.toml` | Commit/PR/CI secret & PHI scan | **Hardened.** Remediated a fatal Go RE2 syntax incompatibility (`(?!tests/fixtures/synthetic/)` negative lookahead in `prohibited-medical-or-db-artifact` panics `regexp.MustCompile` in Gitleaks v8) by moving synthetic fixture and `.env.example` exemptions into `[rules.allowlist]`. Added post-2004 Czech *Rodné číslo* `+20`/`+70` month codes (`21–32`, `71–82`), slashless labeled national/insurance IDs, synthetic `/0000` serial allowlisting (serial `000` is never issued in the Czech civil registry), and full parity on `.fhir.json`, `.db-wal`/`.db-shm`/`.db-journal`, `.kdbx`, `secrets.json`, and `appsettings.*local.json`. |
| `.githooks/pre-commit` | Staged diff & file blocker | **Hardened.** Switched token and *Rodné číslo* regex exemptions to per-match extraction (`grep -oE`) so a synthetic placeholder (`000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA` or `/0000`) on the same line never masks a real credential or national ID; required an actual base64 key line after `-----BEGIN ... PRIVATE KEY-----` so prose documentation headers do not false-positive; aligned artifact extension, SQLCipher key, and post-2004 *Rodné číslo* checks. |
| `eng/scripts/verify-repo-guards.ps1` | Tracked + unignored working-tree verifier | **Hardened.** Remediated two critical bypasses: (1) `git status --porcelain=v1` without `-uall` collapsed untracked directories (e.g., `?? specs/`, `?? src/`), causing `Test-Path -PathType Leaf` to skip every file inside newly created untracked folders, and (2) `-notmatch` on `[System.IO.File]::ReadAllText(...)` disabled Telegram token or *Rodné číslo* detection across an entire file whenever a synthetic placeholder appeared anywhere in that file. Replaced with `git status --porcelain=v1 -uall`, per-match `[regex]::Matches` validation, rename-aware path parsing, and full parity with `.gitleaks.toml` and `.githooks/pre-commit`. |
| `.github/workflows/security.yml` | CI SAST & secret enforcement | **Pass.** Least-privilege workflow permissions (`contents: read`, `security-events: write`), full history checkout (`fetch-depth: 0`) for `gitleaks/gitleaks-action@v2`, `pwsh ./eng/scripts/verify-repo-guards.ps1`, and weekly + PR/push CodeQL C# SAST. |
| `BannedSymbols.Common.txt` | Compile-time API bans (all `src/` projects) | **Aligned (ADR-007).** Bans `T:System.Random` (forcing `RandomNumberGenerator`), ambient `DateTime.Now`/`UtcNow`/`Today` & `DateTimeOffset.Now`/`UtcNow` (forcing injected `System.TimeProvider`), and `T:System.Diagnostics.Process` (preventing child-process spawning across every `src/` assembly). |
| `BannedSymbols.Library.txt` | Compile-time API bans (all `src/` projects except `AiMedical.Cli`) | **Aligned (ADR-007).** Bans `T:System.Console` across `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, `AiMedical.Harness`, and `AiMedical.Bot.Host` (preventing unredacted stdout PHI leaks; only `AiMedical.Cli` may write to terminal streams). |
| `Directory.Packages.props` | Central Package Management & SQLCipher pinning | **Aligned (ADR-007).** Enforces `NuGetAudit` (`low`/`all`) and pins `Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher` so `control.db` and per-user `medical.db` always link SQLCipher 4 rather than unencrypted system SQLite. |

---

## 2. System Context, Trust Boundaries & Protected Assets

### 2.1 Deployment, Network Topology & Canonical Solution Assemblies
```text
[Corporate-Managed Phone]                      [Telegram Cloud]                 [Home Server Behind NAT (.NET 10 — AiMedical.slnx)]
  Telegram Mobile App  <=== MTProto TLS ===>  api.telegram.org  <=== HTTPS ===  AiMedical.Bot.Host (outbound long-poll worker) + AiMedical.Cli (`aimed`, local TTY)
  (MDM enrolled, no VPN,                      (Cloud chat queue,   (Outbound     ├── AiMedical.Domain (UUIDv7 IDs, IPatientClinicalScope / PatientExecutionScope, DTOs)
   private chat + topics)                      transient media)    long-poll     ├── AiMedical.Storage (SQLCipher control.db + users/{user_id}/medical.db + blobs/{blob_id}.enc)
                                                                   ONLY; 0       ├── AiMedical.ClinicalEngine (pure C#, deterministic, 100% LLM-free)
                                                                   inbound       ├── AiMedical.Harness (Microsoft.Copilot.SDK CopilotClientMode.Empty; zero ref to Storage)
                                                                   ports)        └── AiMedical.Grounding (de-identified HTTPS -> MedlinePlus / NCBI / OpenFDA)
```

Only the canonical `AiMedical.slnx` assemblies exist (`AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, `AiMedical.Harness`, `AiMedical.Bot.Host`, `AiMedical.Cli` with `AssemblyName=aimed`, `AiMedical.Architecture.Tests`, and `AiMedical.UnitTests`), enforcing the strict ADR-007 dependency DAG:
- `AiMedical.Domain` -> *(none)*
- `AiMedical.ClinicalEngine` -> `AiMedical.Domain`
- `AiMedical.Grounding` -> `AiMedical.Domain`
- `AiMedical.Storage` -> `AiMedical.Domain` (implements repository and cache interfaces declared in `AiMedical.Domain`)
- `AiMedical.Harness` -> `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding` (**no** reference to `AiMedical.Storage`; wired via `AiMedical.Domain` interfaces in `AiMedical.Bot.Host`)
- `AiMedical.Bot.Host` -> `AiMedical.Domain`, `AiMedical.Harness`, `AiMedical.Storage`
- `AiMedical.Cli` (`aimed`) -> `AiMedical.Domain`, `AiMedical.Storage`

### 2.2 Trust Boundaries
1. **TB-1 — Mobile Endpoint & Corporate MDM Boundary:** User operates the standard Telegram app on a corporate-managed mobile device where personal VPNs are prohibited, MDM profiles may enforce root CAs / device compliance policies, and OS lock-screen notifications or photo galleries can expose message previews or saved files if unmitigated.
2. **TB-2 — Telegram Cloud Transport & Broker Boundary:** Because Telegram Bots cannot participate in device-bound MTProto Secret Chats, messages and uploaded PDFs are decrypted/re-encrypted inside Telegram's cloud infrastructure (`api.telegram.org`) until deleted via Bot API or chat auto-delete timers. Additionally, the public bot username (`@<bot_username>`) is globally reachable by internet scanners on Telegram.
3. **TB-3 — Home-Server Host Process & Control/Data Plane Boundary:** `AiMedical.Bot.Host` initiates outbound TLS 1.2+/1.3 connections only. Inside `AiMedical.Storage`, the control plane (`{DataRoot}/control.db`) is strictly separated from per-user encrypted clinical vaults (`{DataRoot}/users/{user_id}/medical.db`), and each household patient (`PatientId`) is bound 1:1 to a Telegram Private-Chat Forum Topic (`message_thread_id`) solely via `control.db.topic_patient_routes`.
4. **TB-4 — Untrusted Document & LLM Execution Boundary:** Clinical PDFs and user messages are untrusted inputs that may contain adversarial prompt-injection payloads or misattributed family records. `AiMedical.Harness` runs `Microsoft.Copilot.SDK` in `CopilotClientMode.Empty` with zero ambient shell/filesystem access and server-injected `IPatientClinicalScope` (`PatientExecutionScope` in `AiMedical.Domain`).
5. **TB-5 — External Clinical Knowledge Egress Boundary:** Outbound queries from `AiMedical.Grounding` to public biomedical APIs (MedlinePlus Connect, NCBI E-utilities / StatPearls / PubMed, OpenFDA, DailyMed) cross onto third-party infrastructure and must carry zero patient-identifying metadata.

### 2.3 High-Value Assets
- **A-1: Clinical Source Documents & Biomarker History (PHI/PII)** — Lab PDFs, clinical notes, full names, dates of birth, addresses, Czech national/insurance identifiers (formatted like synthetic `000000/0000`), diagnoses, medications, and longitudinal trends.
- **A-2: Per-User Vault Encryption Keys & Root Key** — Host `VaultRootKey` and HKDF-derived per-user SQLCipher and blob AEAD keys.
- **A-3: Telegram Bot Credential (`BOT_TOKEN`)** — BotFather bearer credential (format `000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA`); compromise allows impersonating the bot and polling pending updates.
- **A-4: Onboarding & Allowlist State (`control.db`)** — 32-byte SHA-256 invite digests (`token_sha256`), `(telegram_user_id, telegram_chat_id) -> UserId` bindings, and `(telegram_chat_id, message_thread_id) -> PatientId` topic routes (`topic_patient_routes`).
- **A-5: Clinical Integrity** — Deterministic reference-range, eGFR, unit-conversion, and pediatric dosing outputs in `AiMedical.ClinicalEngine` that must never be corrupted by cross-patient context mixing or LLM hallucination.

---

## 3. STRIDE Threat Model

| Category | ID | Threat Scenario | Attack Vector / Preconditions | Mandatory Mitigations |
| :--- | :--- | :--- | :--- | :--- |
| **Spoofing** | **S-1** | Unauthorized Telegram user attempts to onboard or probe the bot, or an invite link is leaked into a group chat. | Public discovery of `@<bot_username>`; attacker sends `/start`, `/login`, guessed tokens, callbacks, or posts `/start <token>` in a group/channel. | Offline operator CLI (`aimed user create --display-name "<name>" [--ttl-minutes <int>]`) issues 256-bit CSPRNG deep-link tokens (TTL default `30` min, range `5..1440`, single-use); BotFather disables group joins & inline mode; non-allowlisted and non-private updates receive **zero bot reply** (silent drop), and any unconsumed `/start <token>` seen in a non-private chat is atomically burned (`revoked_leaked_in_group`) in `control.db` + logged in `security_audit_events`. |
| **Spoofing** | **S-2** | Channel-post or forwarded-sender spoofing inside Telegram updates. | Crafted updates with `SenderChat != null`, `From.IsBot == true`, or non-private chat types. | Ingress gate requires `chat.Type == ChatType.Private`, `from != null`, `!from.IsBot`, `message.SenderChat == null`, `chat.Id == from.Id`, and exact match on **both** `(telegram_user_id, telegram_chat_id)`. |
| **Spoofing** | **S-3** | Timing side-channel on onboarding token verification. | Attacker measures response latency across crafted `/start <payload>` attempts. | Unauthenticated failures produce **zero** network reply; `AiMedical.Storage` compares fixed 32-byte `SHA-256(token)` `BLOB` digests via `CryptographicOperations.FixedTimeEquals` without early exit. |
| **Tampering** | **T-1** | Wrong-patient record contamination within a household account (e.g., child lab PDF uploaded into parent's topic). | User accidentally uploads Dependant B's PDF in Dependant A's forum topic. | 1:1 `(telegram_chat_id, message_thread_id) -> PatientId` routing in `control.db.topic_patient_routes` plus deterministic C# PDF Name+DOB guard enforcing a **Hard DOB Mismatch Block** (never allowing `"Import Anyway"` when extracted `DateOfBirth` conflicts with active `Patient.DateOfBirth`; offering only `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`). |
| **Tampering** | **T-2** | Race condition / double redemption of a single-use onboarding deep link. | Two clients click `https://t.me/<bot_username>?start=<token>` concurrently (e.g., link preview crawler + user tap). | Telegram link-preview crawlers do not send `/start` Bot API updates; consumption executes inside `BEGIN IMMEDIATE` SQLite transaction checking `status = 'pending' AND consumed_at_utc IS NULL` and `rowsAffected == 1` atomically with binding creation. |
| **Tampering** | **T-3** | Encrypted PDF blob swapping across users or family members on disk. | Local file move/rename under `{DataRoot}/users/` by misconfiguration or partial host access. | Each uploaded document is stored strictly as `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` encrypted with AES-256-GCM using per-user HKDF key AND AEAD `associatedData` binding `"{user_id}:{patient_id}:{blob_id}:{blob_sha256}"`; mismatched context fails tag authentication. |
| **Repudiation** | **R-1** | Unattributed onboarding, invite leak burn, suspension, or revocation actions. | Shared host administration or disputed access lifecycle events. | Structured, PHI-free `security_audit_events` table in `control.db` recording UTC timestamp (`TimeProvider`), actor (`cli:<os_user>`, `tg:<user_id>`, or `system:allowlist_gate`), event type, UUIDv7 `invite_id`/`user_id`, and outcome. |
| **Information Disclosure** | **I-1** | Corporate MDM / mobile phone exposure (TLS inspection, lock-screen previews, auto-saved media, lost/revoked corporate phone). | User accesses bot from employer-managed phone. Telegram uses custom MTProto certificate/key pinning (resisting corporate HTTPS MITM proxies), but OS notifications, gallery sync, and unlocked handsets remain exposed. | Enforce onboarding checklist (disable lock-screen previews & Telegram "Save to Gallery", enable Telegram passcode lock + chat auto-delete); bot deletes uploaded source PDF messages immediately after vault encryption, deletes `/start <token>` message immediately, renders PNG charts strictly in-memory, sets `ProtectContent = true` on clinical replies, and supports instant `aimed user revoke`. |
| **Information Disclosure** | **I-2** | Indefinite PHI retention in Telegram Cloud chat history. | Standard Bot API messages reside in Telegram cloud storage until deleted. | Bot proactively calls `DeleteMessageAsync` on `/start <token>`, uploaded clinical documents after encrypted `{blob_id}.enc` ingestion, and transient status/confirmation previews; user sets per-chat auto-delete timer (24h–7d). |
| **Information Disclosure** | **I-3** | `BOT_TOKEN` leaked in `HttpClient` logs or exception stack traces. | Telegram Bot API embeds `BOT_TOKEN` in request URLs (`/bot<token>/...` and `/file/bot<token>/...`); default `.NET` `HttpClient` logging records full URIs at `Information` level. | Strip default `HttpClient` loggers on Telegram clients, attach URI-redacting handler/logger (`/bot[REDACTED]/`), scrub exceptions before logging, and enforce `Microsoft.Extensions.Compliance.Redaction`. |
| **Information Disclosure** | **I-4** | PHI exfiltration via Copilot SDK telemetry or external clinical literature APIs. | SDK telemetry enabled by default, or LLM passes patient Name/DOB/*Rodné číslo* into PubMed/MedlinePlus search string. | Fail-closed startup guard requiring `COPILOT_TELEMETRY_DISABLED=true`; `LiteratureQuerySanitizer` in `AiMedical.Grounding` enforces ontology-only/keyword-only egress and blocks dates, names, and national IDs before HTTP dispatch. |
| **Information Disclosure** | **I-5** | Host disk theft, unencrypted SQLite WAL remnants, or world-readable backups. | Physical theft of home server SSD or overly permissive OS directory ACLs. | Per-user SQLCipher 4 encryption (`medical.db` + `control.db`), AES-256-GCM encrypted `{blob_id}.enc` files, in-memory PNG chart rendering, `PRAGMA temp_store = MEMORY;`, `PRAGMA secure_delete = ON;`, owner-only ACLs (`0700`/`0600` on Unix; protected DACL on Windows) verified at startup and via `aimed doctor`. |
| **Denial of Service** | **D-1** | Unauthenticated update flood or oversized PDF decompression bomb exhausting home-server CPU/RAM/LLM quota. | Bot username flooded with messages, or authorized user uploads malformed 50 MB PDF. | Fast O(1) in-memory allowlist lookup drops unauthenticated private updates before LLM/vault I/O; authenticated uploads enforce strict byte ceiling (`<= 20 MiB`), PDF magic-header validation (`%PDF-`), page-count cap (`<= 50` pages), and per-account token-bucket rate limits. |
| **Elevation of Privilege** | **E-1** | Indirect prompt injection inside an uploaded PDF attempts cross-user/cross-patient data access or host command execution. | Malicious text hidden in PDF layer instructs LLM to query another `UserId`/`PatientId` or invoke shell commands. | `CopilotClientMode.Empty` disables all shell/filesystem/process tools (`System.Diagnostics.Process` banned across all `src/` projects); `UserId` and `PatientId` are **never** tool parameters—tools close over a sealed `IPatientClinicalScope` (`PatientExecutionScope` in `AiMedical.Domain`) injected by `AiMedical.Bot.Host`; `AiMedical.Harness` has no project reference to `AiMedical.Storage`; physical per-user `medical.db` files eliminate cross-account SQL joins. |

---

## 4. Operator CLI (`aimed` / `AiMedical.Cli`) Cryptographic Onboarding & Revocation

Onboarding is strictly offline-initiated by the home-server operator via the local administrative CLI (`AiMedical.Cli`, `AssemblyName=aimed`). `AiMedical.Bot.Host` exposes **no** self-service registration, password login, phone-number matching, or Telegram `@username` pre-binding (since Telegram `@username` handles are mutable and spoofable prior to interaction).

### 4.1 Canonical Operator CLI Command Surface
```text
aimed user create --display-name "<name>" [--ttl-minutes <int>]
aimed user list [--status <pending_onboarding|active|suspended|revoked>]
aimed invite regenerate --user-id <uuid> [--ttl-minutes <int>]
aimed user revoke --user-id <uuid> [--reason "<text>"]
aimed doctor
```
- **Canonical Entity Identifiers (UUIDv7):** Every primary entity identifier (`user_id`, `patient_id`, `invite_id`, `document_id`, `observation_id`, `blob_id`, `route_id`) is generated via `.NET 10` `Guid.CreateVersion7().ToString("D")` as a lowercase 36-character **UUIDv7** matching `^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$`.
- **`aimed user create --display-name "<name>" [--ttl-minutes <int>]`:**
  - `--display-name "<name>"` is stored in encrypted `control.db` (`accounts.display_name`) for local operator administration and initial onboarding greeting, never transmitted to external literature APIs.
  - `--ttl-minutes <int>` defaults to **`30` minutes**, validated within the inclusive range **`5..1440`** (`5 minutes` to `24 hours`). Values above `60` emit an operator warning.
  - Creates `{DataRoot}/users/{user_id}/` and `{DataRoot}/users/{user_id}/blobs/` with owner-only ACLs, initializes SQLCipher-encrypted `{DataRoot}/users/{user_id}/medical.db` (schema migrations applied, **zero** patient rows yet), and inserts `accounts` (`status = 'pending_onboarding'`) + `onboarding_invites` (`token_sha256` 32-byte `BLOB`) + `security_audit_events` in `control.db`. The primary `self` row in `medical.db.patients` (`date_of_birth` and `sex_at_birth` `NOT NULL`) is inserted **only** after the user completes the `/start <token>` onboarding wizard in Telegram (which transitions `accounts.status` from `'pending_onboarding'` to `'active'`).
- **`aimed user list [--status <pending_onboarding|active|suspended|revoked>]`:** Lists account lifecycle metadata from `control.db` without opening per-user `medical.db` vaults or exposing clinical PHI.
- **`aimed invite regenerate --user-id <uuid> [--ttl-minutes <int>]`:** Validates `--user-id <uuid>` (UUIDv7) and `--ttl-minutes` (`5..1440`, default `30`), rejects `revoked` accounts, atomically marks any prior unconsumed invites for `user_id` as `'revoked'` inside `BEGIN IMMEDIATE` on `control.db`, inserts a fresh 256-bit CSPRNG invite digest, records a `security_audit_events` row, and prints the replacement deep link once.
- **`aimed user revoke --user-id <uuid> [--reason "<text>"]`:** Atomically transitions `accounts.status` to `'revoked'`, revokes active `telegram_bindings` and pending `onboarding_invites`, increments `control_state.allowlist_revision`, and writes `security_audit_events` (see §4.5).
- **`aimed doctor`:** Runs non-destructive operational and security validation checks across `COPILOT_TELEMETRY_DISABLED=true`, `{DataRoot}` git-tree separation and owner-only ACLs, `control.db` and per-user `medical.db` SQLCipher integrity (`PRAGMA quick_check`), HKDF/AES-256-GCM keyring validation, `Microsoft.Copilot.SDK` `CopilotClientMode.Empty` readiness, and Telegram Bot API configuration (`WebhookInfo.Url == ""` and `HasTopicsEnabled == true`).

### 4.2 Cryptographic Token Generation & Deep-Link Format
1. **Entropy Generation:** Call `RandomNumberGenerator.GetBytes(32)` to obtain **256 bits** (32 bytes) of OS CSPRNG entropy (`System.Random` is banned repo-wide by `BannedSymbols.Common.txt`).
2. **Base64Url Encoding:** Encode the 32 raw bytes via `.NET 10` `System.Buffers.Text.Base64Url.EncodeToString(rawBytes)` (RFC 4648 §5 alphabet `A-Z`, `a-z`, `0-9`, `-`, `_`, unpadded).
   - Output length is deterministically **43 characters** (`ceil(32 * 8 / 6) = 43`).
   - Complies strictly with Telegram Bot API deep-linking constraints (`?start=<payload>` allows `1..64` characters matching `^[A-Za-z0-9_-]{1,64}$`).
3. **Deep-Link Construction:**
   ```text
   https://t.me/<bot_username>?start=<token>
   ```
   *(Where `<bot_username>` is resolved from configuration or `GetMeAsync()` during provisioning, and `<token>` is the 43-character Base64Url secret.)*
4. **One-Time Display & Memory Hygiene:**
   - `aimed user create` and `aimed invite regenerate` (`AiMedical.Cli`) print the deep link **once** to the interactive operator terminal (never to `ILogger`, files, or shell history arguments) and zero `rawBytes` immediately via `CryptographicOperations.ZeroMemory(rawBytes)`.
   - Raw `<token>` is **never** persisted anywhere on disk or in `control.db`.

### 4.3 `control.db` Schema for Accounts, Invites, Allowlist Bindings & Topic Routes
`control.db` resides at `{DataRoot}/control.db`, is encrypted at rest with SQLCipher (see §6.3), and contains **zero clinical PHI**. All entity IDs are lowercase 36-char UUIDv7 strings validated in `AiMedical.Domain` / `AiMedical.Storage` against `^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$`:

```sql
CREATE TABLE accounts (
    user_id             TEXT NOT NULL PRIMARY KEY
                        CHECK (length(user_id) = 36 AND user_id = lower(user_id)),
    display_name        TEXT NOT NULL CHECK (length(trim(display_name)) BETWEEN 1 AND 120),
    vault_kdf_salt      BLOB NOT NULL CHECK (length(vault_kdf_salt) = 32), -- 32-byte CSPRNG salt for per-user HKDF
    status              TEXT NOT NULL DEFAULT 'pending_onboarding'
                        CHECK (status IN ('pending_onboarding', 'active', 'suspended', 'revoked')),
    created_at_utc      TEXT NOT NULL,                                     -- ISO-8601 UTC from injected TimeProvider
    activated_at_utc    TEXT NULL,
    suspended_at_utc    TEXT NULL,
    revoked_at_utc      TEXT NULL,
    revocation_reason   TEXT NULL
) STRICT;

CREATE TABLE onboarding_invites (
    invite_id                   TEXT NOT NULL PRIMARY KEY
                                CHECK (length(invite_id) = 36 AND invite_id = lower(invite_id)),
    user_id                     TEXT NOT NULL REFERENCES accounts(user_id) ON DELETE RESTRICT,
    token_sha256                BLOB NOT NULL UNIQUE
                                CHECK (length(token_sha256) = 32),         -- Exact 32-byte SHA-256(ASCII(token))
    status                      TEXT NOT NULL DEFAULT 'pending'
                                CHECK (status IN ('pending', 'redeemed', 'expired', 'revoked', 'revoked_leaked_in_group')),
    created_at_utc              TEXT NOT NULL,
    expires_at_utc              TEXT NOT NULL,
    consumed_at_utc             TEXT NULL,
    revoked_at_utc              TEXT NULL,
    redeemed_telegram_user_id   INTEGER NULL,
    redeemed_telegram_chat_id   INTEGER NULL
) STRICT;

CREATE TABLE telegram_bindings (
    telegram_user_id    INTEGER NOT NULL CHECK (telegram_user_id > 0),
    telegram_chat_id    INTEGER NOT NULL CHECK (telegram_chat_id > 0),
    user_id             TEXT NOT NULL UNIQUE REFERENCES accounts(user_id) ON DELETE RESTRICT,
    redeemed_invite_id  TEXT NOT NULL UNIQUE REFERENCES onboarding_invites(invite_id) ON DELETE RESTRICT,
    bound_at_utc        TEXT NOT NULL,
    revoked_at_utc      TEXT NULL,
    PRIMARY KEY (telegram_user_id, telegram_chat_id),
    UNIQUE (user_id, telegram_chat_id)
) STRICT;

-- Topic routing lives solely in control.db.topic_patient_routes (ADR-007)
CREATE TABLE topic_patient_routes (
    route_id            TEXT NOT NULL PRIMARY KEY
                        CHECK (length(route_id) = 36 AND route_id = lower(route_id)),
    user_id             TEXT NOT NULL,
    telegram_chat_id    INTEGER NOT NULL,
    message_thread_id   INTEGER NOT NULL CHECK (message_thread_id >= 0),
    patient_id          TEXT NOT NULL
                        CHECK (length(patient_id) = 36 AND patient_id = lower(patient_id)),
    route_status        TEXT NOT NULL DEFAULT 'active'
                        CHECK (route_status IN ('active', 'archived')),
    created_at_utc      TEXT NOT NULL,
    updated_at_utc      TEXT NOT NULL,
    UNIQUE (telegram_chat_id, message_thread_id),
    FOREIGN KEY (user_id, telegram_chat_id)
        REFERENCES telegram_bindings(user_id, telegram_chat_id) ON DELETE RESTRICT
) STRICT;

CREATE TABLE control_state (
    singleton_id        INTEGER PRIMARY KEY CHECK (singleton_id = 1),
    allowlist_revision  INTEGER NOT NULL DEFAULT 1      -- Incremented inside every create/redeem/leak-burn/suspend/revoke transaction
) STRICT;

CREATE TABLE security_audit_events (
    event_id            INTEGER PRIMARY KEY AUTOINCREMENT,
    occurred_at_utc     TEXT NOT NULL,
    event_type          TEXT NOT NULL,                  -- invite_created, invite_regenerated, invite_redeemed, invite_revoked_leaked_in_group, invite_expired_or_invalid_drop, onboarding_completed, user_suspended, user_revoked
    user_id             TEXT NULL REFERENCES accounts(user_id) ON DELETE SET NULL,
    actor               TEXT NOT NULL,
    metadata_json       TEXT NOT NULL CHECK (json_valid(metadata_json)) -- Redacted operational metadata only (zero PHI, zero raw tokens)
) STRICT;
```

### 4.4 Constant-Time Verification, Non-Private Leak Burn & Two-Phase Onboarding Completion

#### 4.4.1 Non-Private Chat `/start <token>` Silent Burn (ADR-007)
If `AiMedical.Bot.Host` receives any update from a non-private chat (`Chat.Type != ChatType.Private`, e.g., `Group`, `Supergroup`, or `Channel`):
1. **Zero Bot Reply (Silent Drop):** `AiMedical.Bot.Host` MUST emit **zero** Telegram Bot API replies, typing indicators, or callback answers in non-private chats under all circumstances.
2. **Atomic Invite Leak Revocation:** Before discarding a non-private `Message` or `ChannelPost`, if its text matches `^/start(?:@[A-Za-z0-9_]+)? ([A-Za-z0-9_-]{43})$`:
   - Compute `byte[32] candidateHash = SHA256.HashData(Encoding.ASCII.GetBytes(token))` and immediately zero the temporary ASCII buffer (`CryptographicOperations.ZeroMemory`).
   - Open `BEGIN IMMEDIATE TRANSACTION` on `control.db` and scan every unconsumed invite (`WHERE status = 'pending' AND consumed_at_utc IS NULL AND revoked_at_utc IS NULL`) using `CryptographicOperations.FixedTimeEquals(candidateHash, row.TokenSha256)` without short-circuiting.
   - If matched (`matchedInvite`), atomically burn the leaked invite and record an audit event:
     ```sql
     UPDATE onboarding_invites
        SET status = 'revoked_leaked_in_group',
            revoked_at_utc = @now_utc
      WHERE invite_id = @invite_id
        AND status = 'pending'
        AND consumed_at_utc IS NULL
        AND revoked_at_utc IS NULL;
     ```
     increment `control_state.allowlist_revision = allowlist_revision + 1`, insert a `security_audit_events` row (`event_type = 'invite_revoked_leaked_in_group'`, recording `user_id`, `invite_id`, `chat_type`, and `telegram_chat_id`, with zero raw token), and `COMMIT`.
   - Drop the update silently with **zero** outbound Telegram API calls regardless of whether the token matched.

#### 4.4.2 Private-Chat Redemption & Deferred `patients` (`self`) Creation
When `AiMedical.Bot.Host` receives a `Message` in a `ChatType.Private` chat whose text matches `^/start ([A-Za-z0-9_-]{43})$`:

1. **Pre-Filter (Syntactic, Constant-Shape):**
   - Reject immediately (silent drop) if `message.From is null`, `message.From.IsBot`, `message.SenderChat is not null`, `message.Chat.Id != message.From.Id`, or `(telegram_user_id, telegram_chat_id)` is already bound to an active, `suspended`, or `revoked` account.
   - Extract the 43-character ASCII `<token>` group. Any other length or `/start` with no/malformed payload from a non-allowlisted user is **silently dropped**.
2. **SHA-256 Digest & Constant-Time Match:**
   - Compute `byte[32] candidateHash = SHA256.HashData(Encoding.ASCII.GetBytes(token))` (zeroing the temporary ASCII byte span via `CryptographicOperations.ZeroMemory`).
   - Open `BEGIN IMMEDIATE TRANSACTION` on `control.db` (serializing concurrent writers in SQLite so two simultaneous redemptions cannot race).
   - Load all currently redeemable invite rows (`WHERE status = 'pending' AND consumed_at_utc IS NULL AND revoked_at_utc IS NULL AND expires_at_utc > @now_utc`). Because only the local operator CLI (`aimed`) can create invites, this set is small and bounded (enforced max `<= 32` concurrent open invites).
   - Iterate through **every** active invite row without short-circuiting, comparing `candidateHash` against each `row.TokenSha256` via:
     ```text
     CryptographicOperations.FixedTimeEquals(candidateHash, row.TokenSha256)
     ```
   - Why unkeyed `SHA-256` + `FixedTimeEquals` is sound: the token holds 256 bits of uniform CSPRNG entropy (offline brute-force cost $2^{256}$), and scanning active invites with `FixedTimeEquals` without early-exit avoids SQLite B-tree prefix comparison timing differences.
3. **Atomic Single-Use Token Consumption:**
   - If no active invite matched: commit a rate-limited `invite_expired_or_invalid_drop` audit event (no raw token, no Telegram reply), `COMMIT`, and **silently drop** the update.
   - If matched (`matchedInvite`):
     1. Verify `{DataRoot}/users/{user_id}/`, `{DataRoot}/users/{user_id}/blobs/`, and SQLCipher-encrypted `medical.db` exist with owner-only ACLs (idempotent if pre-created by `aimed user create`).
     2. Execute conditional consumption:
        ```sql
        UPDATE onboarding_invites
           SET status = 'redeemed',
               consumed_at_utc = @now_utc,
               redeemed_telegram_user_id = @tg_user_id,
               redeemed_telegram_chat_id = @tg_chat_id
         WHERE invite_id = @invite_id
           AND status = 'pending'
           AND consumed_at_utc IS NULL
           AND revoked_at_utc IS NULL
           AND expires_at_utc > @now_utc;
        ```
        Assert `rowsAffected == 1` (abort transaction on `0`).
     3. Verify `accounts.status = 'pending_onboarding'` for `user_id` (leaving `status = 'pending_onboarding'` until the onboarding wizard collects `date_of_birth` and `sex_at_birth`).
     4. Insert `(telegram_user_id, telegram_chat_id, user_id, invite_id, @now_utc)` into `telegram_bindings`.
     5. Increment `control_state.allowlist_revision = allowlist_revision + 1` and append `invite_redeemed` to `security_audit_events`.
     6. `COMMIT`.
4. **Post-Redemption Hygiene & Onboarding Wizard (`patients` `self` Creation):**
   - Immediately refresh `AiMedical.Bot.Host`'s in-memory allowlist snapshot.
   - Immediately call `DeleteMessageAsync(chatId, message.MessageId)` so `/start <token>` disappears from the user's phone and Telegram cloud history.
   - Deliver the privacy & phone-hardening onboarding card (§7.1) and start the interactive onboarding wizard to collect mandatory `date_of_birth` (`NOT NULL`) and `sex_at_birth` (`NOT NULL`) for the account's primary `self` patient.
   - While `accounts.status == 'pending_onboarding'`, `AiMedical.Bot.Host` permits **only** onboarding wizard turns/callbacks for that bound `(telegram_user_id, telegram_chat_id)`—clinical conversations and document uploads remain gated off.
   - Once `date_of_birth` and `sex_at_birth` are validated and confirmed, `AiMedical.Bot.Host` generates `patient_id = Guid.CreateVersion7().ToString("D")`, inserts the primary `self` row into `{DataRoot}/users/{user_id}/medical.db` (`patients` table), creates the primary Private-Chat Forum Topic (`createForumTopic`, ADR-003) and binds `(telegram_chat_id, message_thread_id) -> patient_id` in `control.db.topic_patient_routes`, and atomically updates `control.db.accounts` (`SET status = 'active', activated_at_utc = @now_utc WHERE user_id = @user_id AND status = 'pending_onboarding'`), recording `onboarding_completed` in `security_audit_events`.

### 4.5 Immediate Admin Revocation (`aimed user revoke`)
When a corporate phone is lost, reassigned, inspected, or an account must be terminated, `aimed user revoke --user-id <uuid> [--reason "<text>"]` executes inside `BEGIN IMMEDIATE` on `control.db`:
1. Sets `accounts.status = 'revoked'`, `accounts.revoked_at_utc = @now_utc`, and `accounts.revocation_reason = @reason`.
2. Sets `telegram_bindings.revoked_at_utc = @now_utc` and updates all unconsumed `onboarding_invites` for `user_id` to `status = 'revoked'`, `revoked_at_utc = @now_utc`.
3. Increments `control_state.allowlist_revision` and writes `user_revoked` to `security_audit_events`.
4. **Cross-Process Cache Invalidation Guarantee:** Because `aimed` (`AiMedical.Cli`) runs as a separate CLI process from `AiMedical.Bot.Host`, `AiMedical.Bot.Host` checks `control_state.allowlist_revision` (a single indexed integer read on local SQLite, `< 0.1 ms`) before dispatching any update when the cached snapshot is older than `1 second`, and immediately evicts all active `CopilotSession` instances and SQLite connection pools for any `suspended` or `revoked` `UserId`.
5. **Encrypted Vault Retention:** Encrypted clinical vault files under `{DataRoot}/users/{user_id}/` remain locked at rest on disk while all Telegram access and invites are dead, preserving records for offline operator recovery unless explicitly erased offline by the host administrator.

---

## 5. Strict Telegram Allowlist Enforcement & Zero-Oracle Ingress Gate

### 5.1 Ingress Pipeline Ordering
`TelegramAllowlistGate` MUST be the **outermost** handler in `AiMedical.Bot.Host`—executing before command parsing, forum topic resolution, callback query decoding, `GetFileAsync` attachment downloads, rate-limit error replies, or `Microsoft.Copilot.SDK` session lookups.

```text
Incoming Telegram Update
  │
  ├─ 1. Non-Private Chat? (chat.Type != ChatType.Private)
  │       ├─ Message/ChannelPost matches ^/start(?:@Bot)? ([A-Za-z0-9_-]{43})$?
  │       │     ──Yes─> FixedTimeEquals scan -> if unconsumed, mark 'revoked_leaked_in_group'
  │       │             + insert security_audit_events -> SILENT DROP (Zero Bot Reply)
  │       └─ Otherwise ───────────────────────────────────────> SILENT DROP (Zero Bot Reply)
  │
  ├─ 2. Supported Update Kind & Private Human Sender Check:
  │       (Message | CallbackQuery ONLY)
  │       && chat.Type == ChatType.Private
  │       && from != null && !from.IsBot
  │       && message.SenderChat == null
  │       && chat.Id == from.Id                              ──No──> SILENT DROP
  │
  ├─ 3. Bound Account Lookup: (from.Id, chat.Id) in control.db
  │       ├─ account.Status == 'active'             ──Yes─> Resolve control.db.topic_patient_routes
  │       │                                                 -> PatientExecutionScope (IPatientClinicalScope) -> Dispatch
  │       ├─ account.Status == 'pending_onboarding' ──Yes─> Dispatch ONLY to Onboarding Wizard (collect DOB + sex -> create 'self')
  │       └─ account.Status IN ('suspended', 'revoked') ──> SILENT DROP
  │
  └─ 4. Unbound Exact Onboarding Redemption?
          Update is Message && Text matches ^/start ([A-Za-z0-9_-]{43})$
          && AtomicRedeemAsync(...) succeeds                 ──Yes─> Delete /start msg -> Start Onboarding Wizard
                                                             ──No──> SILENT DROP (Zero Oracle)
```

### 5.2 Dual-Tuple `(telegram_user_id, telegram_chat_id)` Binding Rationale
- Every authorized principal is keyed on **both** `telegram_user_id` (`long`) and `telegram_chat_id` (`long`), mapped 1:1 to a canonical lowercase 36-char UUIDv7 `UserId`.
- Binding both identifiers prevents edge-case confusion with business-connection relays, channel-linked chats, group chats where `from.Id` is an allowlisted user (`chat.Id != from.Id` and `chat.Type != ChatType.Private`), or synthetic update injection in tests.
- Even if an allowlisted user accidentally posts in a group or supergroup where the bot is present, `chat.Type != ChatType.Private` drops the update with **zero** bot reply (while burning any accidentally pasted unconsumed `/start <token>` invite as `revoked_leaked_in_group`).

### 5.3 Strict Zero-Oracle Contract
For **any** dropped update (unauthenticated user, expired/consumed/invalid `/start` token, non-private chat leak burn, `suspended` or `revoked` user, group/channel chat, bot sender):
- **NEVER** call `SendMessageAsync` (not even `"Unauthorized"` or `"Invalid token"`).
- **NEVER** call `SendChatActionAsync` (`ChatAction.Typing`).
- **NEVER** call `AnswerCallbackQueryAsync`.
- **NEVER** call `GetFileAsync` or inspect remote media URLs.
- To an external observer on Telegram, the bot behaves identically to an offline or unmonitored bot account, leaking zero confirmation that `AiMedical.Bot.Host` is online, which tokens exist, or whether a token was expired, burned, or non-existent.

### 5.4 Mandatory BotFather Configuration
Operators provisioning `@<bot_username>` in BotFather MUST configure:
1. **Allow Groups:** `Disabled` (`/setjoingroups` -> Disable)
2. **Group Privacy:** `Enabled` (`/setprivacy` -> Enable, defense-in-depth)
3. **Inline Mode:** `Disabled` (`/setinline` -> Disable)
4. **Private-Chat Topics (Bot API 9.4+):** `Enabled` (`HasTopicsEnabled == true`, verified by `aimed doctor` and `AiMedical.Bot.Host` startup per ADR-003)

---

## 6. Per-User Filesystem, Encryption-at-Rest & LLM Isolation

### 6.1 Physical Vault Layout
```text
{DataRoot}/                                     # Default outside git repo (e.g., /srv/aimed or C:\ProgramData\AiMedical)
├── control.db                                  # SQLCipher-encrypted control plane ONLY (zero clinical PHI)
└── users/
    └── {user_id}/                              # Lowercase 36-char UUIDv7; validated via ^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$
        ├── medical.db                          # SQLCipher-encrypted per-account clinical SQLite DB
        └── blobs/
            └── {blob_id}.enc                   # AES-256-GCM encrypted source uploads (quarantine vs verified state tracked in medical.db)
```
- `{DataRoot}` MUST NOT resolve inside the git repository working tree unless running isolated integration tests under an ignored test directory; `AiMedical.Bot.Host` startup and `aimed doctor` reject `{DataRoot}` paths located inside a `.git`-tracked tree in `Production` environment.
- Path resolution in `AiMedical.Storage` enforces strict lowercase 36-character UUIDv7 validation (`^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$`) on both `user_id` and `blob_id` AND canonical prefix verification (`Path.GetFullPath(target).StartsWith(Path.GetFullPath(usersRoot) + Path.DirectorySeparatorChar, StringComparison.Ordinal)`).
- Raw uploaded files exist on disk **solely** as `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` (with `quarantine` vs. `verified` ingestion state tracked in `medical.db` document metadata); longitudinal PNG charts are rendered strictly in-memory (`MemoryStream`) and **never** written unencrypted to disk.

### 6.2 Operating System ACL Enforcement
Both `aimed user create` (`AiMedical.Cli`) and `AiMedical.Bot.Host` startup (as well as `aimed doctor`) run `IVaultAclVerifier.EnforceAndVerify(dataRoot)` in `AiMedical.Storage`:
- **Linux / macOS (`OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()`):**
  - Directories (`{DataRoot}`, `{DataRoot}/users`, `{DataRoot}/users/{user_id}`, `{DataRoot}/users/{user_id}/blobs`): `UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute` (`0700`).
  - Files (`control.db*`, `medical.db*`, `*.enc`): `UnixFileMode.UserRead | UnixFileMode.UserWrite` (`0600`).
  - Startup **fails closed** if any group or world permission bit (`0077`) is present and cannot be remediated, or if the file owner UID differs from the running process UID.
- **Windows (`OperatingSystem.IsWindows()`):**
  - Apply `DirectorySecurity` / `FileSecurity` with inheritance disabled (`SetAccessRuleProtection(isProtected: true, preserveInheritance: false)`).
  - Grant `FileSystemRights.FullControl` (`ContainerInherit | ObjectInherit`) **exclusively** to `WindowsIdentity.GetCurrent().User` (dedicated service SID / operator SID) and `NT AUTHORITY\SYSTEM`.
  - Explicitly verify that `BUILTIN\Users`, `NT AUTHORITY\Authenticated Users`, and `Everyone` (`S-1-1-0`) hold **zero** ACEs on `{DataRoot}` and its descendants; fail closed on violation.

### 6.3 Encryption at Rest (`SQLCipher` & AEAD PDF Blobs)
1. **Host Root Key Acquisition (`VaultRootKey`):**
   - 32-byte (256-bit) root secret retrieved at startup from OS-protected secret storage:
     - **Windows:** DPAPI (`ProtectedData.Unprotect` with `DataProtectionScope.CurrentUser` under dedicated service account) or Windows Credential Manager (e.g., keying material protecting `C:\ProgramData\AiMedical`).
     - **Linux:** `systemd-creds` (`$CREDENTIALS_DIRECTORY/vault-root-key`) or OS keyring (`libsecret`) protecting `/srv/aimed`.
   - Hardcoded keys in source or `appsettings*.json` are prohibited and blocked by `.gitleaks.toml`, `.githooks/pre-commit`, and `verify-repo-guards.ps1`.
2. **Per-User Cryptographic Key Separation via HKDF-SHA256 (`System.Security.Cryptography.HKDF`):**
   - Control DB key:
     `K_control = HKDF.DeriveKey(SHA256, ikm: VaultRootKey, outputLength: 32, salt: controlInstallationSalt, info: "ai-medical/v1/control-db"u8)`
   - Per-user `medical.db` SQLCipher key (using `accounts.vault_kdf_salt` from `control.db`):
     `K_db(u) = HKDF.DeriveKey(SHA256, ikm: VaultRootKey, outputLength: 32, salt: u.VaultKdfSalt, info: UTF8($"ai-medical/v1/medical-db/{u.UserId}"))`
   - Per-user raw blob AEAD key:
     `K_blob(u) = HKDF.DeriveKey(SHA256, ikm: VaultRootKey, outputLength: 32, salt: u.VaultKdfSalt, info: UTF8($"ai-medical/v1/blob-aead/{u.UserId}"))`
   - Compromise or forensic export of User A's derived key yields zero cryptographic capability against User B's `medical.db` or `control.db`.
3. **SQLCipher Configuration (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`):**
   - Pinned centrally in `Directory.Packages.props` and encapsulated inside `AiMedical.Storage`.
   - Supply `K_db(u)` via `SqliteConnectionStringBuilder.Password` (never interpolated raw SQL literals).
   - On every opened connection, enforce:
     - `PRAGMA cipher_memory_security = ON;`
     - `PRAGMA temp_store = MEMORY;` (prevents unencrypted temporary sort/index files on disk)
     - `PRAGMA secure_delete = ON;` (zeroes freed database pages inside encrypted pages)
     - `PRAGMA foreign_keys = ON;`
     - `PRAGMA journal_mode = WAL;` (SQLCipher encrypts WAL frames alongside main DB pages)
4. **Encrypted Clinical Document Blob Storage (`AesGcm` at `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`):**
   - Uploaded PDFs are read directly from Telegram's HTTPS response stream into a bounded `MemoryStream` (`<= 20 MiB`)—**never** written unencrypted to disk or OS temporary directories.
   - Generate `blobId = Guid.CreateVersion7().ToString("D")` and compute `sha256Plain = SHA256.HashData(pdfBytes)` for deduplication within `(UserId, PatientId)`.
   - Encrypt with `.NET 10` `AesGcm(K_blob(u), tagSizeInBytes: 16)` and write to `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`:
     - Generate fresh 12-byte (96-bit) nonce via `RandomNumberGenerator.GetBytes(12)`.
     - Bind AEAD Associated Data (`aad`): `Encoding.UTF8.GetBytes($"ai-medical:blob:v1:{userId}:{patientId}:{blobId}:{Convert.ToHexStringLower(sha256Plain)}")` (if a quarantined upload is routed to a different household `patientId` during DOB mismatch resolution, re-seal under a fresh 12-byte nonce with the target `patientId` before marking verified in `medical.db`).
     - Binary envelope format on disk: `[Magic "AIMB" 4B][Version 0x01 1B][Nonce 12B][Tag 16B][Ciphertext NB]`.
   - Zero plaintext `pdfBytes` buffer (`CryptographicOperations.ZeroMemory`) as soon as PDF text/layout extraction and `{blob_id}.enc` persistence finish.

### 6.4 Server-Injected Tool Scope (`IPatientClinicalScope` / `PatientExecutionScope`)
To guarantee an LLM can never read or mutate another user's or another family member's medical data—even under full prompt-injection compromise:
1. **Sealed Capability Scope in `AiMedical.Domain`:**
   - `AiMedical.Domain` declares `IPatientClinicalScope` and its sealed immutable implementation `PatientExecutionScope` (alongside canonical cross-layer DTOs `GroundedClinicalAdviceDto`, `EvidenceChunk`, and `EntailmentVerdictDto`).
   - Only `TelegramAllowlistGate` + `PatientTopicResolver` in `AiMedical.Bot.Host` construct `PatientExecutionScope` for a turn:
     - `UserId` (derived solely from `control.db.telegram_bindings` for `(from.Id, chat.Id)` where `accounts.status == 'active'`)
     - `PatientId` (derived solely from `control.db.topic_patient_routes` for `(chat.Id, message_thread_id)` where `route_status == 'active'`, verified against that user's `medical.db.patients`)
2. **Zero Identity Parameters in LLM Tool Schemas & Zero `Harness -> Storage` Coupling:**
   - `AiMedical.Harness` holds **no** project reference to `AiMedical.Storage`; `AiMedical.Bot.Host` wires `AiMedical.Domain` port interfaces closed over the turn's `IPatientClinicalScope` (`PatientExecutionScope`).
   - No `AIFunction` / `Microsoft.Copilot.SDK` tool definition may accept `userId`, `accountUserId`, `patientId`, `telegramUserId`, `chatId`, `messageThreadId`, `dbPath`, or `filePath` as an LLM-supplied argument.
   - Instead, tool delegates are instantiated **per turn / per `IPatientClinicalScope`** via closure injection:
     ```text
     // Conceptual wiring (no tenant/patient/path ID in LLM-visible parameters):
     // GetBiomarkerTrend(string loincCode, int? maxObservations)
     //   -> internally executes via AiMedical.Domain port bound to PatientExecutionScope(userId, patientId)
     ```
   - Inside `AiMedical.Storage`, every clinical query (`observations`, `medications`, `documents`, `conditions`, `allergies`) goes through `PatientScopedRepository`, which binds `WHERE patient_id = @scoped_patient_id` from `IPatientClinicalScope` on **every** `SELECT`, `INSERT`, `UPDATE`, and `DELETE`.
3. **Isolated `CopilotSession` per `(UserId, PatientId)` (ADR-003 & ADR-004):**
   - `CopilotClient` in `AiMedical.Harness` runs in `CopilotClientMode.Empty` (disabling all built-in CLI, shell, file, and workspace tools).
   - Conversation memory and specialist sessions are keyed strictly by `(UserId, PatientId)`. Switching Telegram forum topics between a parent and a child switches both the `CopilotSession` and the `IPatientClinicalScope` closure, preventing cross-patient context bleed.
4. **Deterministic Hard DOB Mismatch Block (ADR-003 & ADR-007):**
   - Before committing extracted lab values from a quarantined `{blob_id}.enc` upload into `medical.db`, deterministic C# header validation compares extracted document `PatientName` (normalized diacritics/token order) and `DateOfBirth` against the active topic's `Patient` record.
   - When extracted PDF `DateOfBirth` conflicts with the active Topic's `Patient.DateOfBirth`, the system enforces a **Hard DOB Mismatch Block**—it **never** offers an `"Import Anyway"` override into the active patient. The user is presented **only** with `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]` (without leaking other profiles' clinical records into LLM context).

---

## 7. Telegram Cloud & External Egress PHI Mitigations

### 7.1 User & Corporate-Phone Hygiene Controls
Upon successful `/start <token>` redemption (at the start of the `self` profile onboarding wizard), `AiMedical.Bot.Host` delivers a localized security setup card instructing the user to apply four one-time Telegram mobile settings on their corporate phone:
1. **Set Chat Auto-Delete Timer** in this private chat (`24 hours` recommended; `7 days` maximum) so rendered summaries expire automatically from Telegram's cloud and mobile cache.
2. **Disable Lock-Screen Message Previews** (`Telegram Settings -> Notifications and Sounds -> Show Preview = Off`) so MDM/lock-screen observers cannot read lab summaries.
3. **Disable Auto-Save Media** (`Telegram Settings -> Data and Storage -> Save to Gallery = Off` for Private Chats) and enable **Telegram Passcode Lock / Biometric Unlock**.
4. **Upload PDFs as Documents, Not External Cloud Links.**

### 7.2 Automated Bot Message & Media Ephemeral Lifecycle
1. **Immediate `/start` Deletion:** Delete the incoming `/start <token>` message immediately after redemption (`DeleteMessageAsync`).
2. **Immediate Source Document Deletion from Telegram Cloud & In-Memory Charting:**
   - As soon as an uploaded PDF/image is downloaded into memory, validated, parsed, and persisted into the encrypted local blob store (`{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`), `AiMedical.Bot.Host` immediately calls `DeleteMessageAsync(chatId, uploadMessage.MessageId)` to purge the raw clinical PDF (which typically contains full name, home address, and national ID `000000/0000`) from Telegram's cloud servers and the corporate phone's chat cache.
   - Replace it with a minimal, identifier-redacted confirmation message in the patient's topic (e.g., *"Encrypted & indexed lab report dated 2026-11-15 (14 analytes). Original attachment deleted from Telegram chat."*).
   - Longitudinal biomarker PNG trend charts are rendered strictly in-memory and streamed directly to Telegram—never written unencrypted to `{DataRoot}` or host filesystems.
3. **Transient Preview Cleanup:**
   - Any temporary status messages (*"Extracting biomarkers..."*) or DOB-mismatch routing prompts MUST be deleted via `DeleteMessageAsync` or scrubbed via `EditMessageTextAsync` immediately upon completion or 10-minute confirmation timeout.
4. **Content Forwarding Protection:**
   - Outbound clinical messages set `ProtectContent = true` on `SendMessageAsync` to prevent accidental one-tap forwarding, saving, or client-side export on managed mobile devices.

### 7.3 `BOT_TOKEN` & PHI Redaction in `HttpClient` and `ILogger`
Telegram Bot API URLs place `BOT_TOKEN` directly inside the URI path (`https://api.telegram.org/bot000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/getUpdates` and `https://api.telegram.org/file/bot000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/documents/file_1.pdf`).
1. **`HttpClient` URI Scrubbing (Mandatory):**
   - Configure the DI-registered `"TelegramBotClient"` `IHttpClientBuilder` in `AiMedical.Bot.Host` with `.RemoveAllLoggers()` so `.NET`'s default `LoggingHttpMessageHandler` / `LoggingScopeHttpMessageHandler` **never** emits raw request/response URIs.
   - Register a custom `TelegramUriRedactingHandler` (`DelegatingHandler`) that:
     - Emits minimal structured metrics/logs with any `/bot[^/\s]+` segment rewritten to `/bot[REDACTED]`.
     - Catches `HttpRequestException`, `TaskCanceledException`, and `ApiRequestException`, scrubbing any occurrence of `BOT_TOKEN` or `[0-9]{8,10}:[A-Za-z0-9_-]{35}` from exception messages before rethrowing or logging.
2. **Structured Log Redaction:**
   - Enable `Microsoft.Extensions.Compliance.Redaction` across all `ILogger` providers (`System.Console` is banned outside `AiMedical.Cli`).
   - Classify `PatientData`, `ClinicalContent`, and `AuthSecret` data taxonomies; log only opaque UUIDv7 `user_id`, `patient_id`, `message_thread_id`, LOINC count, latency, and error codes—never patient names, DOBs, *Rodné číslo*, OCR text, or LLM prompts/completions.

### 7.4 Disabling Copilot SDK & Runtime Telemetry
1. **Startup Fail-Closed Guard:**
   - Before constructing `CopilotClient` in `AiMedical.Harness` (and during `aimed doctor` in `AiMedical.Cli`), `TelemetryHygieneGuard.VerifyOrThrow()` inspects `Environment.GetEnvironmentVariable("COPILOT_TELEMETRY_DISABLED")`.
   - `AiMedical.Bot.Host` MUST verify `string.Equals(val, "true", StringComparison.OrdinalIgnoreCase)`. If unset or not `"true"`, startup sets it in-process AND throws `SecurityConfigurationException` in `Production` if host service configuration omitted `COPILOT_TELEMETRY_DISABLED=true`, ensuring child SDK processes inherit `COPILOT_TELEMETRY_DISABLED=true` and `DOTNET_CLI_TELEMETRY_OPTOUT=1` from process creation.
2. **Deployment Unit Templates:**
   - Both `systemd` service units (e.g., `/srv/aimed`) and Windows Service / launch configurations (e.g., `C:\ProgramData\AiMedical`) MUST explicitly declare `COPILOT_TELEMETRY_DISABLED=true` and `DOTNET_CLI_TELEMETRY_OPTOUT=1`.

### 7.5 De-Identification Gate Before External Clinical Literature Queries
Before any outbound request from `AiMedical.Grounding` (returning `EvidenceChunk` records to `AiMedical.Harness`) to MedlinePlus Connect, NCBI StatPearls / PubMed E-utilities, USPSTF/NICE guideline endpoints, OpenFDA, or DailyMed:
1. **Typed Ontology-First Tool Contract:**
   - Literature retrieval tools accept structured clinical inputs only: `LoincCode`, `RxCui`, `ConditionTermEnglish` (max 120 chars, ASCII/Latin medical terminology per ADR-005), and optional `AgeCategory` enum (`Neonate`, `Infant`, `Child`, `Adolescent`, `Adult`, `OlderAdult`) + `BiologicalSex` enum—**never** free-form raw PDF headers or exact `DateOfBirth`.
2. **Deterministic `LiteratureQuerySanitizer` (Pre-HTTP Egress Filter):**
   - Rejects or strips any outbound query parameter matching:
     - Any token (`>= 3` chars, diacritic-folded case-insensitive) appearing in active household patient display/full names for the scoped `UserId`.
     - Czech *Rodné číslo* patterns (with or without `/`, including `+20`/`+50`/`+70` month offsets) or 8–12 digit continuous numeric sequences (insurance/specimen/accession numbers).
     - Full or partial calendar dates (`YYYY-MM-DD`, `DD.MM.YYYY`, `DD/MM/YYYY`).
     - Email addresses, phone numbers, `@` handles, or URLs.
   - Outbound `HttpClient` for literature retrieval sets a generic `User-Agent: AiMedical-EvidenceClient/1.0` with zero per-user headers, cookies, or correlation IDs derived from `UserId` or `PatientId`.

---

## 8. Security Verification & Acceptance Matrix

Implementation of this specification is gated on the following automated tests in `AiMedical.UnitTests` and `AiMedical.Architecture.Tests`:

| Test ID | Layer | Invariant Verified |
| :--- | :--- | :--- |
| **SEC-T01** | `AiMedical.UnitTests` | `OnboardingTokenService` generates lowercase 36-char UUIDv7 IDs (`Guid.CreateVersion7().ToString("D")`) and 43-char `[A-Za-z0-9_-]{43}` tokens from 32 CSPRNG bytes, persists only 32-byte `BLOB` `token_sha256` (`CHECK (length(token_sha256) = 32)`) in `control.db`, sets `accounts.status = 'pending_onboarding'`, and defers inserting `medical.db.patients` (`self`) until onboarding wizard completion (`date_of_birth` + `sex_at_birth` collected -> `accounts.status = 'active'`). |
| **SEC-T02** | `AiMedical.UnitTests` (Integration) | Concurrent `/start <token>` calls in a private chat against the same valid invite result in **exactly one** `redeemed` transition and binding; all losing racers and subsequent replays are silently dropped with zero outbound Bot API calls. |
| **SEC-T03** | `AiMedical.UnitTests` | Expired (`now >= expires_at_utc`), revoked (`status IN ('revoked', 'revoked_leaked_in_group')`), malformed, and unknown tokens are rejected via `CryptographicOperations.FixedTimeEquals` with zero outbound Bot API calls. |
| **SEC-T04** | `AiMedical.UnitTests` (Integration) | `TelegramAllowlistGate` in `AiMedical.Bot.Host` silently drops `ChatType.Group`, `ChatType.Supergroup`, `ChatType.Channel`, `From.IsBot == true`, `SenderChat != null`, `chat.Id != from.Id`, unbound `Message`/`CallbackQuery`, and `suspended`/`revoked` accounts (`MockTelegramBotClient.SentRequests.Count == 0`); AND when a non-private message contains an unconsumed `/start <token>`, it emits **zero** bot reply while atomically marking that invite `revoked_leaked_in_group` in `control.db` and writing a `security_audit_events` row. |
| **SEC-T05** | `AiMedical.UnitTests` (Integration) | `aimed user revoke --user-id <uuid> [--reason "<text>"]` updates `allowlist_revision`; within `<= 1s` (using fake `TimeProvider`), subsequent updates from the revoked `(telegram_user_id, telegram_chat_id)` are silently dropped and active `CopilotSession` instances are disposed. |
| **SEC-T06** | `AiMedical.UnitTests` (Integration) | `VaultAclVerifier` sets and validates `0700`/`0600` modes on Unix and protected owner-only DACLs on Windows, rejects non-UUIDv7 `user_id`/`blob_id` path segments, and SQLCipher (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`) rejects opening `medical.db` or `control.db` without the user's HKDF-derived key or with another user's HKDF key. |
| **SEC-T07** | `AiMedical.UnitTests` | `EncryptedBlobStore` encrypts uploads in memory to `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` with `AesGcm`, rejects decryption if `UserId`, `PatientId`, `BlobId`, or `sha256Plain` in AEAD associated data is altered, enforces the Hard DOB Mismatch Block (never offering `"Import Anyway"` when PDF `DateOfBirth` conflicts with active `Patient.DateOfBirth`), and renders longitudinal PNG charts strictly in-memory without writing unencrypted files to disk. |
| **SEC-T08** | `AiMedical.Architecture.Tests` (`NetArchTest` + Reflection) | Verifies exact ADR-007 assembly DAG (`AiMedical.Harness` does not reference `AiMedical.Storage`; `AiMedical.ClinicalEngine` references only `AiMedical.Domain` and zero LLM/HTTP assemblies), verifies every `AIFunction` / Copilot tool schema registered in `AiMedical.Harness` closes over `IPatientClinicalScope` (`PatientExecutionScope`) with **zero** user/account/patient/chat/path parameters, and verifies `System.Console` is absent outside `AiMedical.Cli`. |
| **SEC-T09** | `AiMedical.UnitTests` | `TelegramUriRedactingHandler` scrubs synthetic `000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA` from all `ILogger` records and thrown `HttpRequestException` messages. |
| **SEC-T10** | `AiMedical.UnitTests` | `LiteratureQuerySanitizer` in `AiMedical.Grounding` blocks outbound literature queries containing patient names, calendar dates, accession IDs, or Czech *Rodné číslo* patterns (`000000/0000` and real valid date offsets including `+20`/`+50`/`+70`), and `TelemetryHygieneGuard` fails closed when `COPILOT_TELEMETRY_DISABLED != "true"`. |
