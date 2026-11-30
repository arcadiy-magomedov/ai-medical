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
