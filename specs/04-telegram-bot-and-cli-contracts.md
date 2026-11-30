# Spec 04 — Telegram Bot Host & Admin Provisioning CLI Contracts

- **Status:** Approved Specification (ADR-007 Aligned)
- **Date:** 2026-11-30
- **Owner:** `backend` (`AiMedical.Cli`, `AiMedical.Bot.Host`); ADR-007 revision by `devrel`
- **Aligned Decisions:** ADR-001 (Zero-Inbound-Port Topology), ADR-002 (Single-Use Deep-Link Onboarding & Vault Isolation), ADR-003 (Household Dependants & Private-Chat Topics), ADR-004 (`Microsoft.Copilot.SDK` Harness), ADR-005 (Language Mirroring), ADR-006 (`.NET 10` Analyzer & PHI Guardrails), ADR-007 (Canonical Cross-Spec & Scaffold Contract Alignment)

---

## 1. Runtime Topology, Assembly Boundaries & Configuration Contract

`ai-medical` runs entirely on a private home server behind NAT with **zero inbound ports, webhooks, reverse proxies, tunnels, or hosted Mini Apps** (ADR-001). Two executable `.NET 10` composition roots share `{DataRoot}` under the strict ADR-007 Clean Architecture DAG:

1. **`AiMedical.Cli` (`AssemblyName=aimed`)** — Offline operator CLI executed locally by the host administrator to provision per-user vaults, manage single-use onboarding invites in SQLCipher-encrypted `{DataRoot}/control.db`, revoke access, and run operational validation checks. References **only** `AiMedical.Domain` and `AiMedical.Storage`.
2. **`AiMedical.Bot.Host`** — Long-running `Microsoft.Extensions.Hosting` worker service maintaining outbound HTTPS (`TLS 1.2+` on TCP `443`) long-polling to `api.telegram.org` via `Telegram.Bot` (`22.10.5`). References **only** `AiMedical.Domain`, `AiMedical.Harness`, and `AiMedical.Storage`.
   - `AiMedical.Harness` references **only** `AiMedical.Domain`, `AiMedical.ClinicalEngine`, and `AiMedical.Grounding` (**never** `AiMedical.Storage`). `AiMedical.Bot.Host` bridges persistence and rendering into the harness per turn via `AiMedical.Domain` port contracts (`IPatientClinicalScope` / `PatientExecutionScope`, `GroundedClinicalAdviceDto`, `EvidenceChunk`, `EntailmentVerdictDto`).
   - `AiMedical.Storage` references **only** `AiMedical.Domain` and implements SQLCipher persistence via `Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`.

### 1.1 Environment & `IOptions<T>` Binding

Configuration loads from environment variables (and local gitignored `.env` in development, never committed) validated at startup via `AddOptionsWithValidateOnStart<T>()`:

| Environment Variable | Bound Property | Default | Required | Validation Rule |
|---|---|---|---|---|
| `TELEGRAM__BOTTOKEN` | `TelegramOptions.BotToken` | — | Host (CLI optional except `doctor`) | Matches `^\d{6,12}:[A-Za-z0-9_-]{30,64}$`; redacted from all logs/exceptions. |
| `TELEGRAM__BOTUSERNAME` | `TelegramOptions.BotUsername` | — | Yes | Matches `^[A-Za-z][A-Za-z0-9_]{3,30}[Bb][Oo][Tt]$` (without leading `@`). |
| `AIMED__DATAROOT` | `AiMedOptions.DataRoot` | `/srv/aimed` (Linux) / `C:\ProgramData\AiMedical` (Windows) | Yes | Canonicalized absolute path outside repository git index. |
| `AIMED__INVITETTLMINUTES` | `AiMedOptions.InviteTtlMinutes` | `30` | No | Integer in `[5, 1440]`. |
| `COPILOT_TELEMETRY_DISABLED` | Process env | `true` | Yes | Must evaluate to `true` or `1`; `AiMedical.Bot.Host` refuses startup otherwise. |

### 1.2 Filesystem Layout, Identifiers & SQLCipher Vault Isolation

```text
{DataRoot}/                          # e.g., /srv/aimed or C:\ProgramData\AiMedical
├── control.db                       # SQLCipher control plane: accounts, BLOB(32) invite hashes,
│                                    # telegram_bindings, topic_patient_routes, processed_updates,
│                                    # and append-only security_audit_events (zero clinical PHI)
├── keys/                            # Host AEAD root keyring (owner-only ACLs: 0700 / Windows service SID)
└── users/
    └── {user_id}/                   # Physical tenant boundary: 36-char lowercase UUIDv7
                                     # (e.g., 01937b6c-8e4f-7a12-90b3-c4d5e6f70819)
        ├── medical.db               # Dedicated per-account SQLCipher clinical vault (patients,
        │                            # document_intake_staging, clinical_documents, lab_observations,
        │                            # anthropometrics_timeseries, medications_and_supplements, sessions)
        └── blobs/                   # AES-256-GCM encrypted source uploads ({blob_id}.enc; quarantine
                                     # vs. verified state tracked in medical.db)
```

- **Canonical Entity Identifiers (ADR-007):** Every primary entity ID (`user_id`, `patient_id`, `invite_id`, `document_id`, `observation_id`, `blob_id`) is a canonical 36-character lowercase **UUIDv7** (`Guid.CreateVersion7().ToString("D")` / `Guid.CreateVersion7(timeProvider.GetUtcNow()).ToString("D")`). Type-prefixed custom string identifiers are never used.
- **SQLCipher Encryption at Rest:** Both `{DataRoot}/control.db` and per-user `{DataRoot}/users/{user_id}/medical.db` use `Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher` with HKDF-SHA256 keys derived from the host root keyring and enforce `PRAGMA cipher_memory_security = ON; PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA foreign_keys = ON; PRAGMA temp_store = MEMORY; PRAGMA secure_delete = ON;`.
- **Compile-Time Banned Symbols (ADR-006 & ADR-007):** `System.Random`, `DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, and `System.Diagnostics.Process` are banned across **all** `src/` projects (`System.TimeProvider` and `System.Security.Cryptography.RandomNumberGenerator` are mandatory). `System.Console` is banned across all `src/` projects **except** `AiMedical.Cli`.

---

## 2. Admin Provisioning CLI (`aimed` / `AiMedical.Cli`)

### 2.1 Canonical Grammar & Global Options

```text
aimed user create --display-name "<name>" [--ttl-minutes <int>]
aimed user list [--status <pending_onboarding|active|suspended|revoked>]
aimed invite regenerate --user-id <uuid> [--ttl-minutes <int>]
aimed user revoke --user-id <uuid> [--reason "<text>"]
aimed doctor

