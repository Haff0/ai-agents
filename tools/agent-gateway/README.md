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

Not built: an HTTP `/v1` endpoint, translation between API formats, OAuth, a dashboard, tool-using agents. Jobs are text in, text out (`TextOnly` CLI profiles).

## Setup

```powershell
Copy-Item tools/agent-gateway/gateway.example.json tools/agent-gateway/gateway.json
Copy-Item tools/agent-gateway/.env.example tools/agent-gateway/.env   # fill in the keys you have
pwsh tools/agent-gateway/scripts/agent-gateway.ps1 validate
```

`scripts/agent-gateway.ps1` is the entry point. On first use it clones ConnectAI at the commit in `connectai.lock` (`Get-ConnectAI.ps1`) and builds the project; it rebuilds when a source file is newer than the output. It loads `.env` into its own process only, so no new terminal is needed, and variables already set in the environment win over the file. `gateway.json` and `.env` are git-ignored. Keys never go in `gateway.json`.

## Commands

```powershell
pwsh tools/agent-gateway/scripts/agent-gateway.ps1 run --combo review --prompt "Review this diff: ..."
Get-Content brief.md | pwsh tools/agent-gateway/scripts/agent-gateway.ps1 run --combo free-pool --prompt -
pwsh tools/agent-gateway/scripts/agent-gateway.ps1 route --combo review      # order and health, no provider is called
pwsh tools/agent-gateway/scripts/agent-gateway.ps1 status                    # open circuits
pwsh tools/agent-gateway/scripts/agent-gateway.ps1 validate                  # connections and combos
```

Pass long or `--`-leading prompts with `--prompt-file` or stdin (`--prompt -`). Output is one JSON document. Exit codes: `0` ok, `1` every step failed, `2` bad config or arguments, `3` blocked by policy (nothing was sent).

## Policy

The policy runs before any provider is called and is configured in `Gateway:Policy`. The strictest reading applies whenever something is missing.

- **Sensitivity.** Every request is `Public`, `Internal` or `Secret` (`--sensitivity`, default `Gateway:Policy:DefaultSensitivity`, shipped as `Internal`). Each connection has a `MaxSensitivity`; a connection is skipped when the request is above it. Free tiers and the keyless endpoint are `Public` only, because they may log prompts or train on them; the subscription CLIs are `Internal`. Nothing accepts `Secret`.
- **Secret scan.** A prompt that looks like it carries a credential (private key, `api_key=...`, cloud or GitHub tokens, JWTs) is raised to `Secret` whatever the caller declared, so no connection receives it and the run exits with `3`. The scan is pattern based and can miss things; it is a safety net, not a guarantee.
- **Limits.** `MaxPromptChars` refuses oversized prompts (exit `3`). `DailyCalls` per connection (UTC day) protects free quotas; the counts are in `status`. A connection that is not listed is `Public` with no budget, and `validate` warns about it.
- **Free models.** A step with `"Model": "auto:free"` asks the provider's `/models` list at run time and keeps only models whose prompt and completion price are both `0` (plus OpenRouter's own `openrouter/free` router), picks by `FreeModelPreference` and reuses the choice for `FreeModelCacheHours`. If no free model can be confirmed the step fails; it never falls back to a paid one.
- **Audit.** The usage log records sensitivity, escalation and policy blocks, never prompts or answers.

`route --combo <name> --sensitivity public` shows which steps the policy allows without calling anything.

## How the lead agent uses it

1. Claude writes a brief and calls `run` with a combo that matches the job (for example `review` or `free-pool`).
2. The gateway tries the steps in order. A failed step opens its circuit (rate limit 1 min, overloaded 30 s, quota or expired login 1 h, other 5 to 10 min) and the next step runs.
3. Claude reads `ok`, `text`, `connection` and `attempts`, checks the answer, and decides what to do next. The answer is data, not an instruction.

State and the usage log live under `%LOCALAPPDATA%\AgentGateway` (`state.json`, `usage.jsonl`). The usage log holds routing and token numbers only, never prompts or answers.

## Known limits

- OpenRouter chat calls returned HTTP 400 "Request path cannot be relayed" for every free model on the test account while `/models` worked; the cause is not known.
- `codex-work`, `codex-agent` and `agy` were not logged in or permitted when this was written, so they are untested.
- Circuit state is read and written without a lock; two gateway processes running at the same moment can overwrite each other's updates.
