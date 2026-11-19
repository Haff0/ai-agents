# Changelog

Release tags use `vMAJOR.MINOR.PATCH[-prerelease]` (SemVer, without build metadata).
`Directory.Build.props` supplies the local default; release builds inject the tag version
and source commit into API/Worker assemblies. `GET /api/version` exposes these two values.

Release notes are generated from Conventional Commit subjects (breaking changes, features,
fixes, other changes) by `python3 scripts/release.py changelog vX.Y.Z --previous vA.B.C`.
Omit `--previous` for the first release. The release workflow publishes the generated notes
with the digest manifest; it never creates commits or updates branches.

## Unreleased

- Plan 055: `PlanRun` runs a whole plan through the API. A deterministic decomposer proposes a validated work-package DAG; a different person approves the exact snapshot; the Worker runs it durably (lease, resume after restart, per-package retry/skip/pause/cancel, hard USD budget, replan proposals that need re-approval) and ends with one pull request per repository (multi-repo via `repo_alias`). New tables via `20261101153647_AddPlanRuns` and `AddPlanRunRepos`; new `aitask plan` commands; optional LLM refinement is off by default. See `documentation/plan-runs.md`. Live acceptance with real AI CLIs is queued (plan 055 phase 17).

- Plan038: canonical `/api/v1`, RFC9457 errors with stable codes/trace IDs, protected cursor collection pages, deterministic OpenAPI export/snapshot/compatibility CI and generated TypeScript client. Legacy aliases/offset success DTOs remain supported through at least two minor releases and 2027-04-20. `aitask` defaults to v1; see `documentation/api-contract.md`.

- Plan 037: opt-in multi-repository DAG requests with isolated credentials/workspaces, pinned verification, batch approval, linked draft PRs and aggregate state. Apply `20261020083231_AddMultiRepoRequests`; see `documentation/multi-repo-requests.md`. Full regression is queued separately; live acceptance remains deferred.

- Plan 036: opt-in tenant-scoped PR review/CI polling, bounded review rounds with independent approval and cost caps, verified append-only fixes and durable replies. Apply `20261020054329_AddPrReviewFeedback` before deployment; see `documentation/pr-review-feedback.md`. Live acceptance/provider evidence remains deferred.

- **BREAKING (plan 041):** the Worker Planner now requires `Agents:Planner:Connection` pointing at an
  `AiConnections:<name>` entry (HTTP API of gemini/openai/openai-compatible/anthropic/ollama, or an AI CLI).
  There is no default provider any more and `OPENAI_API_KEY` is no longer used as a Gemini key. A Worker without a
  usable Planner connection does not start in any environment. Set `Agents__Planner__Connection` plus
  `AiConnections__<name>__*` (see `deploy/*.env.example`). Planner usage now appears in the cost ledger and goes
  through budget and provider resilience.
- AI connectivity (HTTP clients, AI CLI runner/adapters, provider-resilience primitives, embeddings, Qdrant client)
  moved into `libs/ConnectAI`; `scripts/index-code-qdrant.ps1` is replaced by `hrm-index` (`src/Hrm.Indexer`).
- Add a scanned GHCR release pipeline, isolated staging/production Compose deployment,
  mandatory database backup, migration, authenticated smoke checks and compatible app rollback.
- Earlier implementation history is available in Git and `documentation/plans/README.md`; no registry
  release or production deployment has been claimed for those commits.

- Add opt-in Haff Rocket.Chat supporter with encrypted inbox/outbox, tenant leases, grants, text-only HTTP responses, confirmation-gated work tasks and admin APIs. Real server/provider/pilot acceptance remains pending; see documentation/rocket-chat-supporter.md.
