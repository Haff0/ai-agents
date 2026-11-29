# Local Agent Rules

- This workspace root is itself a Git repo (remote `origin`, branch `main`) that tracks only the shared AI setup and docs (`ai/`, `ai-project/`, `.claude/`, `documentation/`, ...). The projects it wraps are separate Git repos checked out under `reposDir` of `ai/project.json` (default `src/<repo>`), and `.gitignore` excludes them, `worktree/` and local tooling folders. Resolve the real root with `git rev-parse --show-toplevel`; never assume a fixed path. The list of projects, their remotes and dev branches is in `ai-project/workspace.md` and `ai-project/repos.json`.
- Workspace này dùng chung cho nhiều dự án: không giả định tên dự án, ngôn ngữ, nhánh hay công cụ nào. Mỗi repo trong `src/` có thể chứa thêm repo Git lồng bên trong; luôn xác định git root đúng bằng `git -C <path> rev-parse --show-toplevel` cho thư mục đang sửa, và dùng quy ước của chính repo đó khi workspace không quy định.
- `worktree` (`worktreesDir` in `ai/project.json`) holds task checkout directories, split per repo: `worktree\wt-<repo>\<name>` for each `<repo>` in `repos` of `ai/project.json`. Create new checkouts in the subfolder of the repo they belong to. Verify their Git root and remote before use; the presence of `.git` alone does not prove a checkout is usable.
- Before code work, confirm the target path with `Test-Path`; run `git -C <repo> rev-parse --show-toplevel` and `git -C <repo> status --short`. Preserve unrelated changes. This applies to the repos under `src/`, not to the workspace root repo (see "Workspace root Git repo" below).
- In PowerShell, assign paths to variables (or use `$()`) before passing them to native tools like `rg`; never pass raw `(Join-Path ...)`. Search only directories confirmed with `Test-Path`.
- Wrap piped `foreach` output in `@(...)` or assign it to a variable first.
- If optional discovery finds no repo or matches, correct the path or query and continue. Stop for blocking errors or explicit user instructions.
- End with one short error line stating the error, impact, and whether workspace state changed.
- Shared rules for every AI live in `ai/rules/`; always read `ai/rules/workspace-conventions.md` (the workflow card), which says which other rule to read and when. `ai/README.md` is the full index, needed only when changing the setup in `ai/`. If a rule conflicts with this file or `CLAUDE.md`, this file wins; tell the user about the conflict.

# Workspace root Git repo

- When working in this workspace, ignore Git checks, branch/worktree rules and Git conventions for the workspace root repo itself. Do not run `status`, `branch`, `commit` or `push` on it, do not report its Git state, and do not let it block or slow the task. Focus all Git work on the repos under `src/` (and their worktrees), which keep every rule in this file, `ai/rules/` and `git-conventions`.
- Changes to files tracked by the root repo (`ai/`, `ai-project/`, the per-CLI agent and skill folders such as `.claude/`, `.codex/`, `.github/`, `.cursor/`, `.opencode/`, `.agents/`, `documentation/`, entry files such as `CLAUDE.md` and `AGENTS.md`, ...) are published automatically: when a turn has changed such files, start the `root-git-pusher` agent (definition in `ai/agents/root-git-pusher.md`, generated for every CLI; lowest tier, in the background where the CLI supports it) as the last step, with the workspace root path in its prompt. It commits and pushes to `main` and reports one line to the main AI. When it finishes, report to the user as in "Reporting subagent results" (success: `Subagent "**root-git-pusher**" done`, no commit hash). Never do this by hand and never push root changes yourself (only exception: the docs scripts below). A CLI that cannot start agents does not push; it tells the user in one line that the root repo has pending changes.
- Exception: task docs under `documentation/` are committed and pushed to `main` by `ai/tools/Finish-Task.ps1` or `ai/tools/Publish-Docs.ps1` (standing permission, `ai/rules/worktree.md`, section "Docs của task"). After them, start `root-git-pusher` only if the turn also changed other root-repo files.
- Explicit root request: when the user's message combines a Git action (`pull`, `push`, `merge`, `commit`, `rebase`, `checkout`, `branch`, `status`, `fetch`, ...) with the word `ai` (for example "push ai", "pull ai", "merge ai"), the target is the workspace root repo (the shared AI setup), never a repo under `src/` or `worktree/`. For that request only, the "ignore the root repo" rule above is lifted: run the action on the root repo with `git -C <ws>` (resolve `<ws>` with `git rev-parse --show-toplevel` from the workspace root) and do not touch any `src/` repo. Apply the same safety as `root-git-pusher`: stay on `main`, no `--force`/`--no-verify`, no secret-like files, no attribution lines or body in commit messages; on conflict or failure stop and report. Without the word `ai`, Git actions keep targeting the repos under `src/` as before.
- If `root-git-pusher` reports it stopped (not on `main`, conflict, secret-like file, hook failure), tell the user in one line; do not fix the root repo's Git state yourself unless asked.

# Repository instructions

Do not use subagents unless the user explicitly requests their use. Exception (standing permission from the user): `root-git-pusher` as described in "Workspace root Git repo". Which agent for which job: `ai/rules/agent-usage.md`.

## Reporting subagent results

The user works only with the main AI and does not read subagent messages. This applies to every subagent.

- When a subagent finishes successfully, send one line in this exact Markdown, with the agent's name in bold: `Subagent "**<agent name>**" done` (for example `Subagent "**root-git-pusher**" done`). Send it as normal text, not in a code block, so the bold renders. Never answer with only `.` or an empty message.
- If the user asked for the subagent's result (findings, an answer), give it after that line.
- If it failed or stopped, say so in one line with the reason: `Subagent "**<agent name>**" failed: <reason>`.
- Report each run once, even when the CLI delivers both a hand-back message and a completion notice.

# Tools

Lavish-axi with listening from UI

# Học từ chỉnh sửa

- Trước khi làm việc, đọc `documentation/lessons/LESSONS.md` trong workspace và trong repo đang thao tác nếu có. Chỉ áp dụng rule đúng phạm vi. Đường dẫn trong chỉ dẫn này tương đối với thư mục chứa `AGENTS.md`.
- Khi người dùng chỉ ra lỗi cụ thể của agent, tra cứu mục liên quan trong `documentation/lessons/corrections.log.md` rồi thêm bản ghi vào bộ lessons sở hữu phạm vi lỗi: workspace cho thao tác chung, repo cho lỗi riêng của repo nếu bộ đó tồn tại.
- Log là append-only: lỗi tái diễn hoặc thay đổi trạng thái phải thêm sự kiện tham chiếu COR cũ; không sửa bản ghi trước. Trạng thái và số lần lặp hiện tại lấy từ sự kiện mới nhất của COR đó.
- Không ghi yêu cầu mới, thay đổi sở thích hoặc ngoại lệ được người dùng chấp thuận thành lỗi của agent.
- Tác vụ chắt lọc lessons hằng ngày được người dùng cho phép tự cập nhật `LESSONS.md` và `archive.md`, không cần duyệt từng lần. Chỉ nâng lỗi có bằng chứng đã lặp ít nhất hai lần hoặc mức cao ngay lần đầu; không tạo rule từ mẫu hay suy đoán. Ngoài tác vụ này, trình đề xuất để người dùng duyệt trước khi cập nhật.
- Nếu yêu cầu hiện tại cho phép ngoại lệ rõ ràng, làm theo yêu cầu và nêu ngoại lệ. Nếu xung đột chưa rõ, hỏi lại.
- Không ghi credentials, tokens, mật khẩu hoặc dữ liệu cá nhân vào lessons.
