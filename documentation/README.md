# Docs Index

Entry point of `documentation/` in this AI workspace. The workspace root is a Git repo that holds the shared AI setup (`ai/`, `ai-project/`, `.claude/`, ...) and this folder; the projects it wraps are separate Git repos under `src/<repo>` (see [ai-project/workspace.md](../ai-project/workspace.md)). Read the page for the question you have, then verify against live code before making behavior claims or proposing fixes.

## Start here

- What is this workspace and how do I add a project → [Workspace README](../README.md), [Workspace profile](../ai-project/workspace.md)
- How do the wrapped projects work (architecture snapshot) → [Current architecture](../ai-project/docs/current-architecture.md)
- What does the system do (features) → [Feature overview](feature/README.md)
- Flows and diagrams → [Diagram index](diagram/README.md)
- Planning a feature → [Plans](plans/README.md); task logs of plans → [Plan tasks](plan-tasks/README.md)
- Working on a Jira task → [Jira task logs](jira-tasks/README.md)
- How agents work and hand off tasks → [Agent workflow](ai-execution/README.md)
- Running locally → [Local deployment](local-deployment/README.md)
- Handling an incident or routine operation → [Runbook](runbook/README.md)
- What has the AI learned about a project or in general → project: `<repo>/knowledge/INDEX.md`; general: [knowledge/](../knowledge/README.md); what changed lately: `overview/knowledge-changelog.md` (design: [plan 084](ai-plans/084-knowledge-tiers.md))
- An agent made a mistake and I want the rule that came out of it → [Lessons](lessons/LESSONS.md) (workflow: [lessons/README.md](lessons/README.md))
- Writing a new page → [Document template](_template.md)

## Folder map

| Folder | Answers | Tracked in the workspace repo |
| --- | --- | --- |
| `lessons/` | What did agents get wrong and which rules followed? | Yes |
| `ai-execution/` | How does a task flow through the agents, and when are other AIs called? | Yes (`README.md` only) |
| `plans/`, `plan-tasks/`, `jira-tasks/`, `diagram/` | What to do next, what was done, how does a flow run? | Only each folder's `README.md`; the content is local to the person working |
| `feature/`, `runbook/`, `local-deployment/` | What does it do, how do I operate it, how do I run it? | Yes. These are the slots of the docs layout ([ai-project/docs-layout.md](../ai-project/docs-layout.md)); their current content describes AI-Tool-Management (HRM), a project that is no longer checked out here, so treat it as unverified and replace it per project |
| `<repo>/` (for example `membership/`), `overview/` | Business documentation and knowledge cards (`knowledge/`) of one wrapped project; `overview/` holds cross-repo knowledge and the knowledge changelog | Yes (plan 084) |

Content ignored by `.gitignore` is not on GitHub, so pages in this index link only to tracked files. If you need a link into ignored content, write the path as text, not as a link.

## Generated or personal files (not tracked)

`workspace-tree.md`, `tree-command.md`, `skills-index.md` (generated snapshots), `.obsidian/`, `.vscode/` and `*.code-workspace` are per-person editor state or generated output. They are ignored; regenerate them locally when needed.

## Conventions

- Documentation pages are Vietnamese; `SKILL.md` files are English.
- Project-specific facts (repo names, remotes, branches, Jira layout) live in `ai-project/`, not in these shared pages.
- When you add or move a page, update the matching row here in the same change. Method: skill `docs-author` (`ai/skills/docs-author/SKILL.md`); layout mapping: [ai-project/docs-layout.md](../ai-project/docs-layout.md).
