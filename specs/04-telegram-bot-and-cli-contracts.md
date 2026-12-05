# Spec 04 — Telegram Bot Host & Admin Provisioning CLI Contracts

- **Status:** Approved Specification (ADR-007, ADR-008, ADR-009, ADR-010 & ADR-011 Aligned)
- **Date:** 2026-11-30
- **Owner:** `backend` (`AiMedical.Cli`, `AiMedical.Bot.Host`); ADR-007 & ADR-010 revisions by `devrel`
- **Aligned Decisions:** ADR-001 (Zero-Inbound-Port Topology), ADR-002 (Single-Use Deep-Link Onboarding & Vault Isolation), ADR-003 (Household Dependants & Private-Chat Topics), ADR-004 (`Microsoft.Copilot.SDK` Harness), ADR-005 (Language Mirroring), ADR-006 (`.NET 10` Analyzer & PHI Guardrails), ADR-007 (Canonical Cross-Spec & Scaffold Contract Alignment), ADR-008 (Pluggable LLM Inference Backends), ADR-009 (Personal Trainer Dedicated Forum Topic, Training Diary & Read-Only Medical Safety Context), ADR-010 (Post-Review Canonical Alignment for Inference Backends & Personal Trainer), ADR-011 (Production Linux Release Pipeline, `--data-root` Precedence & `System.CommandLine`)

---

## v2 Override — Natural-Language Interaction (2026-12-05)

**Implemented for v2 release.** This contract supersedes the user-facing slash-command requirements elsewhere in this specification and the earlier v1 specifications.

- **No command vocabulary for users:** All Telegram workflows must be available through ordinary conversation, including onboarding questions, patient selection, training goals and plans, workout logging, document interpretation, longitudinal comparisons, charts, specialist consultation, help, and cancellation. Users must never need to type `/trainer start`, `/chart`, `/consult`, or another slash command to complete a workflow.
- **Context-aware routing:** Interpret the message together with the active patient, specialist, conversation, and pending action. Do not require a separate trainer activation command or discard the original request when routing to a specialist. Understand paraphrases in English, Russian, and Czech rather than replacing slash commands with a fixed set of magic phrases.
- **Clarify before acting:** Ask a short natural-language question when the patient, requested action, or parameters are ambiguous. Keep patient isolation, authorization checks, medical safety gates, and explicit confirmation for sensitive changes. Natural-language intent is not authorization.
- **Conversational confirmations:** Accept explicit natural-language confirmation, rejection, and correction of the identified pending action. Inline buttons may remain optional shortcuts, but must not be the only way to proceed. Bind confirmations to the requesting user, patient, and pending action; an ambiguous "yes" must not commit an unrelated draft.
- **No command-driven guidance:** Welcome messages, help, error replies, and the Telegram command menu must not instruct users to use slash commands for product features. Telegram-generated `/start <token>` invitation payloads remain a transport-level onboarding mechanism, not a command users must compose. The operator's local `aimed` CLI is unaffected.
- **Cancellation and long-running work:** Ordinary requests such as "stop" or "cancel that" must cancel the relevant pending task without waiting for its reasoning loop to finish. Acknowledgments and follow-up questions must remain conversational.

**Acceptance:** End-to-end bot scenarios must demonstrate a first training request without prior activation, subsequent workout logging, a requested biomarker chart, specialist consultation, patient clarification, extraction confirmation/correction, and cancellation using only ordinary messages and uploaded files. Verify paraphrases and multi-turn context in EN / RU / CS, including ambiguous patient references and stale confirmations. Tests must exercise the actual dispatcher and persisted effects, not only an intent classifier.

---

## 1. Runtime Topology, Assembly Boundaries & Configuration Contract

`ai-medical` runs entirely on a private home server behind NAT with **zero inbound ports, webhooks, reverse proxies, tunnels, or hosted Mini Apps** (ADR-001). Two executable `.NET 10` composition roots share `{DataRoot}` under the strict ADR-007, ADR-010 & ADR-011 Clean Architecture DAG:

1. **`AiMedical.Cli` (`AssemblyName=aimed`)** — Offline operator CLI executed locally by the host administrator to provision per-user vaults, manage single-use onboarding invites in SQLCipher-encrypted `{DataRoot}/control.db`, revoke access, and run operational validation checks (`aimed doctor`). References **only** `AiMedical.Domain` and `AiMedical.Storage` as project dependencies (**never** `AiMedical.Harness` or `Microsoft.Copilot.SDK`).
   - **Canonical CLI Parser (`System.CommandLine` `3.0.0`, ADR-011):** Microsoft's official `System.CommandLine` (`3.0.0`, centrally pinned in `Directory.Packages.props`) is the canonical command-line parser for **both** `AiMedical.Cli` (`aimed`) and `AiMedical.Bot.Host` (`--data-root <path>`, `-h|--help`, `--version`), and is **strictly forbidden** (enforced by `AiMedical.Architecture.Tests`) in `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, and `AiMedical.Harness`.
   - **Entra ID Verification (`Azure.Identity`, ADR-010):** `Azure.Core` and `Azure.Identity` (centrally pinned in `Directory.Packages.props`) are permitted in `AiMedical.Harness`, `AiMedical.Bot.Host`, and `AiMedical.Cli` (enabling `aimed doctor` to verify Microsoft Entra ID token acquisition via `DefaultAzureCredential`), and are strictly forbidden in `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, and `AiMedical.Storage`.
2. **`AiMedical.Bot.Host`** — Long-running `Microsoft.Extensions.Hosting` worker service maintaining outbound HTTPS (`TLS 1.2+` on TCP `443`) long-polling to `api.telegram.org` via `Telegram.Bot` (`22.10.5`). References **only** `AiMedical.Domain`, `AiMedical.Harness`, and `AiMedical.Storage`, and parses startup CLI arguments (`--data-root <path>`, `-h|--help`, `--version`) via `System.CommandLine` (`3.0.0`) prior to building the host container.
   - `AiMedical.Harness` references **only** `AiMedical.Domain`, `AiMedical.ClinicalEngine`, and `AiMedical.Grounding` (**never** `AiMedical.Storage`). `AiMedical.Bot.Host` bridges persistence and rendering into the harness per turn via `AiMedical.Domain` port contracts (`IPatientClinicalScope` / `PatientExecutionScope`, `ITrainerPatientScope`, `GroundedClinicalAdviceDto`, `TrainingRoutineProposalDto`, `EvidenceChunk`, `EntailmentVerdictDto`).
   - `AiMedical.Storage` references **only** `AiMedical.Domain` and implements SQLCipher persistence via `Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher`.

### 1.1 Environment & `IOptions<T>` Binding (`TelegramOptions`, `AiMedOptions` & `LlmInferenceOptions`)

Configuration loads from environment variables (and local gitignored `.env` in development, never committed) validated at startup via `AddOptionsWithValidateOnStart<T>()`. All enum-backed `LlmInferenceOptions` values bind canonical `snake_case` tokens (ADR-010):

| Environment Variable | Bound Property | Default | Required | Validation Rule |
|---|---|---|---|---|
| `TELEGRAM__BOTTOKEN` | `TelegramOptions.BotToken` | — | Host (CLI optional except `doctor`) | Matches `^\d{6,12}:[A-Za-z0-9_-]{30,64}$`; redacted from all logs/exceptions. |
| `TELEGRAM__BOTUSERNAME` | `TelegramOptions.BotUsername` | — | Yes | Matches `^[A-Za-z][A-Za-z0-9_]{3,30}[Bb][Oo][Tt]$` (without leading `@`). |
| `AIMED__DATAROOT` | `AiMedOptions.DataRoot` | `/var/lib/aimed` (Linux) / `%ProgramData%\AiMedical` (Windows) / `./data` (`Development`) | Optional (3-tier precedence, ADR-011) | Overridden by `--data-root <path>`; canonicalized absolute path outside repository git index. |
| `AIMED__INVITETTLMINUTES` | `AiMedOptions.InviteTtlMinutes` | `30` | No | Integer in `[5, 1440]`. |
| `COPILOT_TELEMETRY_DISABLED` | Process env | `true` | Yes | Must evaluate to `true` or `1`; `AiMedical.Bot.Host` refuses startup otherwise. |
| `AIMED__INFERENCE__MODE` | `LlmInferenceOptions.Mode` | `copilot` | Yes | `snake_case` enum (`LlmInferenceMode`): `'copilot' \| 'openai_compatible' \| 'azure_foundry'` (ADR-008 & ADR-010). |
| `AIMED__INFERENCE__BASEURL` | `LlmInferenceOptions.BaseUrl` | `null` | Required when `Mode != copilot` | Remote endpoints **must** use absolute `https://` (e.g., `https://vllm.internal.example/v1`, `https://<resource>.openai.azure.com/openai/v1/`, `https://<host>/models`, `https://<resource>.openai.azure.com`, or `https://<host>/api/projects/<project>`). Cleartext `http://` is permitted **only** for verified loopback hosts (`127.0.0.1`, `[::1]`, `localhost`) when `AllowLoopbackHttp == true` (with `AllowAutoRedirect = false`); non-loopback `http://` is always rejected. |
| `AIMED__INFERENCE__ALLOWLOOPBACKHTTP` | `LlmInferenceOptions.AllowLoopbackHttp` | `false` | No | `bool AllowLoopbackHttp = false`; explicit opt-in permitting cleartext `http://` strictly to verified loopback addresses (`127.0.0.1`, `[::1]`, `localhost`) for co-located Ollama / Foundry Local runtimes. |
| `AIMED__INFERENCE__MODEL` | `LlmInferenceOptions.Model` | SDK default (`copilot`) | Required when `Mode != copilot` | Non-empty primary specialist model or Foundry deployment identifier bound to `Inference.Providers["primary"]`. |
| `AIMED__INFERENCE__VERIFIERMODEL` | `LlmInferenceOptions.VerifierModel` | Distinct verifier model | Recommended (`Mode == copilot`) / Required (`Mode != copilot`) | Distinct model/deployment identifier (`!string.Equals(Model, VerifierModel, OrdinalIgnoreCase)`) bound to `Inference.Providers["verifier"]` for cross-model `OnAgentStop` entailment & safety verification. |
| `AIMED__INFERENCE__WIREAPI` | `LlmInferenceOptions.WireApi` | `responses` | No | `snake_case` enum (`WireApi`): `'responses' \| 'completions'`; mapped onto OpenAI-compatible & Foundry v1 `NamedProviderConfig.WireApi`. |
| `AIMED__INFERENCE__AUTH` | `LlmInferenceOptions.Auth` | `none` (`copilot`) / `entra_id` (`azure_foundry`) | Required when `Mode != copilot` | `snake_case` enum (`InferenceAuthMode`): `'entra_id' \| 'api_key' \| 'none'`; `'none'` is rejected unless `Mode == copilot` or loopback `AllowLoopbackHttp == true`. |
| `AIMED__INFERENCE__APIKEY` | `LlmInferenceOptions.ApiKey` | `null` | Required iff `Auth == api_key` | Non-empty secret supplied via OS secret store / untracked `.env` (per-role overrides via `AIMED__INFERENCE__PROVIDERS__<ROLE>__APIKEY`); redacted from logs/exceptions and zeroed on disposal. Never place real keys or `sk`-prefixed strings in specs/tests (use `TEST_REDACTED_API_KEY_PLACEHOLDER`, ADR-010). |
| `AIMED__INFERENCE__AZUREAPIVERSION` | `LlmInferenceOptions.AzureApiVersion` | `null` | Optional (`azure_foundry`) | Explicit `Azure.ApiVersion` override applied when `BaseUrl` resolves to `Type = "azure"` (native Azure resource root `https://<resource>.openai.azure.com` or Foundry project URL `https://<host>/api/projects/<project>`). |
| `AZURE_TOKEN_CREDENTIALS` | Process env (`Azure.Identity`) | `null` (standard chain) | Optional (`Auth == entra_id`) | Selects `DefaultAzureCredential` credential source (`dev`, `prod`, `managedidentity`, `azurecli`, etc.) for keyless Entra ID `BearerTokenProvider` (`https://ai.azure.com/.default`). |

