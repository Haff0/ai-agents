# Rule: read `<docs-dir>/` selectively

> Paths in angle brackets such as `<docs-dir>`, `<plans-dir>` and `<lessons-dir>` are project settings; resolve them from [ai/project.json](../project.json).

`<docs-dir>/` is large (plan-tasks alone is ~10 MB). Do not scan it.

- Start from `<docs-dir>/README.md` (index by question), then open only the file the task needs.
- Prefer Grep with a `glob` and a narrow subfolder over reading files to find something. Read big files with `offset`/`limit`.
- Do not read `<plans-dir>/done-verified/`, `<docs-dir>/temp/`, `<docs-dir>/archive/` or `<lessons-dir>/archive.md` unless the user asks; they are denied in `.claude/settings.json`. To read one on request, ask the user to lift the deny rule.
- Do not cat or Get-Content a documentation wildcard, and do not Grep the whole `<docs-dir>/` tree without a filter.
- Enforced by `ai/hooks/doc-read-guard.ps1` (blocks files over 40 KB read whole, unfiltered Grep on docs roots, wildcard dumps). When it blocks, narrow the request instead of working around it.
- For broad "where is X documented" questions, use the `Explore` subagent so only its conclusion enters the main context.
