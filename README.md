# ai-medical

Private Telegram medical and personal-trainer bot that runs on your own machine or Linux server using outbound HTTPS long-polling with zero public inbound ports.

- **Private Telegram medical & personal-trainer bot:** Analyzes lab PDFs/images, tracks clinical history, and coaches strength workouts via `/trainer` in your language.
- **Per-user encrypted SQLite vaults:** Stores each account's records and documents in an isolated SQLCipher database and encrypted blob vault under `--data-root`.
- **Dedicated specialist Forum Topics & Managed Bots:** Organizes conversations via Telegram Private-Chat Forum Topics (**General Physician**, **Personal Trainer**, **Nutritionist**, **Diabetologist**, plus household dependants via `/dependant add`) with 1-tap topic links (`/topics`) and optional standalone Managed Specialist Bots (`/agents`) where local personas collaborate in-process (`/consult` or automatic consultation).
- **Native Telegram AI Agent UX:** Streams live "Thinking..." and stage progress drafts (`sendMessageDraft` / `sendRichMessageDraft`) with native Stop cancellation, renders structured Rich Messages (tables & collapsible `<details>` notices), and registers localized `/` menu commands (`setMyCommands`).
- **Grounded clinical & workout-diary guidance:** Combines deterministic clinical/training math and medical reference citations with logged workout sets, routines, and progress charts.

## Setup

### Prerequisites

- **.NET 10 SDK** (only required when running from source)
- **Telegram Bot token** from `@BotFather` with **Threaded Mode (Forum Topics)** enabled
- **One LLM backend:** GitHub Copilot login (`copilot`, default), an OpenAI-compatible API (`openai_compatible`), or Azure AI Foundry (`azure_foundry`)

### Configuration

Export these environment variables in your shell (for local runs, copy `.env.example` to `.env` and load it into your session) or set them in `/etc/aimed/aimed.env` on Linux:

```dotenv
TELEGRAM__BOTTOKEN=000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
TELEGRAM__BOTUSERNAME=your_medical_bot
COPILOT_TELEMETRY_DISABLED=true

# LLM backend: copilot (default) | openai_compatible | azure_foundry
AIMED__INFERENCE__MODE=copilot
# Required on headless Linux servers when AIMED__INFERENCE__MODE=copilot (no interactive login):
# COPILOT_GITHUB_TOKEN=

# Optional — OpenAI-compatible or Azure AI Foundry settings:
# AIMED__INFERENCE__BASEURL=https://your-endpoint.example/v1
# AIMED__INFERENCE__MODEL=gpt-5.3-codex
# AIMED__INFERENCE__VERIFIERMODEL=gpt-5.6-luna
# AIMED__INFERENCE__WIREAPI=responses
# AIMED__INFERENCE__AUTH=api_key
# AIMED__INFERENCE__APIKEY=TEST_REDACTED_API_KEY_PLACEHOLDER
```

On Linux, pass `--service-user <your-linux-user>` to `install-or-update.sh` to reuse your existing `gh` / Copilot CLI login directly (with read-only `/home` sandboxing), or keep the default `aimed-svc` account and set `COPILOT_GITHUB_TOKEN` (or `openai_compatible` / `azure_foundry`). For Azure AI Foundry with Microsoft Entra ID, set `AIMED__INFERENCE__MODE=azure_foundry` and `AIMED__INFERENCE__AUTH=entra_id` (plus `AZURE_TOKEN_CREDENTIALS=dev` locally or `prod` for Managed Identity).

### Onboard a User (`aimed` CLI)

Create a user vault and print a single-use `https://t.me/<bot>?start=<token>` onboarding link:

```bash
# From source
dotnet run --project src/AiMedical.Cli -c Release -- --data-root ./data user create --display-name "Alex"

# On Linux (installed release)
aimed user create --display-name "Alex"
```

Once the bot is running, open the `https://t.me/<bot>?start=<token>` link in a **1:1 private Telegram chat** to complete setup. You can also run `aimed doctor` (or `dotnet run --project src/AiMedical.Cli -c Release -- --data-root ./data doctor`) to verify your configuration.

## Launch

### Run Locally from Source

```bash
dotnet run --project src/AiMedical.Bot.Host -c Release -- --data-root ./data
```

### Run on Linux from a GitHub Release

```bash
curl -fsSLO https://github.com/arcadiy-magomedov/ai-medical/releases/download/v0.1.4/install-or-update.sh
chmod +x install-or-update.sh
sudo ./install-or-update.sh --version v0.1.4 --data-root /var/lib/aimed --service-user "$USER"

sudo nano /etc/aimed/aimed.env          # Set TELEGRAM__BOTTOKEN, TELEGRAM__BOTUSERNAME, and LLM backend
sudo systemctl enable --now aimed-bot
aimed user create --display-name "Alex"
```

## Architecture & Specifications

- **Baseline v1 Specifications (`00`–`06`):** [`specs/00-overview-and-architecture.md`](specs/00-overview-and-architecture.md)
- **Next-Gen v2 SOTA Longitudinal Architecture (`08`–`12`):**
  - [`specs/08-sota-v2-architecture-and-mirobody-port.md`](specs/08-sota-v2-architecture-and-mirobody-port.md) — Master v2 architecture, Mirobody C# port map, peer-reviewed research foundations, and local-only SQLCipher vault rationale
  - [`specs/09-terminology-series-and-temporal-data-model.md`](specs/09-terminology-series-and-temporal-data-model.md) — Offline LOINC 2.83 / UCUM 2.2 / ICPC-3 / molar-mass C# standardization engine, `series_id`, append-only `medical.db` v3 schema, and Temporal Event Graph
  - [`specs/10-multimodal-ingestion-and-longitudinal-dynamics.md`](specs/10-multimodal-ingestion-and-longitudinal-dynamics.md) — Hybrid PDF/VLM document & prose ingestion with Telegram confirmation, negation-aware journal parser, and personalized `Setpoint` / `prRI` / `RCV` longitudinal math
  - [`specs/11-steward-v2-tools-sandbox-and-async-runtime.md`](specs/11-steward-v2-tools-sandbox-and-async-runtime.md) — Hallucination-resistant `Steward 2.0` clinical passport, flat query tools, sandboxed `code_exec` evaluator, and AMIE two-loop durable async job engine
  - [`specs/12-sota-v2-roadmap-and-migration-plan.md`](specs/12-sota-v2-roadmap-and-migration-plan.md) — 6-wave implementation plan, lossless `v2 -> v3` vault migration, and quantitative evaluation gates

