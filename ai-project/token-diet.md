# Token diet: what to switch off (user guide)

Context of plan 082 (`documentation/ai-plans/082-token-diet.md`, Phase 3). Every connector and plugin that is loaded adds tool definitions to the prompt of every model call (about 13.6k tokens of MCP and 9.9k of skill list in a measured long session). Turn off what a session does not need.

## Done at workspace level (`.claude/settings.json`)

- `enabledPlugins`: `neon-postgres@neon` (id checked in `~/.claude/plugins/installed_plugins.json`, 2026-12-06) and `engineering@knowledge-work-plugins` are set to `false` (this workspace uses neither). The `engineering` and `neon` skills shown in Claude desktop may come from organisation plugins of the claude.ai account, which this file cannot turn off: turn them off in the desktop app's plugin settings if they still appear. The skills and agents of the workspace itself are unchanged.
- `includeGitInstructions: false` (2026-12-08): drops Claude Code's built-in commit/PR instructions; the workspace has its own (`git-conventions`, `L-001`, `L-006`, `L-007`).
- `skillOverrides` (2026-12-08): hides skills this workspace does not use from the skill list sent every turn, for every clone of the repo. `off` = hidden; `user-invocable-only` = hidden from the model, still runnable as `/name`; `name-only` = listed without description. Covers the claude.ai `engineering` plugin skills (it still loads when synced from the account, and `enabledPlugins` cannot stop that), TWG skills except `twg` and `twg-jira` (Jira flow), document-format and setup skills, and rarely used workspace skills. To use a hidden skill again, remove its line. Keys follow the names shown in the skill list; a wrong key is ignored.
- Cannot be set from the repo (only per account or machine): the claude.ai connectors handed in by the desktop app (Drive, Sheets, Docs, Claude Docs, Chrome, computer-use), `syncClaudeAiPlugins` (read only from user or local settings), and the 8 `plugin:engineering:*` MCP servers. See "For you to do".
- Atlassian is kept: the Jira flow (`jira-task`) needs it. `Test-ClaudeSettings.ps1` fails if it gets disabled.
- Not set: `env.ENABLE_CLAUDEAI_MCP_SERVERS=false`. It would turn off all claude.ai connectors, Atlassian included.

Unverified: the plugin keys use the documented form `<plugin>@<marketplace>`. The marketplace parts (`claude-plugins-official`, `knowledge-work-plugins`) are not readable from inside the workspace. Check them once with `/plugin` (installed list) and correct the keys in `.claude/settings.json` if they differ; a wrong key is ignored, so nothing breaks, but the plugin then stays loaded.

## For you to do (account level, not changed by the workspace)

1. In Claude desktop or at claude.ai, Settings, Connectors: disconnect or disable what you do not use here: Google Drive, Google Sheets, Google Docs, Claude Docs, Chrome, computer-use. Enable them per session only when a task needs them.
2. Keep Atlassian enabled only for Jira tasks; disable it for plan or docs work.
3. Check the effect: start a new session and compare the first turn's `cache_creation` tokens before and after (`ai/tools/Get-TokenReport.ps1` once Phase 0 is done).

## Habits that save the most (plan 082, Phases 7 and 8)

- Do not paste or print full build/test logs, diffs or screenshots; read a summary and open the log file for the lines you need (`ai/rules/build-test.md`).
- Run each phase of a long plan in a fresh session; the coordinator keeps only the plan and a short progress file (`ai/rules/agent-usage.md`).
