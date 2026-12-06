# Runs dashboard

A local web page that shows the live state of Jira tasks and Orchestrator runs: the step they are in, the agents working in parallel, the node graph of every tool call, live agent logs, the plan, the diff, a `needsDecision` banner and a real PowerShell terminal in the run's worktree.

It only reads what the kit already writes under the runs root (see "Data folders"). It replaces the small dashboard that the AgentGateway used to serve at `/runs`; the gateway has no dashboard now.

## Parts

| Folder | What it is |
|---|---|
| `server/` | `RunsReader.csproj`, a .NET 10 ASP.NET Core app. Reads run files, streams changes (SSE `/api/stream`), runs `git diff` through `ai/tools/git/Invoke-Git.ps1`, hosts the shell (WebSocket `/api/runs/{id}/pty`), and serves `web/dist` |
| `web/` | React + Vite + TypeScript app. Builds to `web/dist` |
| `schema/` | JSON schemas of `state.json`, `events.jsonl` and `activity.jsonl`; the single source of the formats |
| `scripts/` | `Build-RunsDashboard.ps1`, `Start-RunsDashboard.ps1` |
| `tests/` | `Test-RunsReader.ps1`, `Test-RunsReaderPty.ps1` and sample runs in `fixtures/` |

Needs the .NET 10 SDK and Node.js with npm (both checked with a clear message when missing).

## Build

```powershell
pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Build-RunsDashboard.ps1
```

Runs `npm ci` in `web/` only when `node_modules` is missing or `package-lock.json` is newer than the last install (the first run downloads packages), then `npm run build`, then `dotnet build -c Release` of the reader. `-SkipWeb` builds only the reader, `-SkipServer` only the web app.

## Start and stop

```powershell
pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1            # build if needed, start, open the browser
pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1 -NoOpen    # start and print the URL only
pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1 -Port 8800
pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1 -Stop      # stop the reader this script started
```

- The default port is 8766, on `127.0.0.1` only.
- The script builds first when the reader DLL or `web/dist` is missing or older than its sources.
- If `/api/health` already answers, no second reader is started; the browser just opens.
- The reader runs hidden in the background and survives the terminal. It writes `reader-<port>.log` and `reader-<port>.log.err` into the state folder. `-Stop` ends the process recorded in `reader-<port>.pid` and the shells it started; use the same `-Port` that started it.
- The script prints the runs root it uses, so you can check that the dashboard and the AI sessions look at the same folder.
- `ai/tools/Open-RunsDashboard.ps1` still works and forwards `-Port` and `-NoOpen` to `Start-RunsDashboard.ps1`.

## Security model

- The reader listens on `127.0.0.1` only.
- Every `/api/*` request needs the token (bearer header, or the session cookie made from it). A wrong or missing token gets 401.
- The `Host` header must be `127.0.0.1:<port>` or `localhost:<port>` and a present `Origin` must match, otherwise 403. This blocks other websites and DNS rebinding. The WebSocket checks the token and `Origin` before any process is created.
- The token is random, kept in a per-user file (see "Data folders"), or set with `RUNS_DASHBOARD_TOKEN`. `Start-RunsDashboard.ps1` never prints it. It reaches the page only in the URL fragment (`#token=...`), which browsers do not send over HTTP; the page exchanges it for an HttpOnly session cookie (`POST /api/session`) and strips it from the address bar.
- File access is limited to run folders under the runs root; run ids with path traversal are rejected with 404.

> **Warning: the terminal is a real shell.** The PowerShell at the bottom of the page runs every command with the full rights of your Windows account. The git, build, database and search guards of the AI hooks do not apply to what you type there. Whoever holds the token can run commands as you, so keep the token file private, never paste a `#token=` URL anywhere, and do not run the reader on a shared machine account. Each command line you send is written to the shell audit log (secrets masked), but that is a record, not a restriction.

## Data folders

| What | Where |
|---|---|
| Runs root (read only): `<runId>\state.json`, `events.jsonl`, `activity.jsonl`, `plan.md`, `live\*.log`, `_active.json` | `AI_RUNS_DIR`, or `%LOCALAPPDATA%\AiKit\runs` when it is not set |
| State folder: `token.txt`, `reader-<port>.pid`, `reader-<port>.log`, `reader-<port>.log.err` | `runs-dashboard` next to the runs root (the parent folder of the runs root) |
| Shell audit log (`type = dashboard-shell`) | `AI_SHELL_AUDIT_DIR`, or `%LOCALAPPDATA%\AiKit\audit` |
| Web build output | `web/dist` |

The writers (hooks, orchestrator) and the reader must use the same runs root. If a process of an AI app sees a different `%LOCALAPPDATA%` than your terminal, set `AI_RUNS_DIR` as a user environment variable so both sides agree; the start script shows the folder it uses.

Other settings: `RUNS_DASHBOARD_PORT` (default port of the reader when started by hand) and `RUNS_DASHBOARD_TOKEN` (use this token instead of the token file).

## Development and tests

```powershell
pwsh -NoProfile -File ai/tools/runs-dashboard/tests/Test-RunsReader.ps1      # HTTP security, run reading, SSE
pwsh -NoProfile -File ai/tools/runs-dashboard/tests/Test-RunsReaderPty.ps1   # shell WebSocket
```

Both start their own reader on a spare port with a temporary runs root and clean up. For web work, start the reader, then run `npm run dev` in `web/`; Vite proxies `/api` to the reader (`RUNS_DASHBOARD_PORT` selects the port).
