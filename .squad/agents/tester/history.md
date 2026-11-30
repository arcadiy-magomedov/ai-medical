# tester — History

## Core Context

- **Role:** Test Engineer
- **Joined:** 2026-11-30

## Learnings

<!-- Append new learnings below -->

### 2026-11-30T10:49:02.311+01:00 — Authored `specs/05-testing-and-clinical-evaluation.md` & tightened layer architecture rules
- Authored the normative testing pyramid, security/multi-patient negative matrix, deterministic `ClinicalEngine` golden/boundary test matrix, and zero-PHI synthetic clinical benchmark specification in `specs/05-testing-and-clinical-evaluation.md`.
- Reconciled `.gitignore` / `.gitleaks.toml` / `pre-commit` binary `*.pdf` blocks (ADR-006) with PDF ingestion benchmarking by specifying `.synthetic.json` manifests under `tests/fixtures/synthetic/` rendered into in-memory PDF byte streams at test runtime.
- Tightened `tests/AiMedical.Architecture.Tests/LayerDependencyTests.cs` to cover previously unchecked `Storage` and `Harness` assemblies via `NetArchTest.Rules`, forbid `System.Net.Http` in `ClinicalEngine` and `Microsoft.Copilot` / `ClinicalEngine` in `Grounding`, and enforce `Cli` <-> `Bot.Host` / `Harness` isolation.

### 2026-11-30T13:16:57.055+01:00 — Expanded `specs/05-testing-and-clinical-evaluation.md` for ADR-008 & ADR-009
- Added ADR-008 pluggable inference contract and security negative matrices (`INF-01..06`, `INF-SEC-01..04`) covering loopback mock `/v1/chat/completions` & `/v1/responses` verification, `GitHub.Capi.Enabled == false`, custom `BaseUrl` (`Type = "openai"` vs `Type = "azure"`), `BearerTokenProvider` refresh via fake `TokenCredential` on `https://ai.azure.com/.default`, dual `primary` + `verifier` routing, non-loopback `http://` rejection, and `Authorization` / `api-key` failure-log redaction.
- Added ADR-009 deterministic `TrainingAnalyticsCalculator` golden/boundary tests (`TRN-CALC-01..10`: `2400 kg` tonnage, Epley/Brzycki `e1RM` with `>12` reps clamping & Brzycki `r=37` singularity guard, `ACWR` & `>15%` weekly volume-spike alerts, `FakeTimeProvider` plateau/deload/pain holds, and pediatric `Age < 18` `1RM` rejection).
- Added Personal Trainer topic/session & `ITrainerPatientScope` SQLite write-denial isolation tests (`TRN-ISO-01..06`), `OnAgentStop` mandatory `GetTrainingDiaryAnalysis` + `GetReadOnlyMedicalTrainingProfile` gate fault-injection tests (`TRN-GATE-01..04`), and multilingual RU/EN/CS synthetic trainer benchmarks (`EVAL-PT-01..07`) while preserving all ADR-007 invariants.

### 2026-11-30T13:16:57.055+01:00 — Aligned `LayerDependencyTests.cs` with ADR-008 & ADR-010 Entra ID boundaries
- Updated `tests/AiMedical.Architecture.Tests/LayerDependencyTests.cs` so `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, and `AiMedical.Storage` explicitly forbid `Azure.Core` and `Azure.Identity` across both `NetArchTest.Rules` assembly checks and `.csproj` `ForbiddenProjectReferences`, while leaving `AiMedical.Harness`, `AiMedical.Bot.Host`, and `AiMedical.Cli` permitted to reference `Azure.Core` / `Azure.Identity` (`DefaultAzureCredential`).
- Added `Directory.Packages.props` guard assertions verifying central pinning of `Azure.Core` and `Azure.Identity` alongside `Microsoft.Data.Sqlite.Core` and `SQLitePCLRaw.bundle_e_sqlcipher`.
- Verified `dotnet format AiMedical.slnx --verify-no-changes --no-restore`, `dotnet build AiMedical.slnx -c Release --no-restore -warnaserror` (0 warnings, 0 errors), and `dotnet test --solution AiMedical.slnx -c Release --no-build` (16/16 passing).

### 2026-11-30T13:25:00.000+01:00 — Enforced ADR-011 `System.CommandLine` & `release.yml` architecture guards and expanded `specs/05` operational release tests
- Updated `tests/AiMedical.Architecture.Tests/LayerDependencyTests.cs` to forbid `System.CommandLine` across `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Grounding`, `AiMedical.Storage`, and `AiMedical.Harness` (in both `NetArchTest.Rules` assembly rules and `.csproj` `ForbiddenProjectReferences`, allowing it only in `AiMedical.Bot.Host` and `AiMedical.Cli`), and added `Repository_Must_Enforce_Phi_Secret_And_SqlCipher_Guardrails` assertions for `System.CommandLine` central pinning in `Directory.Packages.props` and `.github/workflows/release.yml` existence.
- Updated `specs/05-testing-and-clinical-evaluation.md` with `System.CommandLine` (`3.0.0`) dependency rules and Section 3.6 (`OPS-DR-01..03`, `OPS-WAL-01..02`, `OPS-REL-01..03`) covering `--data-root <path>` 3-tier precedence across `AiMedical.Bot.Host` and `aimed`, simulated OS-reinstall `DataRoot` reattachment survival, concurrent SQLCipher WAL safety (`AiMedical.Bot.Host` polling vs `aimed user create`/`revoke` and `aimed-svc` ownership), and Linux release bundle (`PublishSingleFile=false` preserving `copilot-runtime`, `runtime.node`, `libe_sqlcipher.so`), `SHA256SUMS.txt` verification, and `/opt/aimed/current` atomic symlink upgrade/rollback checks.
- Verified `dotnet format AiMedical.slnx --verify-no-changes --no-restore`, `dotnet build AiMedical.slnx -c Release -warnaserror` (0 warnings, 0 errors), and `dotnet test --solution AiMedical.slnx -c Release --no-build` (16/16 passing).

