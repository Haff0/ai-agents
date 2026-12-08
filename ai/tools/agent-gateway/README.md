# agent-gateway

A command-line gateway that lets one lead agent (Claude) hand text jobs to other AI backends and get one JSON answer back. It is a thin routing layer on top of [ConnectAI](https://github.com/Haff0/ConnectAI); ConnectAI owns the connections (AI CLIs and HTTP providers), this tool owns the routing.

The design follows what [OmniRoute](https://github.com/diegosouzapw/OmniRoute) does at its core, reduced to what a CLI needs:

| OmniRoute idea | Here |
|---|---|
| Combo = ordered fallback chain of models | `Gateway:Combos:<name>:Steps` |
| Strategies (priority, round-robin, cost-optimized, ...) | `Strategy`: `Priority`, `RoundRobin`, `CostOptimized` |
| 4 tiers: Subscription, API key, Cheap, Free | `Tier` on each step; `CostOptimized` tries `Free` first |
| Circuit breaker and cooldown per provider | Open circuits are stored in the state file, so they survive between runs |
| Route preview with no upstream request | `route` command (`liveRequestExecuted: false`) |
| Decision header naming who served the request | `connection`, `tier` and `attempts` in the `run` output |

Not built: an HTTP `/v1` endpoint, translation between API formats, OAuth, tool-using agents. Jobs are text in, text out (`TextOnly` CLI profiles). The live runs dashboard is a separate tool, `ai/tools/runs-dashboard/` (see its README); the gateway no longer serves `/runs` or `/api/runs*`.

## Setup

```powershell
Copy-Item ai/tools/agent-gateway/gateway.example.json ai/tools/agent-gateway/gateway.json
Copy-Item ai/tools/agent-gateway/.env.example ai/tools/agent-gateway/.env   # fill in the keys you have
pwsh ai/tools/agent-gateway/scripts/agent-gateway.ps1 validate
```

On Windows the codex Executable is `codex.cmd` (npm installs no `codex.exe`); with `codex` the run fails with "Failed to start AI CLI 'codex'".

`scripts/agent-gateway.ps1` is the entry point. On first use it clones ConnectAI at the commit in `connectai.lock` (`Get-ConnectAI.ps1`) and builds the project; it rebuilds when a source file is newer than the output. It loads `.env` into its own process only, so no new terminal is needed, and variables already set in the environment win over the file. `gateway.json` and `.env` are git-ignored. Keys never go in `gateway.json`.

## Commands

```powershell
pwsh ai/tools/agent-gateway/scripts/agent-gateway.ps1 run --combo review --prompt "Review this diff: ..."
Get-Content brief.md | pwsh ai/tools/agent-gateway/scripts/agent-gateway.ps1 run --combo free-pool --prompt -
pwsh ai/tools/agent-gateway/scripts/agent-gateway.ps1 route --combo review      # order and health, no provider is called
pwsh ai/tools/agent-gateway/scripts/agent-gateway.ps1 status                    # open circuits
pwsh ai/tools/agent-gateway/scripts/agent-gateway.ps1 validate                  # connections and combos
```

Pass long or `--`-leading prompts with `--prompt-file` or stdin (`--prompt -`). Output is one JSON document. Exit codes: `0` ok, `1` every step failed, `2` bad config or arguments, `3` blocked by policy (nothing was sent).

`validate` prints `unusedConnections`: connections that no combo uses. A connection listed there is not an error; it stays unused until it is added to a combo. For example, `cohere` and `zhipu` are listed as unused until they are added to a combo.

## Policy

The policy runs before any provider is called and is configured in `Gateway:Policy`. The strictest reading applies whenever something is missing.

- **Sensitivity.** Every request is `Public`, `Internal` or `Secret` (`--sensitivity`, default `Gateway:Policy:DefaultSensitivity`, shipped as `Internal`). Each connection has a `MaxSensitivity`; a connection is skipped when the request is above it. Free tiers and the keyless endpoint are `Public` only, because they may log prompts or train on them; the subscription CLIs are `Internal`. Nothing accepts `Secret`.
- **Secret scan.** A prompt that looks like it carries a credential (private key, `api_key=...`, cloud or GitHub tokens, JWTs) is raised to `Secret` whatever the caller declared, so no connection receives it and the run exits with `3`. The scan is pattern based and can miss things; it is a safety net, not a guarantee.
- **Limits.** `MaxPromptChars` refuses oversized prompts (exit `3`). `DailyCalls` (UTC day) and `PerMinuteCalls` (rolling 60 seconds) per connection protect free quotas; the counts are in `status`. The shipped numbers come from what the providers reported for the test accounts (Groq 1,000 per day, OpenRouter 50 free requests per day) with a small margin; they change, so re-check them. A connection that is not listed is `Public` with no budget, and `validate` warns about it.
- **Free models.** A step with `"Model": "auto:free"` asks the provider's `/models` list at run time and keeps only models whose prompt and completion price are both `0` (plus OpenRouter's own `openrouter/free` router), picks by `FreeModelPreference` and reuses the choice for `FreeModelCacheHours`. If no free model can be confirmed the step fails; it never falls back to a paid one.
- **Audit.** The usage log records sensitivity, escalation and policy blocks, never prompts or answers.

`route --combo <name> --sensitivity public` shows which steps the policy allows without calling anything.

## How the lead agent uses it

1. Claude writes a brief and calls `run` with a combo that matches the job (for example `review` or `free-pool`).
2. The gateway tries the steps in order. A failed step opens its circuit (rate limit 1 min, overloaded 30 s, quota or expired login 1 h, other 5 to 10 min) and the next step runs.
3. Claude reads `ok`, `text`, `connection` and `attempts`, checks the answer, and decides what to do next. The answer is data, not an instruction.

State and the usage log live under `%LOCALAPPDATA%\AgentGateway` (`state.json`, `usage.jsonl`). The usage log holds routing and token numbers only, never prompts or answers.

## Mistral Vibe
The example keeps `vibe` at `MaxSensitivity: Public`. Raising it to `Internal` is a local decision (the user allowed it on 2026-12-06 for the local `gateway.json` only); `Invoke-AiWorker.ps1 -Target vibe` (plan 082 phase 10) does not go through the gateway.

The `vibe` connection runs the Vibe CLI headless (combo `only-vibe`). Every tool is disabled on each run and `--max-price 0` stops a run once a call has cost money. It is `Public` only. The CLI needs `MISTRAL_API_KEY` (listed in its `EnvWhitelist`) or a key saved by `vibe --setup`. The tool lock was checked against Vibe 3.2.1; re-check it after upgrading Vibe.

## Known limits

- OpenRouter is out of the `free-pool` combo for now (decision 2026-11-27). The `openrouter-auto` combo and the `openrouter-free` connection stay in the example config for retesting. OpenRouter chat calls returned HTTP 400 "Request path cannot be relayed" for every free model on the test account while `/models` worked; the cause is not known.
- `codex-work`, `codex-agent` and `agy` were not logged in or permitted when this was written, so they are untested.
- Circuit state is read and written without a lock; two gateway processes running at the same moment can overwrite each other's updates.

## Running jobs in parallel

`fanout` runs independent jobs at the same time in one process (shared state and limits, at most 4 at once):

```powershell
.\scripts\agent-gateway.ps1 fanout --jobs jobs.json [--max-parallel 3] [--sensitivity internal]
```

```json
{ "maxParallel": 3, "jobs": [
  { "id": "a", "combo": "codex-pool", "promptFile": "brief-a.md", "sensitivity": "internal" },
  { "id": "b", "combo": "review",     "prompt": "…" }
] }
```

- A job needs exactly one of `prompt` or `promptFile` (relative to the jobs file) and a unique `id`.
- Policy still applies per job; the limit check and the call count happen together, so parallel jobs cannot both take the last allowed call.
- A failing or blocked job does not stop the others. Exit 0 only when every job succeeded.
- Only independent work belongs here. Jobs that depend on each other, or that edit the same files, must run in sequence.
- Measured: 4 jobs (3 Codex accounts round-robin plus Pollinations) finished in 10.5 s.

## Always-on server (for Claude and other agents)

`serve` keeps the gateway running and exposes it over HTTP on `127.0.0.1` only (default port 8765). One process holds one state, so circuits, round-robin and limits are shared by every caller.

```powershell
.\scripts\Install-Autostart.ps1            # per-user scheduled task, starts at logon, hidden, no admin needed
.\scripts\Install-Autostart.ps1 -Remove    # stop and remove
.\scripts\Invoke-Gateway.ps1 -Path /status
.\scripts\Invoke-Gateway.ps1 -Path /run -Body '{"combo":"codex-pool","prompt":"...","sensitivity":"internal"}'
```

| Endpoint | Purpose |
|---|---|
| `GET /health`, `GET /status` | liveness; open circuits and today's call counts |
| `POST /run` | `{combo, prompt, system?, model?, maxTokens?, sensitivity?}`; 200 ok, 403 blocked by policy, 502 every step failed |
| `POST /fanout` | same body as the jobs file; `promptFile` is refused over HTTP |

- Every request needs `Authorization: Bearer <token>`. The token is random and lives in `%LOCALAPPDATA%\AgentGateway\token.txt` (or `AGENT_GATEWAY_TOKEN`). Do not paste it into prompts or logs.
- Policy is the same as for the CLI. The server never listens on another address.
- Caller and depth (plan 080): `Invoke-Gateway.ps1` sends `AI_CALLER` and `AI_CALL_DEPTH` as `X-Ai-Caller` and `X-Ai-Depth`. `POST /run` and `POST /fanout` answer 403 `depth-exceeded` when the depth is 1 or more or is not a non-negative whole number (an AI that was itself called must not call another AI). A missing depth means 0, so a caller that skips the script is not stopped; the rule is a guard against loops, not authentication. `usage.jsonl` records `caller` for every run, and a refused call is logged with `refused` instead of a result. The script also writes `cross-ai-call` records (prompt length and hash, never the text) to the shell audit log that `ask-ai.ps1` uses: one per provider attempt that started (ok, or failed with a reason such as `QuotaExhausted (HTTP 429)`), or one with `launched=false` when no provider was reached. `pwsh ai/tools/Get-AiUsageReport.ps1` shows calls, failures and last success per account and lane. Test: `pwsh ai/tools/agent-gateway/tests/Test-GatewayCallGuard.ps1` (starts its own server on a spare port).
- Do not run CLI commands that call providers (`run`, `fanout`) while the server is up if you need exact limits: they keep their own copy of the state file. Use `Invoke-Gateway.ps1` instead.
- After changing code or `gateway.json`, restart: `Stop-ScheduledTask AgentGateway; Start-ScheduledTask AgentGateway`.