#### `LlmInferenceOptions` -> `Microsoft.Copilot.SDK` v2 `CreateSessionOptions` Mapping & ZDR Policy (ADR-008 & ADR-010)

`AiMedical.Harness` translates `LlmInferenceOptions` (`bool AllowLoopbackHttp = false`, `snake_case` enum bindings `copilot | openai_compatible | azure_foundry`, `responses | completions`, `entra_id | api_key | none`) into `CreateSessionOptions` without changing specialist definitions, tool closures, `OnElicitationRequest`, or `OnAgentStop` verification hooks:

1. **`copilot` (Default):** Sets `GitHub.Capi.Enabled = true` and routes primary specialists (`Model`) and the `OnAgentStop` verifier (`VerifierModel`) through the authenticated GitHub Copilot subscription.
2. **`openai_compatible`:** Sets `GitHub.Capi.Enabled = false` and populates `SessionInferenceOptions` (`Inference.Providers["primary"]` and `Inference.Providers["verifier"]`) using `NamedProviderConfig` with `Type = "openai"`, `BaseUrl` (`https://` required for all non-loopback hosts, e.g., `https://vllm.internal.example/v1`; loopback `http://` gated by `AllowLoopbackHttp == true`), `WireApi = "responses" | "completions"`, and `ApiKey` (`Auth == "api_key"`) or keyless loopback (`Auth == "none"`), supporting OpenAI, LiteLLM, vLLM, Ollama, Foundry Local, and OpenRouter.
3. **`azure_foundry`:** Sets `GitHub.Capi.Enabled = false` and resolves `NamedProviderConfig.Type` deterministically from `BaseUrl` (ADR-010):
   - **`/openai/v1/` & Foundry `/models` routes -> `Type = "openai"`:** When `BaseUrl` targets an `/openai/v1/` path (e.g., `https://<resource>.openai.azure.com/openai/v1/`) **or** an Azure AI Foundry `/models` v1 endpoint (e.g., `https://<host>/models`), sets `Type = "openai"` and `WireApi = "responses" | "completions"` (`Azure = null`).
   - **Native Azure resource or Foundry project URL -> `Type = "azure"`:** When `BaseUrl` targets a native Azure OpenAI resource root (`https://<resource>.openai.azure.com`) **or** an Azure AI Foundry project URL (`https://<host>/api/projects/<project>`), sets `Type = "azure"`, `WireApi = "responses" | "completions"`, and optional `Azure.ApiVersion = LlmInferenceOptions.AzureApiVersion`.
   - **Authentication:** When `Auth == "entra_id"`, `AiMedical.Harness` wires a keyless `BearerTokenProvider` backed by `Azure.Core` (`1.65.0`) + `Azure.Identity` (`1.21.0`) `DefaultAzureCredential` requesting scope `https://ai.azure.com/.default` (honoring `AZURE_TOKEN_CREDENTIALS`); when `Auth == "api_key"`, sets `ApiKey`.
4. **Zero-Data-Retention (ZDR) & Pre-Inference PII Scrubbing (ADR-010):**
   - Operators targeting any external `openai_compatible` or `azure_foundry` endpoint **must** enable **Zero-Data-Retention (ZDR)** on the provider (disabling prompt/completion storage, abuse-monitoring human review/logging, and model-training reuse).
   - Across all inference modes, `AiMedical.Harness` scrubs direct PII identifiers (patient legal names, exact dates of birth, national IDs, street addresses, and phone/email contact details) prior to LLM prompt dispatch, while Zone C biomedical grounding queries remain 100% PHI-free.

#### `System.CommandLine` (`3.0.0`), 3-Tier `--data-root` Precedence & OS-Reinstall Survival (ADR-011)

Both `AiMedical.Bot.Host` and `AiMedical.Cli` (`aimed`) parse command-line arguments using `System.CommandLine` (`3.0.0`) and resolve `{DataRoot}` (`AiMedOptions.DataRoot`) through the exact same deterministic **3-tier precedence order**:

1. **Tier 1 — Explicit CLI Option (`--data-root <path>`):** Highest precedence. Supported globally on every `aimed` subcommand and on `AiMedical.Bot.Host` (`AiMedical.Bot.Host --data-root <path>`, alongside `-h|--help` and `--version`, which exit `0` cleanly without starting background polling or touching SQLCipher).
2. **Tier 2 — Environment Variable (`AIMED__DATAROOT`):** Applied when `--data-root` is omitted. On Linux production hosts, `/etc/aimed/aimed.env` is automatically loaded by both `aimed-bot.service` (`EnvironmentFile=/etc/aimed/aimed.env`) and `/usr/local/bin/aimed` (`deploy/linux/aimed-launcher.sh`).
3. **Tier 3 — Platform Default:** Applied when neither `--data-root` nor `AIMED__DATAROOT` is set:
   - **Linux:** `/var/lib/aimed`
   - **Windows:** `%ProgramData%\AiMedical` (`Environment.SpecialFolder.CommonApplicationData`)
   - **Local Development (`DOTNET_ENVIRONMENT=Development`):** `./data` (gitignored; startup fails closed if `{DataRoot}` resolves inside a git-tracked path).

