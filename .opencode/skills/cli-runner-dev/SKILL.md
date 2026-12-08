---
name: cli-runner-dev
description: Develop the AI CLI runner core (IAiCliRunner, claude/codex/gemini adapters, isolated workspace, complexity router) in the .NET solution following documentation/plans/001 and documentation/plans/002. Vietnamese triggers - phát triển lõi chạy AI CLI.
---

<!-- Auto-synced from ai-project/skills/cli-runner-dev/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# CLI Runner Developer

Knowledge specific to this feature. This skill describes another project's .NET solution (not the projects in `ai-project/workspace.md`); the work-package flow it used to extend was retired (see `ai/skills/README.md`).

## Required context
`documentation/plans/done-verified/001-ai-cli-runner/001-ai-cli-runner.md`, `documentation/plans/done-verified/002-complexity-router/002-complexity-router.md`.

## Architecture (the repo's Clean Architecture)
- Interfaces/DTOs in `Hrm.Application/Abstractions/{AiCli,Routing}`; implementations in `Hrm.Infrastructure/{AiCli,Routing}`; entities in `Hrm.Domain`; orchestration in `Hrm.Worker`. Register DI in the matching `DependencyInjection.cs`.
- Application/Domain must not reference Infrastructure.

## Technical rules
- Start processes with `ProcessStartInfo.ArgumentList` (never concatenate a shell string), `UseShellExecute=false`, read stdout/stderr asynchronously, support `CancellationToken`, hard timeout, kill the whole process tree (`Kill(entireProcessTree: true)`).
- Pass only whitelisted environment variables; never write secrets to logs/DB; cap log size.
- An adapter does one thing: map `AiCliRequest` -> argv/env and parse output; use argv snapshot tests that need no real CLI.
- Triage: short timeout, strict JSON parsing, error -> fall back to T2; **never** let triage block the pipeline.
- The validator checks the run's `result.json` schema, `files_scope`, and that the patch applies.
- Bounded retry/requeue; permanent errors -> dead-letter, never an endless `Nack requeue`.
- Async end to end, pass `CancellationToken`; follow the neighbouring file style (file-scoped namespace, `sealed` for concrete classes).

## Verification
Planned checks: build `AI-Tool-Management.sln` and run `dotnet test` with a fake CLI (echo script) for the cases success, exit != 0, timeout, schema-invalid JSON. Tests needing a real CLI carry `[Trait("Category","Manual")]`. Per `ai/rules/build-test.md`, local build and fake-CLI unit tests (`--filter "Category!=Manual"`) run automatically during verification, whereas `[Trait("Category","Manual")]`, real-provider, or DB tests require an explicit user request (otherwise state they are unverified).
