# Rule: read `<docs-dir>/` selectively

> Paths in angle brackets such as `<docs-dir>`, `<plans-dir>` and `<lessons-dir>` are project settings; resolve them from [ai/project.json](../project.json).

`<docs-dir>/` is large (plan-tasks alone is ~10 MB). Do not scan it.

- Start from `<docs-dir>/README.md` (index by question), then open only the file the task needs.
- Prefer Grep with a `glob` and a narrow subfolder over reading files to find something. Read big files with `offset`/`limit`.
- Do not read `<plans-dir>/done-verified/`, `<docs-dir>/temp/` or `<docs-dir>/archive/` unless the user asks; they are denied in `.claude/settings.json`. To read one on request, ask the user to lift the deny rule.
- `<lessons-dir>/archive.md` is not denied: the daily `daily-lessons-distill` routine and `AGENTS.md` let the AI read and update it. Outside that routine, still read it only when the task needs it (it holds retired rules, not active ones).
- Do not cat or Get-Content a documentation wildcard, and do not Grep the whole `<docs-dir>/` tree without a filter.
- Enforced by the `permissions.deny` list in `.claude/settings.json` (Read and cat-like commands) and by the hook `ai/hooks/doc-read-guard.ps1`, which Claude runs through `ai/hooks/pre-tool-hook.ps1`. The hook blocks Grep, Glob and shell search or read commands aimed at a folder closed by a `Read(./<docs-dir>/...)` deny rule (lifting the deny rule lifts the hook), files over 40 KB read whole, unfiltered Grep on docs roots, and wildcard dumps. It only checks the folder a search names, not a search that starts above a closed folder; do not rely on that gap. Other AIs have no hook, so they follow the points above themselves. Test: `ai/tools/tests/Test-DocReadGuard.ps1`.
- For broad "where is X documented" questions, use a narrow Grep. Delegating the search to an agent (`repo-explorer`) follows `ai/rules/agent-usage.md`.