**OS-Reinstall Survival Workflow:**
- Keeping `{DataRoot}` on a dedicated persistent mount outside `/` and `/opt/aimed` (for example, `--data-root /mnt/data/aimed` or `/srv/aimed`) decouples `control.db`, `keys/`, and `users/{user_id}/medical.db` + `blobs/*.enc` from both the OS root partition and `/opt/aimed/releases/*`.
- After a clean Linux OS reinstall with `/mnt/data/aimed` re-mounted, running `sudo ./install-or-update.sh --data-root /mnt/data/aimed` recreates the `aimed-svc` system user, re-applies `aimed-svc:aimed-svc` ownership (`0700` directories / `0600` database & blob files, `0500` `runtime/empty-jail`) to reconcile any fresh-OS numeric UID/GID change, persists `AIMED__DATAROOT=/mnt/data/aimed` into `/etc/aimed/aimed.env` (`0600`) and `/etc/systemd/system/aimed-bot.service.d/data-root.conf` (`ReadWritePaths=/mnt/data/aimed`), and brings the bot back online with **all Telegram allowlist bindings, Private-Chat Forum Topic routes, and encrypted patient vaults intact** (zero user re-onboarding required).

### 1.2 Filesystem Layout, Identifiers & SQLCipher Vault Isolation

```text
{DataRoot}/                          # e.g., /var/lib/aimed or /mnt/data/aimed (Linux) / %ProgramData%\AiMedical (Windows)
├── control.db                       # SQLCipher control plane: accounts, BLOB(32) invite hashes,
│                                    # telegram_bindings, topic_patient_routes (clinical + personal_trainer),
│                                    # processed_updates, and append-only security_audit_events (zero clinical PHI)
├── keys/                            # Host AEAD root keyring (owner-only ACLs: 0700 / Windows service SID)
├── runtime/
│   └── empty-jail/                  # Read-only empty working directory (0500) for CopilotClientMode.Empty
└── users/
    └── {user_id}/                   # Physical tenant boundary: 36-char lowercase UUIDv7
                                     # (e.g., 01937b6c-8e4f-7a12-90b3-c4d5e6f70819)
        ├── medical.db               # Dedicated per-account SQLCipher vault (patients, clinical_documents,
        │                            # document_intake_staging, lab_observations, anthropometrics_timeseries,
        │                            # medications_and_supplements, training_goals, training_routines,
        │                            # workout_sessions, workout_sets, copilot_sessions)
        └── blobs/                   # AES-256-GCM encrypted source uploads ({blob_id}.enc; quarantine
                                     # vs. verified state tracked in medical.db)
```

- **Canonical Entity Identifiers (ADR-007 & ADR-009):** Every primary entity ID (`user_id`, `patient_id`, `invite_id`, `document_id`, `observation_id`, `blob_id`, `goal_id`, `routine_id`, `workout_session_id`, `workout_set_id`) is a canonical 36-character lowercase **UUIDv7** (`Guid.CreateVersion7().ToString("D")` / `Guid.CreateVersion7(timeProvider.GetUtcNow()).ToString("D")`). Type-prefixed custom string identifiers are never used.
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
  doctor              Validate environment, SQLCipher DB integrity, vault ACLs, Copilot SDK, inference backend, and Bot API

Global Options:
  --data-root <path>        Override AIMED__DATAROOT for this invocation
  --bot-username <username> Override TELEGRAM__BOTUSERNAME (without '@')
  --json                    Emit single-line structured JSON to stdout instead of human tables
  -h, --help                Show command help
  --version                 Print CLI version and build commit metadata
```

Shared provisioning services live in `AiMedical.Storage` behind `AiMedical.Domain` interfaces without `System.Console`, `System.CommandLine`, or `System.Diagnostics.Process` references; **only** `AiMedical.Cli` (`aimed`) and `AiMedical.Bot.Host` reference `System.CommandLine` (`3.0.0`), and **only** `AiMedical.Cli` writes to `stdout`/`stderr`. `System.CommandLine` parse errors map deterministically to exit code `2` (`InvalidUsage`). Errors are written to `stderr` (or structured `{"ok":false,"error":{...}}` to `stdout` when `--json` is passed).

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
- `'active'` — Bound `1:1` to `(telegram_user_id, telegram_chat_id)` in a private chat **and** primary `self` patient row (`date_of_birth` and `sex_at_birth` `NOT NULL`) committed in `medical.db.patients` with General clinical topic route `(telegram_chat_id, message_thread_id = 0, topic_purpose = 'clinical') -> patient_id` active in `control.db.topic_patient_routes`.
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
6. **`runtime.emptyjail`**: Verifies `{DataRoot}/runtime/empty-jail` directory existence, read-only ACLs, and `CopilotClientMode.Empty` host configuration invariants (without introducing any `AiMedical.Harness` or `Microsoft.Copilot.SDK` assembly reference into `AiMedical.Cli`).
7. **`inference.backend`**: Validates `LlmInferenceOptions` (`AIMED__INFERENCE__*`) structural invariants (`Mode` `snake_case` enum `copilot | openai_compatible | azure_foundry`, `BaseUrl` remote `https://` enforcement vs `AllowLoopbackHttp` loopback gate, `WireApi` `responses | completions`, `Auth` `entra_id | api_key | none`, and distinct `Model` vs `VerifierModel`), and when `--offline` is **not** set, verifies outbound inference authentication & endpoint connectivity without sending any PHI:
   - `mode = copilot`: Verifies Copilot subscription configuration readiness.
   - `mode = openai_compatible`: Verifies `BaseUrl` (`https://` for remote endpoints or verified loopback `http://` when `AllowLoopbackHttp == true`) + `ApiKey` (`Auth == api_key`) or loopback connectivity (`Auth == none`) via a zero-PHI `/models` or readiness probe for `Model` and `VerifierModel`.
   - `mode = azure_foundry`: Uses `Azure.Identity` `DefaultAzureCredential` directly in `AiMedical.Cli` (explicitly permitted per ADR-010) when `Auth == entra_id` to acquire a non-cached test bearer token on scope `https://ai.azure.com/.default` (honoring `AZURE_TOKEN_CREDENTIALS`), or validates non-empty redacted `ApiKey` when `Auth == api_key`; then verifies HTTPS reachability against the resolved `Type = "openai"` route (`/openai/v1/` or Foundry `/models`) or `Type = "azure"` route (native Azure resource root `https://<resource>.openai.azure.com` or Foundry project `/api/projects/<project>`). *(Network/token probe skipped with `WARN` when `--offline` is set.)*
8. **`telegram.botapi`** *(skipped with `WARN` when `--offline` is set)*: Calls `getMe` and `getWebhookInfo` via outbound HTTPS:
   - Confirms token validity (`200 OK`) and `User.Username` case-insensitively equals `TELEGRAM__BOTUSERNAME`.
   - Confirms **`User.HasTopicsEnabled == true`** (Telegram Bot API 9.4 Private-Chat Forum Topics enabled in `@BotFather`, required by ADR-003, ADR-009 & ADR-010).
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
  [PASS] runtime.emptyjail   /srv/aimed/runtime/empty-jail verified (CopilotClientMode.Empty)
  [PASS] inference.backend   mode=azure_foundry type=openai auth=entra_id wire=responses (token+endpoint verified)
  [PASS] telegram.botapi     @aimed_assistant_bot reachable, webhook=none, has_topics_enabled=true

Result: HEALTHY (8/8 checks passed)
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
   - If that non-private message text matches `^/start(?:@[A-Za-z0-9_]+)?\s+([A-Za-z0-9_-]{43})$`, the host computes `byte[32] candidateHash = SHA256.HashData(Encoding.ASCII.GetBytes(token))`, scans unconsumed invites (`invite_state = 'pending'`) in `control.db.onboarding_invites` via `CryptographicOperations.FixedTimeEquals` inside `BEGIN IMMEDIATE`, atomically marks any matching invite as **`invite_state = 'revoked_leaked_in_group'`** (`revocation_reason = 'revoked_leaked_in_group'`, `revoked_at_utc = now`), and inserts an append-only `'invite_revoked_leaked_in_group'` row into `control.db.security_audit_events`. The leaked link is permanently dead; an operator must issue a new secret via `aimed invite regenerate --user-id <uuid>`.
