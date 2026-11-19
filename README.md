# AI workspace

A framework that wraps one or more separate projects and gives AI agents (Claude, Codex, Gemini, Cursor, OpenCode) the same rules, skills, hooks and docs for all of them.

## Layout

| Path | What it is | In this repo |
|---|---|---|
| `ai/` | Shared, project-neutral core: rules, hooks, skills, agent definitions, tools. Installed from the `ai-kit` repo (see `ai-project/kit-notes.md`). | Yes |
| `ai-project/` | Everything specific to the wrapped projects: profile, per-repo settings, project-only skills, docs layout. | Yes |
| `ai/project.json` | Names and folders the shared core resolves (`repos`, `reposDir`, docs paths). | Yes |
| `.claude/`, `.agents/`, `.cursor/`, `.opencode/`, `.github/`, `AGENTS.md`, `CLAUDE.md`, `GEMINI.md`, `.cursorrules` | Entry points per tool; they only point back to `ai/` and `ai-project/`. | Yes |
| `documentation/` | Shared docs and lessons ([index](documentation/README.md)). | Yes |
| `src/<repo>/` | The wrapped projects, each its own Git repository. | No (`/src/*` is ignored) |
| `worktree/` | Task checkouts, one folder per repo (`wt-<repo>`). | No |

## Add a project

1. Clone or create it as `src/<repo>` (own Git history).
2. Add `<repo>` to `repos` in `ai/project.json`.
3. Add its `devBranch` to `ai-project/repos.json` and a row to `ai-project/workspace.md`.
4. Put project-only skills in `ai-project/skills/` and run `pwsh ai/tools/Sync-SkillRedirects.ps1`.

## Rules of the setup

- Nothing in `ai/` or in the entry files may hard-code a project name, remote, branch or absolute path; use `ai/project.json` and `ai-project/`.
- Scripts find the workspace root from their own location (or `git rev-parse --show-toplevel`), never from a fixed path.
- Read `AGENTS.md` and `CLAUDE.md` first; they list the rules every agent must follow.
