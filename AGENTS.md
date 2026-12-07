# Local Agent Rules

- This workspace root is itself a Git repo (remote `origin`, branch `main`) that tracks only the shared AI setup and docs (`ai/`, `ai-project/`, `.claude/`, `documentation/`, ...). The projects it wraps are separate Git repos under `reposDir` of `ai/project.json` (default `src/<repo>`); `.gitignore` excludes them, `worktree/` and local tooling folders. Resolve the real root with `git rev-parse --show-toplevel`; never assume a fixed path. Projects, remotes and dev branches: `ai-project/workspace.md`, `ai-project/repos.json`.
- Workspace này dùng chung cho nhiều dự án: không giả định tên dự án, ngôn ngữ, nhánh hay công cụ nào. Repo trong `src/` có thể chứa repo Git lồng bên trong; xác định git root đúng bằng `git -C <path> rev-parse --show-toplevel` cho thư mục đang sửa, và dùng quy ước của chính repo đó khi workspace không quy định.
- `worktree` (`worktreesDir` in `ai/project.json`) holds task checkouts, split per repo: `worktree\wt-<repo>\<name>` for each `<repo>` in `repos` of `ai/project.json`. Create new checkouts in the subfolder of their repo. Verify Git root and remote before use; the presence of `.git` alone does not prove a checkout is usable.
- Before code work, confirm the target path with `Test-Path`; run `git -C <repo> rev-parse --show-toplevel` and `git -C <repo> status --short`. Preserve unrelated changes. This applies to the repos under `src/`, not to the workspace root repo.
- In PowerShell, assign paths to variables (or use `$()`) before passing them to native tools like `rg`; never pass raw `(Join-Path ...)`. Search only directories confirmed with `Test-Path`. Wrap piped `foreach` output in `@(...)` or assign it to a variable first.
- If optional discovery finds no repo or matches, correct the path or query and continue. Stop for blocking errors or explicit user instructions. End with one short error line stating the error, impact, and whether workspace state changed.
- Shared rules for every AI live in `ai/rules/`; always read `ai/rules/workspace-conventions.md` (the workflow card), which says which other rule to read and when. `ai/README.md` is the full index, needed only when changing the setup in `ai/`. If a rule conflicts with this file or `CLAUDE.md`, this file wins; tell the user about the conflict.

# Workspace root Git repo

- Ignore Git checks, branch/worktree rules and Git conventions for the root repo itself: do not run `status`, `branch`, `commit` or `push` on it, do not report its Git state, do not let it block the task. All Git work targets the repos under `src/` (and their worktrees), which keep every rule in this file, `ai/rules/` and `git-conventions`.
- Files tracked by the root repo (`ai/`, `ai-project/`, `.claude/`, `.codex/`, `.github/`, `.cursor/`, `.opencode/`, `.agents/`, `documentation/`, `CLAUDE.md`, `AGENTS.md`, ...) are published by a script, not an agent. When a turn changed such files, run `pwsh -NoProfile -File ai/tools/Publish-RootRepo.ps1 [-Message "<one line, max 72 chars>"]` as the last step (standing permission from the user, for this script only; it commits and pushes to `main`, never forces, stops on conflict or secret-like files). It prints one JSON line; relay its `line` field to the user (`Root repo pushed: <subject>` or `Root repo push stopped: <reason>`). Never push root changes by hand. Task docs under `documentation/` are pushed by `Finish-Task.ps1` or `Publish-Docs.ps1` instead (`ai/rules/worktree.md`); run `Publish-RootRepo.ps1` afterwards only if other root files changed too. If it stops, tell the user in one line and do not fix the root repo's Git state unless asked.
- Explicit root request: a Git action (`pull`, `push`, `merge`, `commit`, `rebase`, `checkout`, `branch`, `status`, `fetch`, ...) combined with the word `ai` (for example "push ai") targets the workspace root repo, never a repo under `src/` or `worktree/`. For that request only, the ignore rule above is lifted: run it with `git -C <ws>` (`<ws>` from `git rev-parse --show-toplevel` at the workspace root) through the gateway. Same safety as the script: stay on `main`, no `--force`/`--no-verify`, no secret-like files, no attribution or body in commit messages; stop and report on conflict or failure. Without the word `ai`, Git actions target the repos under `src/`.

# Repository instructions

Subagents (the Agent tool, agents in `ai/agents/`) may be used freely whenever they help; no explicit user request needed. Calling other AI CLIs or providers (`ask-ai.ps1`, gateway, workers, orchestrator, `codex exec`, `claude -p`) still needs an explicit user request. Which agent for which job: `ai/rules/agent-usage.md`.

## Reporting subagent results

The user works only with the main AI and does not read subagent messages.

- When a subagent finishes successfully, send one line in this exact Markdown, with the agent's name in bold: `Subagent "**<agent name>**" done`. Send it as normal text, not in a code block. Never answer with only `.` or an empty message.
- If the user asked for the subagent's result (findings, an answer), give it after that line.
- If it failed or stopped, say so in one line with the reason: `Subagent "**<agent name>**" failed: <reason>`.
- Report each run once, even when the CLI delivers both a hand-back message and a completion notice.

# Tools

Lavish-axi with listening from UI

# Học từ chỉnh sửa

- Trước khi làm việc, đọc `documentation/lessons/LESSONS.md` của workspace và của repo đang thao tác (nếu có); chỉ áp dụng rule đúng phạm vi. Đường dẫn tương đối với thư mục chứa `AGENTS.md`.
- Người dùng chỉ ra lỗi cụ thể của agent: tra `documentation/lessons/corrections.log.md`, rồi thêm bản ghi vào bộ lessons sở hữu lỗi (workspace cho thao tác chung, repo cho lỗi riêng nếu bộ đó tồn tại). Log append-only: lỗi tái diễn hoặc đổi trạng thái thì thêm sự kiện tham chiếu COR cũ, không sửa bản ghi trước; trạng thái và số lần lặp lấy từ sự kiện mới nhất.
- Không ghi yêu cầu mới, đổi sở thích hay ngoại lệ được người dùng chấp thuận thành lỗi của agent. Yêu cầu hiện tại cho phép ngoại lệ rõ ràng thì làm theo và nêu ngoại lệ; xung đột chưa rõ thì hỏi.
- Tác vụ chắt lọc lessons hằng ngày được tự cập nhật `LESSONS.md` và `archive.md` không cần duyệt từng lần; chỉ nâng lỗi lặp ít nhất hai lần hoặc mức cao ngay lần đầu, không tạo rule từ mẫu hay suy đoán. Ngoài tác vụ này, đề xuất để người dùng duyệt trước.
- Không ghi credentials, tokens, mật khẩu hoặc dữ liệu cá nhân vào lessons.