2. **Private-Chat Redemption:**
   - User taps `https://t.me/<bot_username>?start=<token>` on their mobile device; Telegram opens a `ChatType.Private` chat (`chat.Id == from.Id`, `!from.IsBot`, `SenderChat == null`) and sends `/start <token>`.
   - `AiMedical.Bot.Host` matches `^/start\s+([A-Za-z0-9_-]{43})$`, computes the 32-byte `SHA256` digest, and opens a `BEGIN IMMEDIATE` transaction on `control.db`:
     - Compares `candidateHash` against every active unconsumed row (`invite_state = 'pending' AND expires_at_utc > now`) without early-exit using `CryptographicOperations.FixedTimeEquals(candidateHash, row.TokenSha256)`.
     - Verifies neither `from.Id` nor `chat.Id` is bound to a different account, and that `accounts.status == 'pending_onboarding'`.
     - Marks the invite redeemed (`invite_state = 'redeemed'`, `redeemed_at_utc = now`, `redeemed_by_telegram_user_id = from.Id`, `redeemed_telegram_chat_id = chat.Id`), inserts `(telegram_user_id, telegram_chat_id, user_id)` into `control.db.telegram_bindings`, increments `allowlist_revision`, and records `'invite_redeemed'` in `control.db.security_audit_events`.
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
| 6 | **Confirmation & Activation** | Summary card + `[✅ Confirm Profile]` / `[✏️ Edit Field]` | Generates 36-char lowercase UUIDv7 `patient_id` (`Guid.CreateVersion7().ToString("D")`), inserts the primary `self` row into `medical.db.patients` (`relationship = 'self'`, `date_of_birth` `NOT NULL`, `sex_at_birth` `NOT NULL`) + initial `anthropometrics_timeseries` row, inserts the General clinical topic route `(telegram_chat_id, message_thread_id = 0, topic_purpose = 'clinical') -> patient_id` into `control.db.topic_patient_routes` (primary `self` clinical chat always uses `message_thread_id = 0`), and flips `control.db.accounts.status` from `'pending_onboarding'` to `'active'`. Pins the `/whoami` patient header card and displays the **Telegram Auto-Delete & Mobile Privacy Checklist** (`24h`–`7d` chat auto-delete timer, lock-screen preview off, save-to-gallery off). |

---

## 5. Dependants, Private-Chat Forum Topics (Bot API 9.4) & Command Contracts

### 5.1 Topic-to-Patient & Topic-Purpose Isolation Invariants (ADR-003, ADR-007, ADR-009 & ADR-010)

Telegram Bot API 9.4 supports native Forum Topics inside `private` chats when `has_topics_enabled` is enabled for the bot. `AiMedical.Bot.Host` enforces deterministic patient and purpose routing solely through `control.db`:

