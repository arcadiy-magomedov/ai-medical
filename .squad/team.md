# Squad Team

> ai-medical

## Coordinator

| Name | Role | Notes |
|------|------|-------|
| Squad | Coordinator | Routes work, enforces handoffs and reviewer gates. |

## Members

| Name | Role | Charter | Status |
|------|------|---------|--------|
| lead | lead | `.squad/agents/lead/charter.md` | ✅ Active |
| reviewer | reviewer | `.squad/agents/reviewer/charter.md` | ✅ Active |
| devrel | devrel | `.squad/agents/devrel/charter.md` | ✅ Active |
| security | security | `.squad/agents/security/charter.md` | ✅ Active |
| docs | docs | `.squad/agents/docs/charter.md` | ✅ Active |
| backend | Backend Developer | `.squad/agents/backend/charter.md` | ✅ Active |
| ai | AI / ML Engineer | `.squad/agents/ai/charter.md` | ✅ Active |
| data | Data Engineer | `.squad/agents/data/charter.md` | ✅ Active |
| tester | Test Engineer | `.squad/agents/tester/charter.md` | ✅ Active |

## Built-in Support Agents

| Name | Role | Charter | Status |
|------|------|---------|--------|
| Scribe | Decision Merger | `.squad/agents/scribe/charter.md` | 📋 Silent |
| Ralph | Work Monitor | `.squad/agents/ralph/charter.md` | 🔄 Monitor |
| Rai | RAI Reviewer | `.squad/agents/rai/charter.md` | 🛡️ RAI |
| Fact Checker | Devil's Advocate & Verification Agent | `.squad/agents/fact-checker/charter.md` | 🔍 Verifier |

## Project Context

- **Project:** `ai-medical`
- **Repository:** `https://github.com/arcadiy-magomedov/ai-medical`
- **Stack:** .NET 10 (`AiMedical.slnx`), C# latest, `Microsoft.Copilot.SDK` v2 (`CopilotClientMode.Empty`), `Telegram.Bot` (Bot API 9.4+ outbound long-polling), `Microsoft.Data.Sqlite` (per-user isolated vaults), xUnit v3 (`Microsoft.Testing.Platform`), `NetArchTest.Rules`
- **Core Capabilities:**
  1. Zero-inbound-port Telegram Bot running on a home server behind NAT.
  2. Operator CLI (`aimed`) that provisions a dedicated per-user directory, isolated SQLite vault, and single-use `t.me/<bot>?start=<token>` deep-link onboarding token.
  3. Multi-patient household support (parent + child/dependants) isolated via Telegram Private-Chat Forum Topics (`(chat_id, message_thread_id) -> PatientId`) and pediatric-aware clinical rules.
  4. Multi-specialist clinical reasoning harness backed by 4-layer authoritative medical grounding (LOINC, RxNorm, MedlinePlus Connect, NCBI StatPearls, USPSTF/NICE/PubMed Practice Guidelines, OpenFDA/DailyMed) and cross-model entailment verification.
  5. Automatic input language detection and same-language response mirroring.
- **Created:** 2026-11-30
