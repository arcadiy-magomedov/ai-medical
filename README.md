# ai-medical

Private single-chat Telegram medical consultant that runs on your own machine or Linux server using outbound HTTPS long-polling with zero public inbound ports.

- **Single private-chat medical consultant:** Analyzes lab PDFs, specialist notes, and clinical photos in your language with zero Forum Topics setup or managed-bot sprawl.
- **Per-user encrypted SQLite vaults:** Stores each account's records and documents in an isolated SQLCipher database and AES-256-GCM encrypted blob vault under `--data-root`.
- **Conversational by default:** Greetings and unambiguous latest lab results can be answered locally. A dialogue model can look up records, compare results, or ask one focused question. Clinical decisions, images, and requests for detailed analysis use a separate, evidence-checked clinical review. Urgent symptoms bypass model inference.
- **Questions during PDF uploads:** The bot acknowledges the question while it processes earlier uploads in that chat. The clinical answer uses the verified reports. If a report needs confirmation or cannot be read, the bot explains what to do instead of guessing.
- **Continuity:** A private checkpoint carries recent exchanges, attributed self-reports and a time- and revision-limited working plan. Background reviews cannot send messages or edit patient records. Ask for a detailed breakdown when you want more than the short answer.
- **Medical literature:** Explicit research requests use a live, date-sorted PubMed search for guidelines, consensus statements, systematic reviews and meta-analyses. Source links come from retrieved records, not generated URLs. This is not an unrestricted web or individual-trial search.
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
# Optional: faster tool-capable dialogue model on the primary provider (defaults to MODEL).
# AIMED__INFERENCE__DIALOGUEMODEL=
# Optional: low, medium, or high where supported. Defaults are low for chat and medium for analysis.
# AIMED__INFERENCE__DIALOGUEREASONINGEFFORT=low
# AIMED__INFERENCE__CLINICALREASONINGEFFORT=high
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

`aimed telemetry summary --hours 24` reports p50 and p95 time to the first delivered answer by route. It includes queue time and excludes typing indicators, upload receipts and draft previews.

## Using another client

`AiMedical.Harness.Clinical.IClinicalConversationEngine` accepts an authenticated `IPatientClinicalScope` and a `ClinicalConversationRequest`. No Telegram ID, chat markup or network listener is required. Clients can submit text or a finalized transcript, optionally with sanitized images. A host can call `AnalyzeUploadedImagesAsync` for image intake.

```csharp
var turn = await engine.RespondAsync(scope, new ClinicalConversationRequest(message)
{
    PreviousConversation = lastDeliveredCheckpoint,
    KnownPatientNames = householdAliases,
}, cancellationToken);
```

Send only `turn.Reply` to the client. `Reply.Text` starts with any emergency instruction; `Disclaimer`, `Sources` and `RequestedCharts` are separate presentation fields. Keep `turn.Conversation` on the server, scoped to the authorized patient and conversation. Save it only after delivery. If `turn.PrepareReview` is true, schedule `PrepareReviewAsync` for that checkpoint and discard stale results. Use cancellation for interruptions. Media streaming, transcription and speech synthesis belong in the client adapter.

## Launch

### Run Locally from Source

```bash
dotnet run --project src/AiMedical.Bot.Host -c Release -- --data-root ./data
```

### Run on Linux from a GitHub Release

```bash
curl -fsSLO https://github.com/arcadiy-magomedov/ai-medical/releases/latest/download/install-or-update.sh
chmod +x install-or-update.sh
sudo ./install-or-update.sh --data-root /var/lib/aimed --service-user "$USER"

sudo nano /etc/aimed/aimed.env          # Set TELEGRAM__BOTTOKEN, TELEGRAM__BOTUSERNAME, and LLM backend
sudo systemctl enable --now aimed-bot
aimed user create --display-name "Alex"
```