- **Canonical Routing Table (`control.db.topic_patient_routes`):**
  - Topic routing lives **exclusively** in `control.db.topic_patient_routes` (`UNIQUE (telegram_chat_id, message_thread_id)`, `UNIQUE (user_id, patient_id, topic_purpose)`, and `CHECK (topic_purpose = 'clinical' OR message_thread_id > 0)` with `topic_purpose TEXT NOT NULL DEFAULT 'clinical' CHECK (topic_purpose IN ('clinical', 'personal_trainer'))`; `medical.db` contains **no** topic routing table).
  - **Primary `self` Clinical Chat (`message_thread_id = 0`):** Always uses the General thread `message_thread_id = 0` bound to `(patient_id = self, topic_purpose = 'clinical')`.
  - **Household Dependants (`message_thread_id > 0`, `topic_purpose = 'clinical'`):** Every household dependant (`relationship IN ('child', 'dependant')`) **must** occupy a dedicated Private-Chat `'clinical'` Forum Topic (`message_thread_id > 0`, `topic_purpose = 'clinical'`) created by the bot via `createForumTopic`.
  - **Personal Trainer Forum Topics (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'` — Always Dedicated, Including `self`):** Invoking `/trainer start` **always** creates (or focuses) a dedicated Bot API 9.4 Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`, titled `🏋️ Personal Trainer — <PatientName>`)—**even for `self`** (`message_thread_id = 0` is reserved strictly for `self` `'clinical'` chat and is never shared with trainer turns; Section 8).
- **Unbound Topic Guard (Fail-Closed):** If a user manually creates a Topic in the Telegram client UI whose `(telegram_chat_id, message_thread_id)` has no `'active'` row in `control.db.topic_patient_routes`, the bot **blocks clinical/trainer execution and file ingestion** (never falling back to `self`), records `unmapped_topic_blocked` in `control.db.security_audit_events`, and renders an inline selector: `[🔗 Bind to Existing Patient]` / `[➕ Register New Dependant Here]`.
- **Per-Topic Context Header:** Every Topic maintains a **pinned context banner**, and every clinical, trainer, or wizard card prepends a single-line active patient header in the user's language, e.g.:
  - `👤 Alex (Self · 38y · Male)`
  - `🧒 Maya (Child · 6y 4m · Female · Pediatric Mode · Wt: 21.4 kg [2026-11-12])`
  - `🏋️ Alex (Self · Personal Trainer · Read-Only Medical Safety Active)`
- **Harness, Session-Purpose & Pediatric Isolation (`IPatientClinicalScope` / `ITrainerPatientScope`):**
  - `AiMedical.Bot.Host` resolves `(telegram_chat_id, message_thread_id)` from `control.db.topic_patient_routes` into `(PatientId, TopicPurpose)`:
    - `topic_purpose == 'clinical'` -> constructs sealed `PatientExecutionScope` (`IPatientClinicalScope` in `AiMedical.Domain`).
    - `topic_purpose == 'personal_trainer'` -> constructs sealed read-only medical + training diary scope (`ITrainerPatientScope` in `AiMedical.Domain`, Section 8.1).
  - `CopilotSession` instances are keyed `1:1` by `(UserId, PatientId, SessionPurpose)` with `UNIQUE (patient_id, session_purpose)` enforced in `medical.db.copilot_sessions` (`session_purpose IN ('clinical', 'personal_trainer')`) inside `CopilotClientMode.Empty` — messages in `🧒 Child: Maya` never enter `self`'s session context, and workout diary chat in `🏋️ Personal Trainer — Alex` (`message_thread_id > 0`) never pollutes Alex's `'clinical'` session (`message_thread_id = 0`).
  - `UserId` and `PatientId` are closure-bound inside C# tool handlers via `IPatientClinicalScope` / `ITrainerPatientScope`; LLM tool JSON schemas omit user/patient IDs so the model cannot query cross-patient rows.
  - When `Age < 18` years (derived deterministically from `DateOfBirth` and `TimeProvider` or specimen collection timestamp), `AiMedical.ClinicalEngine` automatically switches to **Pediatric Clinical / Coaching Mode** (pediatric LOINC reference intervals, Bedside Schwartz eGFR, WHO/CDC growth Z-scores, FIB-4 pediatric block, `mg/kg` dosing bounds requiring a fresh weight measurement, and youth `< 18y` training bounds prohibiting `1RM` or `< 6`-rep max testing and requiring prescribed `reps >= 8` [`8..15`] with `RPE <= 8.0` / `RIR >= 2`).

### 5.2 Slash Command Reference

| Command | Allowed Topic Scope | Contract & Side Effects |
|---|---|---|
| `/start <token>` | Private chat (unauthenticated redemption) | Verifies 32-byte `SHA-256` token digest via `CryptographicOperations.FixedTimeEquals` in `control.db`, binds `(telegram_user_id, telegram_chat_id)`, deletes `/start` message, and launches the `self` onboarding wizard (which inserts `medical.db.patients`, binds `self` clinical chat on `message_thread_id = 0`, and activates the account upon completion). |
| `/dependant add` | Any Topic in active allowlisted chat | Runs guided dependant wizard -> calls `createForumTopic` (`message_thread_id > 0`, e.g., `🧒 Child: <Name>`) -> inserts UUIDv7 `patient_id` in `medical.db.patients` and `(telegram_chat_id, message_thread_id, topic_purpose = 'clinical') -> patient_id` in `control.db.topic_patient_routes` -> pins `/whoami` header inside the new Topic. |
| `/patients` | Any Topic in active allowlisted chat | Lists all household patients (`self` + dependants) with relationship, age, `Adult`/`Pediatric` mode, bound `'clinical'` (`message_thread_id = 0` for `self`, `> 0` for dependants) & `'personal_trainer'` (`message_thread_id > 0`) Topic titles, document count, and latest lab date, plus `[➕ Add Dependant]` button. |
| `/whoami` | Current Topic (`message_thread_id`) | Renders full active patient context card for the current Topic: Display Name, Relationship, DOB & exact age, Sex at Birth, Clinical Mode, Topic Purpose (`clinical` / `personal_trainer`), latest Weight/Height + timestamp, Allergies, Document count, Language, and `message_thread_id`. |
| `/trainer start` | Any bound Topic in active allowlisted chat | **Always** creates (via Bot API 9.4 `createForumTopic`, `message_thread_id > 0`) or focuses the patient's dedicated `🏋️ Personal Trainer — <PatientName>` Forum Topic—even for `self`—ensuring `(user_id, patient_id, topic_purpose = 'personal_trainer')` exists in `control.db.topic_patient_routes` (Section 8.2). |
| `/trainer goal` | Patient's `personal_trainer` Topic | Launches the interactive Elicitation wizard to capture/update canonical `goal_type`, `days_per_week`, `session_minutes` (`15..240`), and `available_equipment_json` in `medical.db.training_goals` via `SetTrainingGoalAsync` (Section 8.3). |
| `/trainer routine` | Patient's `personal_trainer` Topic | Generates the next workout session or microcycle (`TrainingRoutineProposalDto`) after mandatorily executing `GetTrainingDiaryAnalysis` and `GetReadOnlyMedicalTrainingProfile` and persisting via `SaveTrainingRoutineAsync` (Section 8.4). |
| `/trainer progress [exercise]` | Patient's `personal_trainer` Topic | Renders an **in-memory** server-side PNG progression chart (`decimal` `e1rm_kg`, session/weekly `tonnage_kg`, `acwr`, and `bodyweight_kg` over time) via `AiMedical.ClinicalEngine` + `AiMedical.Storage` and streams it to the Trainer Topic without writing unencrypted PNGs to disk (Section 8.6). |
| `/export` | Current Topic (`message_thread_id`) | Prompts `[📦 Current Patient (<Name>)]` or `[🏠 Entire Household]`, then streams a portable archive (`manifest.json`, longitudinal labs & training diary CSV/JSON, clinical summary Markdown, and optional decrypted original PDFs) directly into the Topic with SHA-256 digest. |
| `/delete_document` | Current `'clinical'` Topic (`message_thread_id`) | Lists ingested documents belonging **only** to the active Topic's `PatientId` via paginated inline buttons; requires 2-step inline confirmation (`[🗑 Confirm Permanent Delete]` / `[✖️ Cancel]`); purges SQLCipher observations/citations and unlinks `{blob_id}.enc`. |
| `/cancel` | Current Topic (`message_thread_id`) | Cancels any active onboarding, `/dependant add`, `/trainer goal`, document quarantine prompt, or `OnElicitationRequest` wizard in that Topic. |

### 5.3 `/dependant add` Topic Creation Flow

1. User invokes `/dependant add` (or taps `[➕ Add Dependant]` from `/patients`).
2. Wizard collects:
   - **Relationship:** `[🧒 Child]` (`relationship = 'child'`), `[🧑 Spouse / Partner]`, `[🧓 Parent]`, `[👤 Other Dependant]` (`relationship = 'dependant'`)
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

0. **Clinical-Only Topic Gate (`topic_purpose == 'clinical'` Required — ADR-010):**
   - Clinical document and image ingestion is permitted **exclusively** inside `'clinical'` Topics (`message_thread_id = 0` for `self`, or a dependant's dedicated `'clinical'` Forum Topic `message_thread_id > 0`).
   - If a user uploads a PDF or image (`Message.Document` or `Message.Photo`) inside a **`personal_trainer`** Forum Topic (`topic_purpose == 'personal_trainer'`), `AiMedical.Bot.Host` **never downloads, encrypts, stages, ingests, or stores** the attachment on disk or in `medical.db`; it refuses trainer-thread ingestion immediately and replies in the user's detected language (`ADR-005`) directing them to upload clinical documents in `<PatientName>`'s Clinical Topic (`message_thread_id = 0` General clinical chat for `self`, or `<PatientName>`'s Clinical Forum Topic for a dependant), where the Section 7.2 Hard DOB Mismatch Guard applies.
1. **Accepted Attachments (in `'clinical'` Topics):**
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

## 8. Personal Trainer Dedicated Forum Topic & Training Diary UX (ADR-009 & ADR-010)

Each household patient (`self` or dependant) can activate a dedicated longitudinal strength and conditioning space inside the same private Telegram chat, backed by deterministic `decimal`-based C# training math (`TrainingAnalyticsCalculator` in `AiMedical.ClinicalEngine`) and **strictly read-only** clinical safety context (`ITrainerPatientScope` in `AiMedical.Domain`).

### 8.1 Topic Routing, Session Separation & Read-Only Medical Boundary

- **Dedicated Forum Topic Route (`control.db.topic_patient_routes`, Always `message_thread_id > 0`):**
  - While primary `self` clinical chat uses `message_thread_id = 0` (`topic_purpose = 'clinical'`), `/trainer start` **always** provisions a dedicated Bot API 9.4 Forum Topic (`message_thread_id > 0`, `topic_purpose = 'personal_trainer'`, titled `🏋️ Personal Trainer — <PatientName>`)—**even for `self`**—enforced by `CHECK (topic_purpose = 'clinical' OR message_thread_id > 0)`, `UNIQUE (user_id, patient_id, topic_purpose)`, and `UNIQUE (telegram_chat_id, message_thread_id)`.
- **Isolated `CopilotSession` (`UNIQUE (patient_id, session_purpose)`):**
  - Keyed by `(UserId, PatientId, SessionPurpose = 'personal_trainer')` and enforced by `UNIQUE (patient_id, session_purpose)` in `medical.db.copilot_sessions` (`CopilotClientMode.Empty`), preventing workout set-logging chatter from displacing clinical anamnesis context while keeping per-patient isolation airtight.
- **`ITrainerPatientScope` Read/Write Enforcement (`AiMedical.Domain.Training` — ADR-010):**
  - Exposes **only** these seven patient-pinned async methods (`ITrainerPatientScope` never inherits from `IPatientClinicalScope` and exposes **zero** clinical write or blob methods):
    1. `GetActiveTrainingGoalAsync(CancellationToken ct)` — Reads the active `training_goals` row for pre-populating `/trainer goal` and `/trainer start` status cards.
    2. `SetTrainingGoalAsync(SetTrainingGoalRequestDto request, CancellationToken ct)` — Inserts/updates `medical.db.training_goals` (`goal_id` UUIDv7).
    3. `LogWorkoutSessionAsync(LogWorkoutSessionRequestDto request, CancellationToken ct)` — Inserts `medical.db.workout_sessions` (`workout_session_id` UUIDv7) and normalized `workout_sets` (`workout_set_id` UUIDv7).
    4. `UpdateWorkoutSetAsync(UpdateWorkoutSetRequestDto request, CancellationToken ct)` — Mutates an existing `workout_sets` row in place (`WorkoutSetId`, `Reps`, `LoadKg`, `DurationSeconds`, `DistanceMeters`, `Rir`, `Rpe`, `PainFlag`, `PainLocation`, `PainSeverity`, `PainNotes`) when the user taps `[✏️ Edit Set]` or `[⚠️ Flag Pain]`.
    5. `GetTrainingDiaryAnalysisAsync(int lookbackDays, CancellationToken ct)` — Computes deterministic `decimal` longitudinal progression metrics via `TrainingAnalyticsCalculator`.
    6. `GetReadOnlyMedicalTrainingProfileAsync(CancellationToken ct)` — Projects **read-only** clinical safety context (musculoskeletal injuries/orthopedic restrictions, chronic diagnoses, longitudinal weight/BMI/anthropometrics, exercise-relevant lab flags, active medications/supplements including NSAID/fluoroquinolone/hypoglycemia precautions, and deterministic youth `< 18y` bounds via `DateOfBirth` + `TimeProvider`).
    7. `SaveTrainingRoutineAsync(TrainingRoutineProposalDto proposal, string medicalConstraintsSnapshotJson, CancellationToken ct)` — Persists a verified `TrainingRoutineProposalDto` into `medical.db.training_routines` (`routine_id` UUIDv7, archiving any prior `'active'` routine to `'superseded'`).
  - **Youth `< 18y` Resistance-Training Bounds (ADR-010):** Whenever `Age < 18`, `TrainingAnalyticsCalculator` and `OnAgentStop` strictly **prohibit `1RM` or `< 6`-rep max testing** and require prescribed working `reps >= 8` (`8..15` range) and `RPE <= 8.0` (`RIR >= 2`), alongside open epiphyseal/apophyseal load precautions and mandatory adult supervision notes.
  - **Trainer-Topic Document Upload Refusal (ADR-010):** Clinical PDFs and images posted in a `personal_trainer` Topic are **never downloaded, ingested, staged, or stored** from the trainer thread; `AiMedical.Bot.Host` refuses trainer ingestion and replies in the user's language (`ADR-005`) directing them to upload clinical documents in that patient's Clinical Topic (`message_thread_id = 0` for `self`, or `<PatientName>`'s `'clinical'` Forum Topic `message_thread_id > 0`).
  - **Language Mirroring (`ADR-005`):** All trainer cards, inline buttons, coaching cues, and safety caveats mirror the user's per-turn message language while normalizing canonical `snake_case` English exercise slugs internally for longitudinal analytics.

### 8.2 `/trainer start` — Dedicated Forum Topic Provisioning & Focus

1. User sends `/trainer start` inside any bound Topic for `<PatientName>` (e.g., General `message_thread_id = 0` for `self`, or `🧒 Child: Maya` for `Maya`).
2. `AiMedical.Bot.Host` resolves `(user_id, patient_id)` from `control.db.topic_patient_routes` and checks for an existing `'active'` row with `(user_id, patient_id, topic_purpose = 'personal_trainer')`:
   - **Provision New Trainer Topic (when absent — always `message_thread_id > 0`, even for `self`):**
     - Generates lowercase 36-char UUIDv7 `route_id = Guid.CreateVersion7().ToString("D")`.
     - Calls Telegram Bot API 9.4 `CreateForumTopic(chatId, name: $"🏋️ Personal Trainer — {patient.DisplayName}")` (returning `topic.MessageThreadId > 0`; General `message_thread_id = 0` remains exclusively `self` `'clinical'`).
     - Atomically inserts/updates `topic_patient_routes(route_id, user_id, telegram_chat_id, topic.MessageThreadId, patient_id, topic_purpose = 'personal_trainer', route_status = 'active')` + `topic_route_bound` row into `control.db.security_audit_events`.
     - Sends and pins the Trainer Safety & Context Header inside `topic.MessageThreadId` (`🏋️ <PatientName> · Personal Trainer · Read-Only Medical Safety Active`, plus `🧒 Pediatric Coaching Mode (No 1RM / <6-Rep Max · Reps 8–15 · RPE ≤ 8.0)` if `Age < 18`) with a quick-action button `[🎯 Set Training Goal (/trainer goal)]`, and posts a pointer reply in the originating Topic.
   - **Focus Existing Trainer Topic (idempotent):**
     - Queries `ITrainerPatientScope.GetActiveTrainingGoalAsync` and posts a concise status card inside the existing `🏋️ Personal Trainer — <PatientName>` Topic (`message_thread_id > 0`) summarizing the active `training_goals` profile and most recent `workout_sessions` entry, and (if invoked from the `'clinical'` Topic) replies with a direct thread pointer without creating a duplicate Forum Topic.

### 8.3 `/trainer goal` — Interactive Goal & Equipment Elicitation Wizard

Invoking `/trainer goal` inside the `personal_trainer` Topic (or tapping `[🎯 Set Training Goal]`) pre-loads any current goal via `ITrainerPatientScope.GetActiveTrainingGoalAsync` and runs a structured wizard through `TelegramElicitationBridge` (Stage 3 non-deadlocking fast-path using compact `<= 64`-byte `callback_data`, e.g., `trn:8a31f0c2:1:s:2`):

| Step | Parameter | Native Telegram Control | Validation & Persistence (`medical.db.training_goals` via `SetTrainingGoalAsync`) |
|---:|---|---|---|
| 1 | **Primary Goal Type** | 8 inline buttons: `[💪 Hypertrophy]`, `[📈 Weight Gain & Hypertrophy]`, `[🏋️ Strength]`, `[🔥 Fat Loss]`, `[⚖️ Body Recomposition]`, `[🏃 Endurance]`, `[🧘 Rehab & Mobility]`, `[❤️ General Fitness]` | Maps `1:1` to canonical `training_goals.goal_type` enum (`'hypertrophy' \| 'weight_gain_hypertrophy' \| 'strength' \| 'fat_loss' \| 'body_recomposition' \| 'endurance' \| 'rehab_mobility' \| 'general_fitness'`, ADR-010; youth `< 18y` `'fat_loss'` applies growth-safe body-composition guardrails). |
| 2 | **Days per Week** | Inline buttons: `[2d]` `[3d]` `[4d]` `[5d]` `[6d]` (`[1d]` / `[7d]` available) | Integer `days_per_week` (`BETWEEN 1 AND 7`). |
| 3 | **Session Duration** | Inline buttons: `[30 min]` `[45 min]` `[60 min]` `[90 min]` `[120 min]` `[✍️ Custom 15–240 min]` | Integer `session_minutes` (`BETWEEN 15 AND 240`, ADR-010). |
| 4 | **Available Equipment** | Multi-select checklist: `[☑️ Barbell & Rack]`, `[☑️ Dumbbells]`, `[⬜ Machines / Cables]`, `[⬜ Kettlebells / Bands]`, `[⬜ Bodyweight / Pull-up Bar]`, `[⬜ Cardio Erg]` + `[✔️ Confirm]` | Normalized canonical equipment array JSON (`available_equipment_json`). |
| 5 | **Target Summary & Notes** | `ForceReplyMarkup` (`target_summary`, optional `target_weight_kg`) + `[⏭ Use Default Summary]` | Non-empty `target_summary` (`<= 500` chars); commits UUIDv7 `goal_id` in `training_goals` via `ITrainerPatientScope.SetTrainingGoalAsync` and renders `[📋 Generate Next Routine (/trainer routine)]`. |

### 8.4 `/trainer routine` — Diary-Grounded & Medically Constrained Prescription

When the user invokes `/trainer routine` in the Trainer Topic:

1. **Mandatory Two-Tool Safety Gate (`ADR-009` & `ADR-010`):** Before emitting a structured `TrainingRoutineProposalDto`, the Personal Trainer specialist in `AiMedical.Harness` **must** call:
   - `GetTrainingDiaryAnalysis` (`ITrainerPatientScope.GetTrainingDiaryAnalysisAsync`, backed by deterministic `decimal`-based `TrainingAnalyticsCalculator` in `AiMedical.ClinicalEngine`: per-lift `decimal` `e1rm_kg` trends, `tonnage_kg`, progressive overload readiness, weekly acute:chronic `acwr` volume-spike ratios, stall/deload indicators, and unresolved pain flags).
   - `GetReadOnlyMedicalTrainingProfile` (`ITrainerPatientScope.GetReadOnlyMedicalTrainingProfileAsync`: musculoskeletal/orthopedic restrictions, chronic conditions, cardiovascular/medication precautions, recent anthropometrics/labs, and youth `< 18y` bounds).
   - **Canonical `TrainingRoutineProposalDto` Contract (`AiMedical.Domain.Training` — ADR-010):** Carries `Guid RoutineId`, `Guid GoalId`, `string Title`, `DateTimeOffset BasedOnDiaryThroughUtc`, `int AnalyzedSessionCount`, `bool ExertionalRedFlagStopTriggered`, `string? ExertionalRedFlagEscalationMessage`, `IReadOnlyList<string> AppliedMedicalConstraintNotes`, `IReadOnlyList<PrescribedWorkoutDayDto> WorkoutDays` (`PrescribedExerciseDto` items with `decimal? TargetLoadKg`, `decimal? TargetRpe`, `int? TargetRir`, `int RestSeconds`, and `string? CoachingAndSafetyCueLocalized`), `IReadOnlyList<string> CalculationProvenanceIds`, `IReadOnlyList<EvidenceCitationDto> EvidenceCitations`, and `string UserLanguageTag`.
   - The `OnAgentStop` verifier mechanically blocks any routine proposal that skipped either tool, contradicted `decimal` diary metrics, loaded an injured structure without modification, or violated youth `< 18y` bounds (`1RM` or `< 6`-rep max testing forbidden; prescribed `reps >= 8` [`8..15` range] and `RPE <= 8.0` [`RIR >= 2`] required).
2. **Exertional Red-Flag Escalation vs Routine Card Persistence:**
   - If `ExertionalRedFlagStopTriggered == true` (e.g., exertional chest pain, syncope, acute dyspnea, or acute radicular/structural trauma reported in turn), `AiMedical.Bot.Host` suppresses workout prescription and renders `ExertionalRedFlagEscalationMessage` immediately with stop-exercise and local emergency evaluation instructions (`112` / `155` / `911`).
   - Otherwise, renders the localized session or microcycle card displaying `AppliedMedicalConstraintNotes` safety/adaptation badges, `BasedOnDiaryThroughUtc` (`AnalyzedSessionCount` sessions reviewed), ordered exercises, target sets × rep ranges, `decimal` target load (`kg`) or `RPE`/`RIR`, rest timers, and inline buttons `[✅ Adopt Routine]` / `[🔄 Swap Exercise or Duration]`, persisting a UUIDv7 `routine_id` row in `medical.db.training_routines` (`goal_id`, `based_on_diary_through_utc`, `analyzed_session_count`, `medical_constraints_snapshot_json`, `prescribed_plan_json`) via `ITrainerPatientScope.SaveTrainingRoutineAsync`.

### 8.5 Free-Text Workout Diary Logging in the Trainer Topic

Any non-command free-text workout report sent inside `🏋️ Personal Trainer — <PatientName>` (e.g., *"did 3 sets of 10 reps of romanian dead lift 80kg"*, *"squat 100kg x 5, 5, 5 @ RPE 8, bodyweight 78.4kg"*, or localized Russian/Czech equivalents) flows through the structured diary intake pipeline:

1. **Structured Extraction + Deterministic `decimal` C# Math (ADR-010):**
   - Parses performed exercise(s) mapped to canonical `snake_case` `exercise_code` slugs and canonical `workout_sets.movement_pattern` values:
     `'hinge' | 'squat' | 'horizontal_push' | 'horizontal_pull' | 'vertical_push' | 'vertical_pull' | 'lunge_single_leg' | 'carry' | 'core' | 'isolation' | 'cardio' | 'mobility'`
     *(always `'hinge'`, **never** `'hip_hinge'` — e.g., `"romanian dead lift"` normalizes to `exercise_code = 'romanian_deadlift'`, `movement_pattern = 'hinge'`).*
   - Captures set count, `reps` per set, `decimal? load_kg` (converting `lb` -> `kg` deterministically in `decimal` C# math when needed), optional `decimal? rpe` (`1.0m..10.0m`) / `int? rir` (`0..10`), optional `decimal? bodyweight_kg`, and structured `workout_sets` pain columns (`pain_flag` `0 | 1`, `pain_location TEXT NULL`, `pain_severity INTEGER NULL` `1..10`, `pain_notes TEXT NULL`).
   - `TrainingAnalyticsCalculator` (`AiMedical.ClinicalEngine`) deterministically computes all externally facing metrics as **`decimal` (never `double`)**:
     - **Exercise & Session Tonnage (`decimal tonnage_kg`):** $\sum (\text{reps}_i \times \text{load\_kg}_i)$ (e.g., $3 \times 10 \times 80.0\text{m}\,\text{kg} = 2{,}400.0\text{m}\,\text{kg}$).
     - **Estimated 1RM (`decimal? e1rm_kg`), `decimal? acwr` & Overload Delta:** Deterministic `1..12` rep-capped Epley/Brzycki `e1rm_kg`, rolling `acwr`, and exact `decimal` delta (`+kg` / `%`) against the patient's prior logged exposures for that canonical exercise.
   - Commits UUIDv7 `workout_session_id` (`workout_sessions`) and `workout_set_id` (`workout_sets`) rows in `medical.db` via `ITrainerPatientScope.LogWorkoutSessionAsync`.
2. **Structured Confirmation Card & `UpdateWorkoutSetAsync` Inline Controls (`<= 64`-Byte Callbacks):**
   - Replies in the user's language with a concise confirmation card:
     ```text
     🏋️ Alex · Workout Logged (2026-11-30)
     • Romanian Deadlift (hinge): 3 × 10 @ 80.0 kg
     • Session Tonnage: 2,400.0 kg  |  Est. 1RM (e1RM): 106.7 kg (+2.7 kg vs last session)
     ```
   - Attaches inline action buttons (`wlog:<state8>:edit`, `wlog:<state8>:pain`):
     - **`[✏️ Edit Set]` (`ITrainerPatientScope.UpdateWorkoutSetAsync` / `UpdateWorkoutSetRequestDto`)** — Opens an inline correction step (`Reps`, `decimal LoadKg`, `DurationSeconds`, `DistanceMeters`, `Rir`, or `decimal Rpe`), persists the updated set row in `medical.db.workout_sets` via `UpdateWorkoutSetAsync(UpdateWorkoutSetRequestDto request, CancellationToken ct)`, recomputes deterministic `decimal` `tonnage_kg` & `e1rm_kg` in `AiMedical.ClinicalEngine`, and edits the confirmation card in place.
     - **`[⚠️ Flag Pain]` (`ITrainerPatientScope.UpdateWorkoutSetAsync` / `UpdateWorkoutSetRequestDto`)** — Prompts via `TelegramElicitationBridge` for `PainLocation` (anatomical site), `PainSeverity` (`1..10`), and `PainNotes` (movement trigger / symptom character), persists `PainFlag = true` (`pain_flag = 1`), `PainLocation`, `PainSeverity`, and `PainNotes` on the target `workout_sets` row(s) via `UpdateWorkoutSetAsync(UpdateWorkoutSetRequestDto request, CancellationToken ct)` so `TrainingAnalyticsCalculator` automatically regresses/substitutes that movement pattern on the next `/trainer routine`, and immediately displays an urgent exertional red-flag stop/evaluation banner if acute red-flag symptoms (e.g., audible pop/tear, radicular numbness/weakness, chest pain, syncope) are indicated.

### 8.6 `/trainer progress [exercise]` — In-Memory Server-Side PNG Progression Charting

1. **Command Resolution:**
   - `/trainer progress <exercise>` (e.g., `/trainer progress romanian deadlift`) fuzzy-matches `<exercise>` (across English and localized aliases) to the patient's logged canonical `exercise_code` slug in `medical.db.workout_sets`.
   - `/trainer progress` (without arguments) renders a multi-panel summary (`decimal` weekly `tonnage_kg` + `acwr` + `bodyweight_kg` + top compound lift `e1rm_kg` trajectories) alongside quick-pick inline buttons (`tprg:<state8>:<idx>`) for individual logged exercises.
2. **Strict In-Memory Rendering & Streaming (`ADR-007`, `ADR-009` & `ADR-010`):**
   - `AiMedical.Bot.Host` coordinates `AiMedical.Storage` + `TrainingAnalyticsCalculator` (`AiMedical.ClinicalEngine`) to render a high-DPI (`2x`, `1200×720 px`, Latin + Cyrillic glyph support) PNG chart **exclusively into an in-memory `MemoryStream`**.
   - Unencrypted `.png` files are **never** written to `{DataRoot}` or OS temporary directories, and external charting APIs are never called.
   - Plots proportional calendar dates on the X-axis (`TimeProvider` UTC), primary `decimal` `e1rm_kg` curve (suppressed when `Age < 18` or `reps > 12` in favor of submaximal work/tonnage progression), per-session/weekly `tonnage_kg` bars, optional `bodyweight_kg` trend overlay, and `⚠️` markers on `pain_flag = 1` sessions, then streams the `MemoryStream` directly into the patient's `🏋️ Personal Trainer — <PatientName>` Topic via `SendPhoto` (`message_thread_id`, `ProtectContent = true`) with a localized progression summary caption.

---

## 9. Structured Observability & PHI Redaction Guarantees

- **Permitted Structured Log Fields:** `TimestampUtc`, `LogLevel`, `EventId`, `UserId` (36-char lowercase UUIDv7), `PatientId` (36-char lowercase UUIDv7), `TopicPurpose` (`clinical` | `personal_trainer`), `InferenceMode` (`copilot` | `openai_compatible` | `azure_foundry`), `UpdateId`, `MessageThreadId`, `CommandOrFlow`, `LoincCodesCount`, `DurationMs`, `RetryAttempt`, `ExceptionType`.
- **Strictly Redacted / Forbidden in Logs:** `TELEGRAM__BOTTOKEN`, `AIMED__INFERENCE__APIKEY`, Entra ID bearer tokens, raw `/start <token>`, `TelegramUserId`/`Username` in info logs, message bodies, workout diary notes/loads/pain descriptions, callback labels, patient names, DOBs, national IDs, PDF filenames, OCR text, lab numeric values, and file paths containing user display names.
- **Immutable Security Audit Trail (`control.db.security_audit_events`):** Security-sensitive lifecycle events (`account_provisioned`, `account_status_changed`, `onboarding_completed`, `invite_issued`, `invite_redeemed`, `invite_revoked`, `invite_revoked_leaked_in_group`, `invite_rejected`, `unauthorized_update_dropped`, `unmapped_topic_blocked`, `topic_route_bound`, `topic_route_archived`, `pdf_identity_verified`, `pdf_identity_quarantined`, `pdf_identity_rerouted`, `pdf_identity_confirmed_alias`, `pdf_identity_discarded`, `vault_integrity_error`) are recorded append-only with `TimeProvider` UTC timestamps and zero PHI.

---

## 10. Production Linux Layout, Service Isolation & Atomic Release Lifecycle (ADR-011)

### 10.1 Canonical Linux Production Filesystem & Ownership Layout

```text
/opt/aimed/                                    # root:root (0755) — immutable code/release plane (zero PHI/state)
├── current -> /opt/aimed/releases/v0.2.0      # Atomic symlink flipped via `ln -sfn` during install/update/rollback
└── releases/
    ├── v0.2.0/                                # Active release (retains latest 3 releases: active + 2 previous)
    │   ├── VERSION                            # Release tag metadata
    │   ├── .env.example                       # Non-secret template copied to /etc/aimed/aimed.env on first install
    │   ├── bin/                               # Self-contained PublishSingleFile=false bundle:
    │   │   ├── AiMedical.Bot.Host             # Worker host executable (0755)
    │   │   ├── aimed                          # Admin provisioning CLI executable (0755)
    │   │   └── ...                            # Intact copilot-runtime, runtime.node, and libe_sqlcipher.so sidecars
    │   └── deploy/linux/
    │       ├── install-or-update.sh           # Turnkey installer, updater & rollback utility (0755)
    │       ├── aimed-launcher.sh              # Installed to /usr/local/bin/aimed (0755)
    │       └── aimed-bot.service              # Hardened systemd unit installed to /etc/systemd/system/ (0644)
    ├── v0.1.9/                                # Retained prior release #1 (instant symlink rollback)
    └── v0.1.8/                                # Retained prior release #2 (instant symlink rollback)

/usr/local/bin/aimed                           # root:root (0755) — wrapper delegating to aimed-svc + /etc/aimed/aimed.env
/etc/aimed/                                    # aimed-svc:aimed-svc (0700)
└── aimed.env                                  # aimed-svc:aimed-svc (0600) — TELEGRAM__*, AIMED__DATAROOT, AIMED__INFERENCE__*
/etc/systemd/system/
├── aimed-bot.service                          # root:root (0644) — hardened systemd service unit
└── aimed-bot.service.d/
    └── data-root.conf                         # root:root (0644) — ReadWritePaths=<DataRoot> & HOME=<DataRoot>

/var/lib/aimed/ (or custom mount, e.g., /mnt/data/aimed)
                                               # aimed-svc:aimed-svc (0700 dirs / 0600 DB & .enc files / 0500 empty-jail)
```

### 10.2 Dedicated `aimed-svc` System User, `/usr/local/bin/aimed` Launcher & Live SQLite WAL Sharing

- **Single-Account Vault Ownership (`aimed-svc`):** `deploy/linux/install-or-update.sh` creates a dedicated non-login Linux system account (`aimed-svc:aimed-svc`, shell `/usr/sbin/nologin`, `UMask=0077`) that exclusively owns `/etc/aimed` (`0700`), `/etc/aimed/aimed.env` (`0600`), and `{DataRoot}` (`0700` directories / `0600` SQLCipher & `.enc` files). Neither `AiMedical.Bot.Host` nor `aimed` ever runs as `root`.
- **Single-Word Terminal Ergonomics (`deploy/linux/aimed-launcher.sh` -> `/usr/local/bin/aimed`):**
  - When a `sudo`-capable administrator runs `aimed user create --display-name "Alex"` or `aimed doctor` from an interactive shell (`$(id -un) != "aimed-svc"`), `/usr/local/bin/aimed` re-enters itself as `aimed-svc` (`exec sudo -H -u aimed-svc -- "$SELF_SCRIPT" "$@"`), sources `/etc/aimed/aimed.env` (populating `AIMED__DATAROOT`, `TELEGRAM__BOTUSERNAME`, `COPILOT_TELEMETRY_DISABLED=true`, and `AIMED__INFERENCE__*`), and `exec`s `/opt/aimed/current/bin/aimed "$@"`.
  - Operators never need to pass `--data-root`, `--bot-username`, or manual `sudo -u aimed-svc env ...` prefixes during routine operations, and owner-only `0700`/`0600` vault ACLs are never weakened by root-owned files.
- **Concurrent Daemon + CLI SQLite WAL Coordination:** Because both `aimed-bot.service` (`AiMedical.Bot.Host`) and `/usr/local/bin/aimed` run under the identical UID/GID (`aimed-svc:aimed-svc`) with `UMask=0077`, SQLCipher WAL sidecar files (`control.db-wal`, `control.db-shm`) maintain matching `0600` `aimed-svc` ownership at all times. `PRAGMA journal_mode = WAL;`, `PRAGMA busy_timeout = 5000;`, and `BEGIN IMMEDIATE` transactions safely serialize live `aimed user create` / `invite regenerate` / `user revoke` writes alongside active `AiMedical.Bot.Host` long-polling without stopping the daemon, while `allowlist_revision` increments invalidate in-memory caches before the next update is processed.

### 10.3 Hardened `systemd` Unit (`deploy/linux/aimed-bot.service`)

`aimed-bot.service` runs `/opt/aimed/current/bin/AiMedical.Bot.Host --data-root ${AIMED__DATAROOT}` under `User=aimed-svc`, `Group=aimed-svc`, `UMask=0077`, `EnvironmentFile=/etc/aimed/aimed.env`, `Restart=always`, and `RestartSec=5` with strict kernel/filesystem sandboxing (`NoNewPrivileges=true`, `PrivateTmp=true`, `PrivateDevices=true`, `ProtectSystem=strict`, `ProtectHome=true`, `ProtectKernelTunables=true`, `ProtectKernelModules=true`, `ProtectKernelLogs=true`, `ProtectControlGroups=true`, `RestrictSUIDSGID=true`, `LockPersonality=true`, empty `CapabilityBoundingSet=`, and `ReadWritePaths` scoped strictly to `{DataRoot}` via `aimed-bot.service.d/data-root.conf` while keeping JIT execution compatible with `.NET 10` CoreCLR and `Microsoft.Copilot.SDK` `runtime.node`).

### 10.4 GitHub Actions Release Pipeline (`.github/workflows/release.yml`), Atomic Upgrades & Symlink Rollback

- **Release Pipeline (`release.yml`):** Triggered on `v*.*.*` tag pushes and `workflow_dispatch` (with optional `version` dry-run input):
  1. **`verify`:** Executes `squad health`, `./eng/scripts/verify-repo-guards.ps1`, `bash -n` on `deploy/linux/*.sh`, `dotnet restore AiMedical.slnx`, `dotnet format AiMedical.slnx --verify-no-changes --no-restore`, `dotnet build AiMedical.slnx -c Release -warnaserror`, and `dotnet test --solution AiMedical.slnx -c Release --no-build`.
  2. **`package` (`linux-x64`, `linux-arm64`):** Publishes self-contained `AiMedical.Bot.Host` and `AiMedical.Cli` (`--self-contained true -p:PublishSingleFile=false -p:DebugType=embedded`) into a unified `bin/` bundle keeping `copilot-runtime`, `runtime.node`, and `libe_sqlcipher.so` native sidecars intact alongside `deploy/linux/*` and `.env.example`, runs `./bin/aimed --version` smoke validation on `linux-x64`, and emits `aimed-${VERSION}-${RID}.tar.gz` + `SHA256SUMS-${RID}.txt`.
  3. **`release` (`refs/tags/v*`):** Merges and verifies `SHA256SUMS.txt`, generates SLSA build provenance attestations (`actions/attest-build-provenance@v2`), and publishes `*.tar.gz`, `SHA256SUMS.txt`, and `install-or-update.sh` to GitHub Releases (`softprops/action-gh-release@v2`).
- **Zero-Data-Loss Atomic Upgrade & Instant Rollback (`deploy/linux/install-or-update.sh`):**
  - Verifies `SHA256SUMS.txt` before extraction, unpacks into `/opt/aimed/releases/<version>/`, refreshes `/usr/local/bin/aimed` and `aimed-bot.service`, atomically repoints `ln -sfn /opt/aimed/releases/<version> /opt/aimed/current`, restarts `aimed-bot.service` when `/etc/aimed/aimed.env` is configured (applying forward-only idempotent SQLCipher schema migrations without modifying `{DataRoot}` files outside normal migration transactions), and prunes superseded release directories while **retaining the latest 3 releases** (`1` active + `2` previous).
  - Operators can roll back in seconds via `sudo /opt/aimed/current/deploy/linux/install-or-update.sh --rollback <vX.Y.Z>` (or `sudo ln -sfn /opt/aimed/releases/<vX.Y.Z> /opt/aimed/current && sudo systemctl restart aimed-bot.service`) across schema-compatible releases.

