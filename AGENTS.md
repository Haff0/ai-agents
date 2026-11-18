# Local Agent Rules

- This repo (`AI-Tool-Management`) is itself a Git root; the paths below are relative to wherever the current checkout lives. Always confirm the real location with `git rev-parse --show-toplevel` instead of assuming a fixed path.
- In the older multi-repo workspace layout (a parent `Claude` folder that is not a Git repo), the Git roots are `Membership` (code: `BoApi`), `Ticketing` (code: `BoApi`), `Stock` (code: `BoApi`), `AI-Tool-Management`, and `Test\PostmanTest\PostmanPlaywrightRunner`. `Test` holds test/Postman files but is not a Git repo.
- Task checkouts live in `worktree\wt-<Repo>\<name>` of that workspace (`wt-Membership`, `wt-Ticketing`, `wt-Stock`, `wt-AI-Tool`). Create new checkouts in the subfolder of the repo they belong to with `git worktree add`; never leave one in `.claude\worktrees\` (the default location of the `EnterWorktree` tool). When a session requires `EnterWorktree`, create the checkout first and enter it with `path` (see `ai/rules/worktree.md`). Verify their Git root and remote before use; the presence of `.git` alone does not prove a checkout is usable.
- Follow `ai/rules/worktree.md` to choose the checkout and Git permissions before changing files; it defines the worktree requirement, and the project policy it points to (`ai-project/worktree-policy.md`) holds the checkout layout, branch names and the standing rule that everything under `documentation/` is always written on `main` and always committed and pushed to `origin/main` in the same task (never left only in a worktree or unpushed).
- Before code work, confirm the target path with `Test-Path`; run `git -C <repo> rev-parse --show-toplevel` and `git -C <repo> status --short`. Preserve unrelated changes.
- In PowerShell, assign paths to variables (or use `$()`) before passing them to native tools like `rg`; never pass raw `(Join-Path ...)`. Search only directories confirmed with `Test-Path`.
- Wrap piped `foreach` output in `@(...)` or assign it to a variable first.
- If optional discovery finds no repo or matches, correct the path or query and continue. Stop for blocking errors or explicit user instructions.
- End with one short error line stating the error, impact, and whether workspace state changed.

# Repository instructions

Do not use subagents unless the user explicitly requests their use. The same limit applies to calling another AI CLI (Claude, Codex, Gemini); how to do it is in `ai/rules/agent-usage.md`. When the user explicitly asks Codex (or another AI that reads this file) to consult Claude, the only way is `pwsh -NoProfile -File ai/tools/ask-ai.ps1 -Target claude -PromptFile <file>`; do not start `claude` by hand. It is read-only, and a call made from inside such a call is refused (`AI_CALL_DEPTH`). Standing exception (user-authorized): running `ai/tools/plan-groups.py` at plan handover is delegated to a subagent that returns only the script output (see `ai/rules/plan-groups.md`).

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

# Thiết lập AI dùng chung

- Toàn bộ quy tắc và hook dùng chung cho mọi AI nằm ở thư mục `ai/`. Đọc `ai/README.md` và mọi file trong `ai/rules/` (gồm định dạng C# bằng CSharpier và quy tắc worktree) trước khi làm việc. Không chép quy tắc vào các file điểm vào của từng AI. `ai/` được cài từ repo `ai-kit` (xem `ai-project/kit-notes.md`): đổi nội dung dùng chung ở kit rồi cập nhật bằng `Install-AiKit.ps1`, đừng sửa lâu dài trực tiếp trong `ai/`.
