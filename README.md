# ai-medical

Private single-chat Telegram medical consultant that runs on your own machine or Linux server using outbound HTTPS long-polling with zero public inbound ports.

- **Single private-chat medical consultant:** Analyzes lab PDFs, specialist notes, and clinical photos in your language with zero Forum Topics setup or managed-bot sprawl.
- **Per-user encrypted SQLite vaults:** Stores each account's records and documents in an isolated SQLCipher database and AES-256-GCM encrypted blob vault under `--data-root`.
- **Fast, concise internal specialist routing:** A deterministic pre-flight router selects the optimal clinical focus (**General Physician**, **Diabetologist**, **Clinical Nutritionist**, **Dermatologist**, **Gastroenterologist**, plus automatic **Pediatrics** overlay under age 18) and executes one focused specialist call guarded by a fast deterministic safety and citation gate.
- **Household profiles in one chat:** Catch DOB/name mismatches on uploaded PDFs and switch between `Self` and family members via `/patients` or `/dependant` in the same private chat.
- **Native Telegram AI UX:** Streams live stage drafts (`sendMessageDraft`) with native Stop cancellation, renders concise Rich Markdown messages and in-memory PNG trend charts, and supports optional `$0/month` static Mini App intake forms and HITL lab review tables.

## Setup

### Prerequisites

- **.NET 10 SDK** (only required when running from source)
- **Standard Telegram Bot token** from `@BotFather` (no Threaded Mode / Forum Topics required)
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