Commands:
  user create         Provision an isolated user directory, SQLCipher medical.db schema, and single-use invite
  user list           List provisioned user accounts and their lifecycle/binding status
  invite regenerate   Invalidate unconsumed invites and issue a fresh single-use onboarding link
  user revoke         Revoke Telegram allowlist access and invalidate active sessions/invites
  doctor              Validate environment, SQLCipher DB integrity, vault ACLs, Copilot SDK, and Bot API

Global Options:
  --data-root <path>        Override AIMED__DATAROOT for this invocation
  --bot-username <username> Override TELEGRAM__BOTUSERNAME (without '@')
  --json                    Emit single-line structured JSON to stdout instead of human tables
  -h, --help                Show command help
  --version                 Print CLI version and build commit metadata
```

Shared provisioning services live in `AiMedical.Storage` behind `AiMedical.Domain` interfaces without `System.Console` or `System.Diagnostics.Process` references; **only** `AiMedical.Cli` writes to `stdout`/`stderr`. Errors are written to `stderr` (or structured `{"ok":false,"error":{...}}` to `stdout` when `--json` is passed).

### 2.2 Exit Codes

| Exit Code | Symbolic Name | Meaning |
|---:|---|---|
| `0` | `Success` | Command succeeded cleanly (or all mandatory `doctor` validation checks passed). |
| `1` | `UnexpectedError` | Unhandled internal failure. |
| `2` | `InvalidUsage` | Missing required option, unknown flag, empty `--display-name`, `--user-id` not matching lowercase 36-char UUID, invalid `--status`, or `--ttl-minutes` outside `5..1440`. |
| `3` | `ConfigurationError` | Missing `TELEGRAM__BOTUSERNAME`, `COPILOT_TELEMETRY_DISABLED != true`, or invalid `DataRoot` configuration. |
| `4` | `UserNotFound` | Specified `--user-id` does not exist in `control.db`. |
| `5` | `StateConflict` | Illegal account lifecycle transition (e.g., `invite regenerate` on a `revoked` user, or on an `active`/`suspended` bound user without `--rebind`). |
| `6` | `StorageFailure` | Filesystem permission/ACL error, disk full, or SQLCipher lock/integrity failure. |
| `7` | `DoctorFailed` | One or more mandatory `aimed doctor` validation checks failed. |

### 2.3 Account Lifecycle State Machine (`control.db.accounts.status`)

`control.db.accounts.status` enforces `CHECK (status IN ('pending_onboarding', 'active', 'suspended', 'revoked'))`:

- `'pending_onboarding'` — `{DataRoot}/users/{user_id}/`, `{DataRoot}/users/{user_id}/blobs/`, and empty SQLCipher `medical.db` schema are initialized (`aimed user create`). Remains `'pending_onboarding'` after `/start <token>` redemption while the user completes the Telegram onboarding wizard; **no `patients` row exists yet** because `date_of_birth` and `sex_at_birth` are `NOT NULL`.
- `'active'` — Bound `1:1` to `(telegram_user_id, telegram_chat_id)` in a private chat **and** primary `self` patient row (`date_of_birth` and `sex_at_birth` `NOT NULL`) committed in `medical.db.patients` with General topic route `(telegram_chat_id, message_thread_id = 0) -> patient_id` active in `control.db.topic_patient_routes`.
- `'suspended'` — Temporarily paused operator blocklist/hold state; `AiMedical.Bot.Host` silently drops all updates while preserving bindings and the encrypted vault on disk.
- `'revoked'` — Permanently disabled allowlist binding and invites; all updates are silently dropped by `AiMedical.Bot.Host`.

### 2.4 Command Specifications & Sample Outputs

#### 2.4.1 `aimed user create`

**Synopsis:**
```text
aimed user create --display-name "<name>" [--ttl-minutes <int>] [--data-root <path>] [--bot-username <username>] [--json]
```

**Arguments & Validation:**
- `--display-name "<name>"` *(required)*: Trimmed non-empty string (`1..64` chars) stored in `control.db.accounts` and pre-populated as the default display name when the user runs the Telegram `/start <token>` onboarding wizard.
- `--ttl-minutes <int>` *(optional)*: Defaults to `AIMED__INVITETTLMINUTES` (`30`). Validated in `[5, 1440]`.

**Atomic Side Effects:**
1. Generates `user_id` and `invite_id` as canonical lowercase 36-char **UUIDv7** strings (`Guid.CreateVersion7().ToString("D")`) plus a 32-byte CSPRNG `vault_kdf_salt`.
2. Creates `{DataRoot}/users/{user_id}/` and `{DataRoot}/users/{user_id}/blobs/` and applies strict owner-only directory ACLs (`0700` on POSIX; current Windows service/operator SID + `NT AUTHORITY\SYSTEM` full control with inheritance disabled on Windows).
3. Initializes SQLCipher-encrypted `{DataRoot}/users/{user_id}/medical.db` (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher` keyed via HKDF-SHA256) and applies schema migrations. **Does NOT insert a row into `medical.db.patients`**—the primary `self` row (`date_of_birth` `NOT NULL`, `sex_at_birth` `NOT NULL`) is inserted only when the user completes the `/start <token>` onboarding wizard in Telegram.
4. Generates a 256-bit CSPRNG invite secret (`RandomNumberGenerator.GetBytes(32)`) encoded as unpadded `base64url` (43 chars matching `^[A-Za-z0-9_-]{43}$`, within Telegram's 64-char deep-link payload limit).
5. Computes raw 32-byte `byte[] token_sha256 = SHA256.HashData(Encoding.ASCII.GetBytes(token))` and atomically inserts `accounts` (`status = 'pending_onboarding'`) + `onboarding_invites` (`token_sha256 BLOB NOT NULL CHECK (length(token_sha256) = 32)`, `expires_at_utc = now + ttl`) + `security_audit_events` into `{DataRoot}/control.db`, then zeroes temporary secret buffers (`CryptographicOperations.ZeroMemory`). The raw `<token>` is **never** written to `control.db`, `medical.db`, or log files.
6. Prints the single-use `https://t.me/<bot_username>?start=<token>` deep link once to `stdout`. If step 5 fails, cleans up the newly created `{DataRoot}/users/{user_id}/` directory cleanly.

**Sample Output (Human):**
```text
Provisioned encrypted user vault and single-use onboarding invite.

  User ID:          01937b6c-8e4f-7a12-90b3-c4d5e6f70819
  Display Name:     Alex
  Status:           pending_onboarding (primary 'self' patient created upon Telegram onboarding)
  Vault Path:       /srv/aimed/users/01937b6c-8e4f-7a12-90b3-c4d5e6f70819
  Invite Expires:   2026-11-30T11:19:02Z (in 30 minutes)

Single-use Telegram onboarding link (share privately in 1:1 chat; shown once):
  https://t.me/aimed_assistant_bot?start=r8mK2vP9xLq4nW7zB1cF6hJ3tY5uN0pQ8sD4gH2jK9w
```

**Sample Output (`--json`):**
```json
{"ok":true,"userId":"01937b6c-8e4f-7a12-90b3-c4d5e6f70819","displayName":"Alex","status":"pending_onboarding","vaultPath":"/srv/aimed/users/01937b6c-8e4f-7a12-90b3-c4d5e6f70819","expiresAtUtc":"2026-11-30T11:19:02Z","onboardingUrl":"https://t.me/aimed_assistant_bot?start=r8mK2vP9xLq4nW7zB1cF6hJ3tY5uN0pQ8sD4gH2jK9w"}
```

#### 2.4.2 `aimed user list`

**Synopsis:**
```text
aimed user list [--status <pending_onboarding|active|suspended|revoked>] [--data-root <path>] [--json]
```

**Behavior:** Reads SQLCipher `control.db` (filtering by `--status` when supplied, or listing all accounts when omitted) and displays account lifecycle state without opening per-user `medical.db` files or exposing clinical PHI.

**Sample Output (Human):**
```text
USER ID                               STATUS               TELEGRAM USER   CHAT ID        CREATED (UTC)          INVITE STATE
01937b6c-8e4f-7a12-90b3-c4d5e6f70819  active               418920311       418920311      2026-11-30T09:49:02Z   redeemed
01937b6d-3a10-7c48-8f21-6b10e4c9d821  pending_onboarding   -               -              2026-11-30T09:52:10Z   expires 2026-11-30T10:22:10Z
01936a10-5b20-7d91-9e14-4d82a109c3b7  suspended            509114208       509114208      2026-11-24T14:05:00Z   redeemed
01932f14-9c02-7e81-a4d0-1a77c0d3f942  revoked              -               -              2026-11-15T18:10:44Z   revoked
```

#### 2.4.3 `aimed invite regenerate`

**Synopsis:**
```text
aimed invite regenerate --user-id <uuid> [--ttl-minutes <int>] [--rebind] [--data-root <path>] [--bot-username <username>] [--json]
```

**Behavior & Exit Semantics:**
- Validates `--user-id <uuid>` is a canonical lowercase 36-char UUID and `--ttl-minutes` (if provided) is in `5..1440` (else exit `2` `InvalidUsage`).
- If `<uuid>` is not found -> exit `4` (`UserNotFound`).
- If account status is `'revoked'` -> exit `5` (`StateConflict`: revoked accounts cannot receive invites).
- If account status is `'active'` or `'suspended'` (or already bound in `telegram_bindings`) and `--rebind` is **not** passed -> exit `5` (`StateConflict`: prevents accidental unbinding of an active Telegram chat).
- In a single `BEGIN IMMEDIATE` transaction in `control.db`: marks all existing unconsumed invites for `<uuid>` as revoked (`revoked_at_utc = now`), deactivates any prior `telegram_bindings` row and resets `accounts.status = 'pending_onboarding'` when `--rebind` is specified, inserts a new UUIDv7 `invite_id` + 32-byte `BLOB` `token_sha256` + `expires_at_utc`, appends a `security_audit_events` row, and prints the fresh single-use deep link.

**Sample Output (Human):**
```text
Invalidated 1 prior invite and generated a new single-use onboarding link.

  User ID:          01937b6d-3a10-7c48-8f21-6b10e4c9d821
  Status:           pending_onboarding
  Invite Expires:   2026-11-30T11:25:00Z (in 30 minutes)

Single-use Telegram onboarding link:
  https://t.me/aimed_assistant_bot?start=K4pQ7vN2xM9wR1tY6uJ8hG3fD5sA0zL9cV4bN7mQ2wE
```

#### 2.4.4 `aimed user revoke`

**Synopsis:**
```text
aimed user revoke --user-id <uuid> [--reason "<text>"] [--purge-vault] [--data-root <path>] [--json]
```

**Behavior:**
- Atomically updates `control.db`: sets `accounts.status = 'revoked'`, `revoked_at_utc = now`, `revocation_reason = <reason>`, marks `telegram_bindings` inactive (`revoked_at_utc = now`), revokes all pending `onboarding_invites`, archives `topic_patient_routes`, appends `security_audit_events`, and increments `allowlist_revision` so `AiMedical.Bot.Host` evicts cached allowlist/session entries before processing the next update.
- Preserves `{DataRoot}/users/{user_id}/` encrypted on disk by default for offline archival; if `--purge-vault` is explicitly supplied, zeroes `vault_kdf_salt` (cryptographic erasure) and deletes `blobs/*.enc` and `medical.db` (`-wal`/`-shm` included).
- Idempotent if account is already `'revoked'` (returns exit `0` unless `--purge-vault` is newly requested and fails IO with exit `6`).

**Sample Output (Human):**
```text
Revoked user access. Active Telegram allowlist binding and pending invites disabled.

  User ID:          01932f14-9c02-7e81-a4d0-1a77c0d3f942
  Status:           revoked
  Revoked At (UTC): 2026-11-30T10:54:18Z
  Vault Retention:  Preserved encrypted on disk (pass --purge-vault to permanently erase)
```

#### 2.4.5 `aimed doctor`

**Synopsis:**
```text
aimed doctor [--offline] [--data-root <path>] [--json]
```

**Validation Matrix:**
1. **`env.telemetry`**: Verifies `COPILOT_TELEMETRY_DISABLED=true`.
2. **`storage.dataroot`**: Verifies `{DataRoot}` exists, is outside git-tracked paths, and enforces owner-only ACLs (`keys/` + `users/*`).
3. **`storage.controldb`**: Opens `{DataRoot}/control.db` via SQLCipher (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`), runs `PRAGMA quick_check;`, and verifies WAL mode + schema migration version.
4. **`storage.uservaults`**: Iterates non-purged `{DataRoot}/users/{user_id}/` directories, verifying HKDF-derived SQLCipher decryption + `PRAGMA quick_check;` on `medical.db` and `blobs/` accessibility without emitting any PHI.
5. **`crypto.keyring`**: Runs in-memory host AEAD root key unwrap/seal validation smoke test.
6. **`harness.copilotsdk`**: Verifies `Microsoft.Copilot.SDK` (`2.0.1`) initialization in `CopilotClientMode.Empty`.
7. **`telegram.botapi`** *(skipped with `WARN` when `--offline` is set)*: Calls `getMe` and `getWebhookInfo` via outbound HTTPS:
   - Confirms token validity (`200 OK`) and `User.Username` case-insensitively equals `TELEGRAM__BOTUSERNAME`.
   - Confirms **`User.HasTopicsEnabled == true`** (Telegram Bot API 9.4 Private-Chat Forum Topics enabled in `@BotFather`, required by ADR-003).
   - Confirms `WebhookInfo.Url` is empty (guaranteeing pure outbound long-polling per ADR-001).

Returns exit code `0` when all required checks pass, or `7` (`DoctorFailed`) if any check fails.

**Sample Output (Human):**
```text
aimed doctor — Operational Readiness Validation
  [PASS] env.telemetry       COPILOT_TELEMETRY_DISABLED=true
  [PASS] storage.dataroot    /srv/aimed (owner-only ACL verified)
  [PASS] storage.controldb   SQLCipher WAL healthy (schema v1, 4 provisioned accounts)
  [PASS] storage.uservaults  4/4 SQLCipher user vaults passed PRAGMA quick_check
  [PASS] crypto.keyring      AES-256-GCM root keyring smoke test passed
  [PASS] harness.copilotsdk  Microsoft.Copilot.SDK 2.0.1 ready (CopilotClientMode.Empty)
  [PASS] telegram.botapi     @aimed_assistant_bot reachable, webhook=none, has_topics_enabled=true

Result: HEALTHY (7/7 checks passed)
```

---

## 3. Telegram Bot Host (`AiMedical.Bot.Host`) — Transport, Resiliency & Concurrency

### 3.1 Outbound Long-Polling Worker (`TelegramPollingHostedService`)

`AiMedical.Bot.Host` runs a single `BackgroundService` (`TelegramPollingHostedService`) driving `TelegramBotClient` (`Telegram.Bot` `22.10.5`) with a custom `IUpdateHandler` (logging exclusively through redacted `ILogger<T>` — `System.Console` is banned in `AiMedical.Bot.Host`):

- **Zero Inbound Surface:** No `Microsoft.AspNetCore` Kestrel listener is registered. Outbound HTTP uses a dedicated `SocketsHttpHandler` (`PooledConnectionLifetime = TimeSpan.FromMinutes(5)`, `ConnectTimeout = TimeSpan.FromSeconds(10)`, `SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13`, HTTP client timeout `45s` wrapping a `30s` `getUpdates` server poll).
- **Startup Handshake:**
  1. Verifies `COPILOT_TELEMETRY_DISABLED=true` and SQLCipher `control.db` / root keyring readiness.
  2. Calls `GetWebhookInfo()`: if a non-empty webhook URL exists, calls `DeleteWebhook(dropPendingUpdates: false)` so long-polling is unblocked.
  3. Calls `GetMe()`: verifies `@<TELEGRAM__BOTUSERNAME>` match and `HasTopicsEnabled == true` (logs structured `Critical` error and stops host if private-chat Forum Topics are disabled in `@BotFather`).
  4. Registers localized bot command menus via `SetMyCommands` (`BotCommandScopeChat` / `BotCommandScopeAllPrivateChats` for `en` and `ru`).
- **Update Filtering:** `ReceiverOptions.AllowedUpdates = [UpdateType.Message, UpdateType.CallbackQuery]`, `Limit = 100`. Non-private updates (`Group`, `Supergroup`, `Channel`) never receive a bot reply and pass only through the Stage 1 group-leak token burn check before immediate silent drop.

### 3.2 Exponential Backoff with CSPRNG Jitter

When `getUpdates` or startup calls encounter transient failures (`HttpRequestException`, socket timeout `TaskCanceledException` while `!stoppingToken.IsCancellationRequested`, HTTP `5xx`, or `ApiRequestException` `429 Too Many Requests`):

- **Rate-Limit Honor:** If `ApiRequestException.ErrorCode == 429` and `Parameters?.RetryAfter is int retryAfterSeconds`, wait `TimeSpan.FromSeconds(retryAfterSeconds) + jitter(250..1000ms)`.
- **Decorrelated Exponential Backoff:** For consecutive failures $n \ge 1$:
  $$\text{ceiling}_n = \min\left(60\,\text{s},\; 1\,\text{s} \times 2^{\min(n - 1, 6)}\right)$$
  $$\text{delay}_n = 0.5 \times \text{ceiling}_n + \text{CSPRNG}\left(0,\; 0.5 \times \text{ceiling}_n\right)$$
  computed via `RandomNumberGenerator.GetInt32` and awaited via `Task.Delay(delay, timeProvider, stoppingToken)`.
- **Reset & Circuit Protection:** A successful `getUpdates` response resets $n \leftarrow 0$. A `401 Unauthorized` response logs a redacted critical alert and enters a `5m` circuit-breaker sleep until credentials are rotated and the service restarts.

### 3.3 Allowlist Gate, Group-Leak Burn, Idempotent `update_id` Deduplication & Per-Chat Turn Lock

Every incoming `Update` passes through a deterministic four-stage pipeline before touching any medical logic:

```text
Telegram getUpdates(offset = high_water_mark + 1)
  │
  ├─► Stage 1: Private-Chat, Group-Leak Burn & Allowlist Gate (control.db + allowlist_revision check)
  │     • If Chat.Type != Private:
  │         - Emit ZERO bot reply (strict silent drop; never sendMessage / sendChatAction / answerCallbackQuery)
  │         - If Message contains an unconsumed `/start <token>` (or `/start@<bot> <token>`),
  │           match BLOB(32) SHA-256 via CryptographicOperations.FixedTimeEquals inside BEGIN IMMEDIATE,
  │           atomically revoke that invite (`revoked_leaked_in_group`), and write `security_audit_events`
  │     • If Chat.Type == Private and sender unbound:
  │         - Allow ONLY exact `/start <43_char_base64url_token>` (5 attempts / 15m / tg_user_id); silent drop otherwise
  │     • If Chat.Type == Private and sender bound `(telegram_user_id, telegram_chat_id) -> user_id`:
  │         - Require `accounts.status == 'active'` (or `'pending_onboarding'` strictly for the `self` onboarding wizard)
  │         - Silent drop on `'suspended'`, `'revoked'`, bot sender, or `SenderChat != null`
  │
  ├─► Stage 2: Idempotent `update_id` Deduplication (`control.db.processed_updates`)
  │     • `INSERT INTO processed_updates(update_id, chat_id, received_at_utc) VALUES (...) ON CONFLICT DO NOTHING`
  │     • If 0 rows inserted (already handled before a crash/network drop), skip side effects immediately
  │     • Retention window: 7 days, pruned hourly via `TimeProvider`
  │
  ├─► Stage 3: Two-Lane Elicitation Intercept (Non-Deadlocking Reply Fast-Path)
  │     • If `(chat_id, message_thread_id)` has an awaiting `PendingElicitationContext` AND update is either:
  │         - a matching `CallbackQuery` (`e:<wizard_id>:...`), OR
  │         - a `Message` reply while the active step awaits text/numeric input (or `/cancel`),
  │       route directly to `PendingElicitationCoordinator` without acquiring the outer turn `SemaphoreSlim`
  │
  └─► Stage 4: Per-Chat Sequential Turn Gate (`KeyedChatTurnLock`)
        • `ConcurrentDictionary<long, RefCountedTurnGate>` keyed by `chat_id`, wrapping `SemaphoreSlim(1, 1)`
        • Serializes concurrent messages, commands, and multi-file uploads within the same chat
        • Optional `400ms` media-group coalescing buffer when `Message.MediaGroupId != null`
        • Max queued turns per chat = `8`; background `sendChatAction` (`typing` / `upload_document`) every `4s`
```

**Why Two-Lane + Per-Chat `SemaphoreSlim(1, 1)`:**
- Serializing normal turns per `chat_id` guarantees that uploading two PDFs back-to-back or sending a follow-up text mid-upload never races on SQLCipher writes, topic creation, or `CopilotSession` turn history.
- Routing mid-turn elicitation button/text answers through Stage 3 prevents self-deadlock when an active turn inside `SemaphoreSlim` suspends on `TaskCompletionSource<ElicitationResult>` waiting for user input.

---

## 4. Deep-Link `/start <token>` Redemption & Initial Onboarding Wizard

### 4.1 Single-Use Redemption Handshake & Non-Private Leak Burn

1. **Non-Private Chat Leak Burn (ADR-007):**
   - If any update arrives with `Chat.Type != ChatType.Private` (`Group`, `Supergroup`, `Channel`), `AiMedical.Bot.Host` emits **zero bot reply** (silent drop).
   - If that non-private message text matches `^/start(?:@[A-Za-z0-9_]+)?\s+([A-Za-z0-9_-]{43})$`, the host computes `byte[32] candidateHash = SHA256.HashData(Encoding.ASCII.GetBytes(token))`, scans unconsumed invites in `control.db.onboarding_invites` via `CryptographicOperations.FixedTimeEquals` inside `BEGIN IMMEDIATE`, atomically marks any matching unconsumed invite as **`revoked_leaked_in_group`** (`revoked_at_utc = now`), and inserts an append-only row into `control.db.security_audit_events`. The leaked link is permanently dead; an operator must issue a new secret via `aimed invite regenerate --user-id <uuid>`.
2. **Private-Chat Redemption:**
   - User taps `https://t.me/<bot_username>?start=<token>` on their mobile device; Telegram opens a `ChatType.Private` chat (`chat.Id == from.Id`, `!from.IsBot`, `SenderChat == null`) and sends `/start <token>`.
   - `AiMedical.Bot.Host` matches `^/start\s+([A-Za-z0-9_-]{43})$`, computes the 32-byte `SHA256` digest, and opens a `BEGIN IMMEDIATE` transaction on `control.db`:
     - Compares `candidateHash` against every active unconsumed row (`consumed_at_utc IS NULL AND revoked_at_utc IS NULL AND expires_at_utc > now`) without early-exit using `CryptographicOperations.FixedTimeEquals(candidateHash, row.TokenSha256)`.
     - Verifies neither `from.Id` nor `chat.Id` is bound to a different account, and that `accounts.status == 'pending_onboarding'`.
     - Marks the invite consumed (`consumed_at_utc = now`, `redeemed_telegram_user_id = from.Id`, `redeemed_telegram_chat_id = chat.Id`), inserts `(telegram_user_id, telegram_chat_id, user_id)` into `control.db.telegram_bindings`, increments `allowlist_revision`, and records `invite_redeemed` in `control.db.security_audit_events`.
     - Immediately deletes the `/start <token>` message (`DeleteMessageAsync`) so the token disappears from Telegram cloud chat history, and starts the `self` onboarding wizard while `accounts.status` remains `'pending_onboarding'`.
3. **Private-Chat Failure Semantics (ADR-002):** Invalid, expired, revoked, or already-consumed tokens from non-allowlisted chats produce **zero bot reply** (silent drop). If an already bound user taps an old `/start` link inside their bound private chat, the bot idempotently resumes incomplete onboarding (if `'pending_onboarding'`) or renders `/whoami` (if `'active'`).

### 4.2 Initial Onboarding Wizard (`self` Patient Creation & Account Activation)

Because `medical.db.patients` enforces `date_of_birth NOT NULL` and `sex_at_birth NOT NULL`, **clinical queries and document uploads remain blocked while `accounts.status == 'pending_onboarding'`**. Immediately after `/start <token>` redemption, the bot detects initial UI language from `Message.From.LanguageCode` (ADR-005) and runs a deterministic, resumable 6-step onboarding state machine (zero LLM involvement required for profile capture):

| Step | Field | Telegram UI Control | Validation & Persistence |
|---:|---|---|---|
| 1 | **Preferred Language** | Inline buttons: `[🇬🇧 English]`, `[🇷🇺 Русский]`, `[🇨🇿 Čeština]`, `[🌐 Other...]` | Stores BCP-47 preference on `control.db.accounts.preferred_lang_tag`; per-turn language mirroring (ADR-005) remains active on every message. |
| 2 | **Date of Birth** | `ForceReplyMarkup` (`YYYY-MM-DD`, e.g., `1988-04-19`) | Deterministic `DateOnly` parse via `TimeProvider`; rejects future dates or age `> 125y`; derives Adult vs Pediatric clinical mode. |
| 3 | **Sex at Birth** | Inline buttons: `[Female]`, `[Male]`, `[Intersex / Unknown]` | Validated against `'female' | 'male' | 'intersex' | 'unknown'` (with localized note explaining lab reference-interval & eGFR equation usage). |
| 4 | **Baseline Height & Weight** | `ForceReplyMarkup` (`178 cm, 74.5 kg` — accepts `.` or `,` decimals) | Validates physiological bounds (`height_cm: 20..260`, `weight_kg: 0.3..450`); staged for initial `anthropometrics_timeseries` row. |
| 5 | **Allergies & Intolerances** | Inline `[✅ No Known Allergies (NKDA)]` or `[✍️ Enter Allergies]` (`ForceReply`) | Captures explicit `NKDA` status or structured allergy list. |
| 6 | **Confirmation & Activation** | Summary card + `[✅ Confirm Profile]` / `[✏️ Edit Field]` | Generates 36-char lowercase UUIDv7 `patient_id` (`Guid.CreateVersion7().ToString("D")`), inserts the primary `self` row into `medical.db.patients` (`relationship = 'self'`, `date_of_birth` `NOT NULL`, `sex_at_birth` `NOT NULL`) + initial `anthropometrics_timeseries` row, inserts the General topic route `(telegram_chat_id, message_thread_id = 0) -> patient_id` into `control.db.topic_patient_routes`, and flips `control.db.accounts.status` from `'pending_onboarding'` to `'active'`. Pins the `/whoami` patient header card and displays the **Telegram Auto-Delete & Mobile Privacy Checklist** (`24h`–`7d` chat auto-delete timer, lock-screen preview off, save-to-gallery off). |

---

## 5. Dependants, Private-Chat Forum Topics (Bot API 9.4) & Command Contracts

### 5.1 Topic-to-Patient Isolation Invariants (ADR-003 & ADR-007)

Telegram Bot API 9.4 supports native Forum Topics inside `private` chats when `has_topics_enabled` is enabled for the bot. `AiMedical.Bot.Host` enforces strict `1:1` patient routing solely through `control.db`:

- **Canonical Routing Table (`control.db.topic_patient_routes`):**
  - Topic routing lives **exclusively** in `control.db.topic_patient_routes` (`UNIQUE (telegram_chat_id, message_thread_id) -> patient_id`, where `0` represents the General topic bound to the primary `self` patient; `medical.db` contains **no** topic routing table).
  - Every household dependant **must** occupy a dedicated Private-Chat Topic (`message_thread_id > 0`) created by the bot via `createForumTopic`.
- **Unbound Topic Guard (Fail-Closed):** If a user manually creates a Topic in the Telegram client UI whose `(telegram_chat_id, message_thread_id)` has no `'active'` row in `control.db.topic_patient_routes`, the bot **blocks clinical execution and file ingestion** (never falling back to `self`), records `unmapped_topic_blocked` in `control.db.security_audit_events`, and renders an inline selector: `[🔗 Bind to Existing Patient]` / `[➕ Register New Dependant Here]`.
- **Per-Topic Context Header:** Every Topic maintains a **pinned context banner**, and every clinical response or wizard card prepends a single-line active patient header in the user's language, e.g.:
  - `👤 Alex (Self · 38y · Male)`
  - `🧒 Maya (Child · 6y 4m · Female · Pediatric Mode · Wt: 21.4 kg [2026-11-12])`
- **Harness & Pediatric Isolation (`IPatientClinicalScope` / `PatientExecutionScope`):**
  - `AiMedical.Bot.Host` resolves `(telegram_chat_id, message_thread_id)` from `control.db.topic_patient_routes` into a sealed `PatientExecutionScope` (`IPatientClinicalScope` in `AiMedical.Domain`) binding `(UserId, PatientId)` before invoking `AiMedical.Harness`.
  - `CopilotSession` instances are keyed `1:1` by `(UserId, PatientId)` in `CopilotClientMode.Empty` — messages in `🧒 Child: Maya` never enter `self`'s session context.
  - `UserId` and `PatientId` are closure-bound inside C# tool handlers via `IPatientClinicalScope`; LLM tool JSON schemas omit user/patient IDs so the model cannot query cross-patient rows.
  - When `Age < 18` years (derived deterministically from `DateOfBirth` and `TimeProvider` or specimen collection timestamp), `AiMedical.ClinicalEngine` automatically switches to **Pediatric Clinical Mode** (pediatric LOINC reference intervals, Bedside Schwartz eGFR, WHO/CDC growth Z-scores, FIB-4 pediatric block, and `mg/kg` dosing bounds requiring a fresh weight measurement).

### 5.2 Slash Command Reference

| Command | Allowed Topic Scope | Contract & Side Effects |
|---|---|---|
| `/start <token>` | Private chat (unauthenticated redemption) | Verifies 32-byte `SHA-256` token digest via `CryptographicOperations.FixedTimeEquals` in `control.db`, binds `(telegram_user_id, telegram_chat_id)`, deletes `/start` message, and launches the `self` onboarding wizard (which inserts `medical.db.patients` and activates the account upon completion). |
| `/dependant add` | Any Topic in active allowlisted chat | Runs guided dependant wizard -> calls `createForumTopic` (e.g., `🧒 Child: <Name>`) -> inserts UUIDv7 `patient_id` in `medical.db.patients` and `(telegram_chat_id, message_thread_id) -> patient_id` in `control.db.topic_patient_routes` -> pins `/whoami` header inside the new Topic. |
| `/patients` | Any Topic in active allowlisted chat | Lists all household patients (`self` + dependants) with relationship, age, `Adult`/`Pediatric` mode, bound Topic title, document count, and latest lab date, plus `[➕ Add Dependant]` button. |
| `/whoami` | Current Topic (`message_thread_id`) | Renders full active patient context card for the current Topic: Display Name, Relationship, DOB & exact age, Sex at Birth, Clinical Mode, latest Weight/Height + timestamp, Allergies, Document count, Language, and `message_thread_id`. |
| `/export` | Current Topic (`message_thread_id`) | Prompts `[📦 Current Patient (<Name>)]` or `[🏠 Entire Household]`, then streams a portable archive (`manifest.json`, longitudinal labs CSV/JSON, clinical summary Markdown, and optional decrypted original PDFs) directly into the Topic with SHA-256 digest. |
| `/delete_document` | Current Topic (`message_thread_id`) | Lists ingested documents belonging **only** to the active Topic's `PatientId` via paginated inline buttons; requires 2-step inline confirmation (`[🗑 Confirm Permanent Delete]` / `[✖️ Cancel]`); purges SQLCipher observations/citations and unlinks `{blob_id}.enc`. |
| `/cancel` | Current Topic (`message_thread_id`) | Cancels any active onboarding, `/dependant add`, document quarantine prompt, or `OnElicitationRequest` wizard in that Topic. |

### 5.3 `/dependant add` Topic Creation Flow

1. User invokes `/dependant add` (or taps `[➕ Add Dependant]` from `/patients`).
2. Wizard collects:
   - **Relationship:** `[🧒 Child]`, `[🧑 Spouse / Partner]`, `[🧓 Parent]`, `[👤 Other Dependant]`
   - **Display & Legal Full Name:** e.g., `Maya` / `Maya Petrova`
   - **Date of Birth (`YYYY-MM-DD`):** e.g., `2020-07-14` (`NOT NULL`; automatically activates `Pediatric Mode` if `< 18y`)
   - **Sex at Birth:** `[Female]`, `[Male]`, `[Intersex / Unknown]` (`NOT NULL`)
   - **Baseline Height & Weight:** Mandatory before completion when `Age < 18y` so Bedside Schwartz eGFR and `mg/kg` safety checks have an anchored measurement.
   - **Known Allergies:** `[✅ NKDA]` or structured allergy list.
3. Upon `[✅ Create Patient Topic]`:
   - Generates lowercase 36-char UUIDv7 `newPatientId = Guid.CreateVersion7().ToString("D")` and `routeId = Guid.CreateVersion7().ToString("D")`.
   - Calls Telegram Bot API 9.4 `CreateForumTopic(chatId, name: "🧒 Child: Maya")` (selecting prefix icon from relationship/age: `🧒 Child: <Name>`, `🧑 Spouse: <Name>`, `🧓 Parent: <Name>`, `👤 Dependant: <Name>`).
   - Inserts the `patients` (+ baseline `anthropometrics_timeseries`) row in `medical.db` and inserts `topic_patient_routes(routeId, userId, chatId, topic.MessageThreadId, newPatientId)` + `topic_route_bound` audit event in `control.db` (rolling back cleanly if either write fails).
   - Sends and pins the `/whoami` safety header card inside `message_thread_id = topic.MessageThreadId`, and replies in the originating thread with a confirmation pointing to the new `🧒 Child: Maya` Topic.

---

## 6. Interactive Elicitation UI (`Interaction.OnElicitationRequest`)

When a `Microsoft.Copilot.SDK` specialist needs structured clinical clarification mid-turn (e.g., symptom onset, fever maximum, fasting status for a glucose/lipid lab, pregnancy/lactation status), the SDK fires `Interaction.OnElicitationRequest` with a JSON Schema object. `TelegramElicitationBridge` translates this schema into native Telegram messages inside the patient's `message_thread_id` with **zero web views or external HTTPS endpoints**:

### 6.1 JSON Schema to Native Telegram Control Mapping

| JSON Schema Property Shape | Native Telegram UI Rendering | Input Parsing & Validation |
|---|---|---|
| `type: "boolean"` | 2 inline buttons: `[✅ Yes]` `[❌ No]` | Callback resolves `true` / `false`. |
| `type: "string"`, `enum` (`1..8` values) | Vertical inline keyboard buttons (localized labels mapped back to canonical schema enum values) | Callback index maps to exact `enum[i]`. |
| `type: "string"`, `enum` (`> 8` values) | Paginated inline keyboard (`6` items/page + `[◀️ Prev]` `[1/N]` `[Next ▶️]`) | Page flips edit existing message via `EditMessageReplyMarkup`. |
| `type: "array"`, `items.enum` | Multi-select inline checklist (`[☑️ ...]` / `[⬜ ...]`) + `[✔️ Confirm Selection]` | Toggles state in server memory, edits keyboard in place, submits array on confirm. |
| `type: "number"` or `"integer"` | Localized prompt with `[minimum..maximum]` + unit hint + `ForceReplyMarkup` (`Selective = true`) | Normalizes `,` and `.` decimal separators (`38,5` -> `38.5`), enforces `minimum`/`maximum`/`multipleOf`; re-prompts inline on out-of-range input. |
| `type: "string"` (`format: "date"` or free text) | `ForceReplyMarkup` with `InputFieldPlaceholder` + `[⏭ Skip]` if optional | Enforces `maxLength` (default cap `1000` chars) or ISO date parse. |

Every elicitation prompt includes a `[✖️ Cancel]` button (mapping to `ElicitationAction.Cancel`) and prepends the compact patient context header (`🧒 Maya · Question 2 of 3`) so the user always sees *which* patient the question refers to.

### 6.2 Compact 64-Byte `callback_data` Envelope

Telegram strictly limits `InlineKeyboardButton.CallbackData` to **`1..64` UTF-8 bytes**. PHI, field names, and enum strings are **never** serialized into `callback_data`. All inline callbacks use compact server-indexed tokens:

```text
Format:  <ns>:<state_id_8hex>:<step_u8>:<op>:<arg>
Example: e:7c4a91f0:1:s:3        (16 bytes -> Elicitation wizard 7c4a91f0, step 1, select option 3)
         e:7c4a91f0:2:t:4        (16 bytes -> Toggle multi-select option 4)
         e:7c4a91f0:2:ok         (15 bytes -> Confirm multi-select)
         doc:b91e02a4:route:2    (20 bytes -> Route mismatched PDF b91e02a4 to patient slot 2)
         del:4f82c109:confirm    (20 bytes -> Confirm /delete_document for staged action 4f82c109)
```

Server-side state validates `(telegram_user_id, telegram_chat_id, message_thread_id)` ownership and `expires_at_utc` (`15m` TTL for live elicitations) on every `CallbackQuery`, always calling `AnswerCallbackQuery` within `2s` and replacing stale keyboards with localized completion badges (`✓ Selected: Fasting (12h)`).

---

## 7. Document Upload, Encrypted Vault Streaming & Server-Side Charting

### 7.1 Streaming Upload & AEAD Vault Persistence

1. **Accepted Attachments:**
   - `Message.Document`: `application/pdf`, `image/png`, `image/jpeg`, `image/webp`, `image/tiff` (verified by magic header bytes, not filename extension alone).
   - `Message.Photo`: Selects largest `PhotoSize`; if `Message.MediaGroupId` is present, buffers up to `400ms` (max `10` pages) into one multi-page document ingestion bundle.
   - **Size Guard:** Telegram Bot API `getFile` caps downloads at `20 MB`. Files `> 20 MB` are rejected before download with localized guidance to split or export the original digital PDF.
2. **Zero-Temp-File Encrypted Streaming (`{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`):**
   - Generates a lowercase 36-char UUIDv7 `blob_id` (`Guid.CreateVersion7().ToString("D")`), calls `GetFile(fileId)`, and streams `DownloadFile` directly through a chained `IncrementalHash(SHA256)` + `AES-256-GCM` authenticated encryption stream (per-user HKDF-SHA256 blob key derived from the host root keyring with AEAD associated data) straight to `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc`.
   - Raw uploaded files live **exclusively** at `{DataRoot}/users/{user_id}/blobs/{blob_id}.enc` (with quarantine vs. verified lifecycle state tracked in `medical.db` via `document_intake_staging` and `clinical_documents`). Plaintext PDF/image bytes exist **only in memory** during text/vision extraction, are zeroed immediately afterward (`CryptographicOperations.ZeroMemory`), and are never written unencrypted to `{DataRoot}` or OS temp directories.
   - Once encrypted in the local vault, the bot deletes the raw uploaded attachment message from Telegram chat (`DeleteMessageAsync`) to minimize Telegram cloud retention.
3. **Content-Hash Deduplication:**
   - Queries `medical.db.clinical_documents` for `(patient_id, blob_sha256_hex)`. Duplicate uploads short-circuit extraction, unlink the redundant `.enc` blob, and reference the existing document summary.

### 7.2 PDF Name + Date-of-Birth Mismatch Guard (ADR-003 & ADR-007)

Clinical PDFs frequently contain household members' results (e.g., a parent accidentally dropping a child's Czech or Russian lab PDF into the parent's `self` Topic). Before **any** extracted lab observation, vital, or diagnosis is committed to longitudinal tables:

1. Deterministic C# identity verification (`PatientDocumentIdentityMatcher` in `AiMedical.ClinicalEngine`) compares extracted `(DocumentPatientName, DocumentDateOfBirth)` against the active Topic's bound `Patient`:
   - Normalizes Unicode NFC/NFKD, strips diacritics (`Nováková` == `Novakova`), applies bidirectional Cyrillic/Latin phonetic transliteration (`Петров` <-> `Petrov`), derives `DateOnly` in-memory when a localized birth number encodes DOB without **ever** logging or persisting national ID strings, parses localized date formats (`DD.MM.YYYY`, `YYYY-MM-DD`), and compares exact `DateOfBirth`.
2. **Outcome Matrix (Hard DOB Block Invariant):**
   - **Verified Match** (`DocumentDateOfBirth == ActivePatient.DateOfBirth` AND normalized surname/given-name or verified alias matches): Commits `clinical_documents` + `lab_observations` in `medical.db` under active `PatientId`, logs `pdf_identity_verified` in `control.db.security_audit_events`, and proceeds with `AiMedical.ClinicalEngine` + multi-specialist analysis.
   - **Explicit Date-of-Birth Conflict (`DocumentDateOfBirth != null && DocumentDateOfBirth != ActivePatient.DateOfBirth`) — Strictly Non-Overridable:**
     - **Hard-blocks import into the active patient.** Zero rows are written to `clinical_documents` or `lab_observations` for `ActivePatient`, and **no `"Import Anyway"` override into the active patient is ever permitted or rendered** (ADR-003 & ADR-007).
     - Quarantines the staging record in `medical.db.document_intake_staging` (retaining encrypted `{blob_id}.enc`), logs `pdf_identity_quarantined` in `control.db.security_audit_events`, checks whether `(DocumentPatientName, DocumentDateOfBirth)` matches another household `Patient` in `medical.db.patients`, and renders **only** these safe resolution buttons:
       - `[Route to Matching Dependant Topic]` *(shown when matched to an existing household patient, e.g., `🧒 Child: Maya` — re-binds AEAD metadata, commits observations under `Maya`'s `PatientId`, and posts the clinical report inside `Maya`'s bound Topic from `control.db.topic_patient_routes`)*
       - `[Create New Dependant Profile]` *(launches pre-filled `/dependant add` flow to provision a dedicated Topic and route the quarantined upload there)*
       - `[Discard Upload]` *(purges `document_intake_staging` and unlinks `{blob_id}.enc` immediately)*
   - **Minor Name Spelling / Transliteration Variance with Matching DOB** (`DocumentDateOfBirth == ActivePatient.DateOfBirth`, normalized name similarity below auto-match threshold):
     - Quarantines before commit (`name_variant_same_dob`) and offers `[✅ Confirm for <ActivePatientName> & Save Alias]`, `[Route to Matching Dependant Topic]` (if another household profile shares DOB, e.g., twins), or `[Discard Upload]`.
   - **Absent DOB on Document** (`DocumentDateOfBirth == null`, e.g., cropped lab image without header):
     - Quarantines before commit (`missing_header_identity`) and offers `[✅ Confirm Belongs to <ActivePatientName>]`, `[Route to Matching Dependant Topic]`, `[Create New Dependant Profile]`, or `[Discard Upload]`.

### 7.3 Server-Side Longitudinal Biomarker & Weight Charting (In-Memory PNG)

Longitudinal charts are rendered **100% server-side in-process** strictly into an **in-memory PNG `MemoryStream`** (never calling external charting SaaS endpoints and **never writing unencrypted `.png` files to disk**, per ADR-007) and delivered into the patient's Topic via `SendPhoto` (`message_thread_id`, `ProtectContent = true`):

1. **Longitudinal Biomarker Trend Chart:**
   - **Data Integrity:** Plots only observations sharing a canonical **LOINC** code and specimen matrix whose units have been deterministically harmonized by `AiMedical.ClinicalEngine` (e.g., `mmol/L` vs `mg/dL`, `ukat/L` vs `U/L`). If an analyte changed non-comparable assay methodology or incompatible units, series are plotted as distinct visually separated segments/facets rather than connected by a misleading line.
   - **Visual Elements:** True proportional calendar X-axis (`SpecimenCollectedAtUtc`), shaded age/sex-specific reference interval band (pediatric age-stepped band when `Age < 18y`), high-DPI (`2x`, `1200×720 px`) crisp typography supporting Latin + Cyrillic glyphs, explicit abnormal point markers (`▲ H` / `▼ L`), patient context subtitle (`👤 <Name> · <Analyte> (<CanonicalUnit>)`), and localized labels matching the user's conversation language (ADR-005).
2. **Weight, BMI & Pediatric Growth Chart:**
   - **Adult Mode (`Age >= 18y`):** Plots longitudinal weight (`kg`) and BMI (`kg/m²`) trajectory with baseline/delta annotations.
   - **Pediatric Mode (`Age < 18y`):** Overlays the child's measured weight-for-age, stature-for-age, or BMI-for-age points onto deterministic WHO/CDC age-and-sex percentile curves (`P3`, `P15`, `P50`, `P85`, `P97`) with exact Z-scores computed by `AiMedical.ClinicalEngine`.
3. **Invocation Contract (Preserving ADR-007 DAG):** Specialists inside `AiMedical.Harness` never generate image bytes, plotting code, or direct `AiMedical.Storage` calls; they invoke a `PatientExecutionScope`-bound `AiMedical.Domain` tool (`request_longitudinal_chart` with `{ analyteLoinc | metricType, dateRange }`). `AiMedical.Bot.Host` coordinates `AiMedical.Storage` + `AiMedical.ClinicalEngine` to render the verified in-memory PNG stream and attaches it alongside the verified `GroundedClinicalAdviceDto` (`EntailmentVerdictDto` approved) narrative summary.

---

## 8. Structured Observability & PHI Redaction Guarantees

- **Permitted Structured Log Fields:** `TimestampUtc`, `LogLevel`, `EventId`, `UserId` (36-char lowercase UUIDv7), `PatientId` (36-char lowercase UUIDv7), `UpdateId`, `MessageThreadId`, `CommandOrFlow`, `LoincCodesCount`, `DurationMs`, `RetryAttempt`, `ExceptionType`.
- **Strictly Redacted / Forbidden in Logs:** `TELEGRAM__BOTTOKEN`, raw `/start <token>`, `TelegramUserId`/`Username` in info logs, message bodies, callback labels, patient names, DOBs, national IDs, PDF filenames, OCR text, lab numeric values, and file paths containing user display names.
- **Immutable Security Audit Trail (`control.db.security_audit_events`):** Security-sensitive lifecycle events (`account_provisioned`, `account_status_changed`, `invite_issued`, `invite_redeemed`, `revoked_leaked_in_group`, `unauthorized_update_dropped`, `unmapped_topic_blocked`, `topic_route_bound`, `topic_route_archived`, `pdf_identity_verified`, `pdf_identity_quarantined`, `pdf_identity_rerouted`, `pdf_identity_confirmed_alias`, `pdf_identity_discarded`, `document_deleted`, `vault_exported`) are recorded append-only with `TimeProvider` UTC timestamps and zero PHI.
