# Work Routing

How to decide who handles what.

## Routing Table

| Work Type | Route To | Examples |
|-----------|----------|----------|
| System architecture, ADRs, cross-cutting boundaries | `lead` | Solution layering, component contracts, sprint decomposition |
| Multi-specialist Copilot SDK harness, prompts, grounding, multilingual | `ai` | `AiMedical.Harness`, `AiMedical.Grounding`, sub-agents, `OnAgentStop` entailment gate |
| SQLite schemas, LOINC/RxNorm normalization, deterministic calculators | `data` | `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Storage`, adult/pediatric trend math |
| Telegram Bot worker, Topic routing, Elicitation UI, `aimed` CLI | `backend` | `AiMedical.Bot.Host`, `AiMedical.Cli`, chart PNG rendering, long-polling resilience |
| Onboarding crypto, allowlisting, PHI redaction, SAST/secret guards | `security` | `t.me` CSPRNG invite tokens, SHA-256 storage, `.gitleaks.toml`, pre-commit & CodeQL |
| Unit, architecture, contract, clinical-eval & leakage tests | `tester` | `AiMedical.Architecture.Tests`, `AiMedical.UnitTests`, synthetic multi-lingual fixtures |
| PR quality, correctness, concurrency & analyzer compliance | `reviewer` | Code review gates, async/threading safety, boundary enforcement |
| Technical specifications, runbooks, architecture docs | `docs` | `specs/*.md`, internal reference documentation |
| Developer onboarding, `README.md`, operator quickstarts | `devrel` | Setup guides, home-server deployment walkthroughs |

## Issue Routing

| Label | Action | Who |
|-------|--------|-----|
| `squad` | Triage: analyze issue, assign `squad:{member}` label | Lead |
| `squad:{name}` | Pick up issue and complete the work | Named member |

### How Issue Assignment Works

1. When a GitHub issue gets the `squad` label, the **Lead** triages it — analyzing content, assigning the right `squad:{member}` label, and commenting with triage notes.
2. When a `squad:{member}` label is applied, that member picks up the issue in their next session.
3. Members can reassign by removing their label and adding another member's label.
4. The `squad` label is the "inbox" — untriaged issues waiting for Lead review.

## Rules

1. **Eager by default** — spawn all agents who could usefully start work, including anticipatory downstream work.
2. **Scribe always runs** after substantial work, always as `mode: "background"`. Never blocks.
3. **Quick facts → coordinator answers directly.** Don't spawn an agent for "what port does the server run on?"
4. **When two agents could handle it**, pick the one whose domain is the primary concern.
5. **"Team, ..." → fan-out.** Spawn all relevant agents in parallel as `mode: "background"`.
6. **Anticipate downstream work.** If a feature is being built, spawn the tester to write test cases from requirements simultaneously.
7. **Issue-labeled work** — when a `squad:{member}` label is applied to an issue, route to that member. The Lead handles all `squad` (base label) triage.

## Work Type → Agent

| Work Type | Primary | Secondary |
|-----------|---------|----------|
| lead | lead | reviewer |
| ai | ai | data |
| data | data | backend |
| backend | backend | security |
| security | security | reviewer |
| tester | tester | reviewer |
| reviewer | reviewer | lead |
| docs | docs | lead |
| devrel | devrel | docs |
| Backend Developer | backend | — |
| AI / ML Engineer | ai | — |
| Data Engineer | data | — |
| Test Engineer | tester | — |
