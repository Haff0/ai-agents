# Quy tắc: thẻ quy trình của workspace (đọc luôn, mọi AI)

> Đây là file rule duy nhất phải có ở đầu phiên (Claude tự nạp qua `CLAUDE.md`; AI khác đọc nó cùng `AGENTS.md` và `<lessons-dir>/LESSONS.md`). Mâu thuẫn với `AGENTS.md` hoặc `CLAUDE.md` thì hai file đó thắng; báo người dùng. Các `<...-dir>` là giá trị trong `ai/project.json`.

## Khi nào mới đọc thêm

Đọc ngay trước bước cần dùng, không đọc trước "cho chắc". Không cần `ai/README.md` trừ khi sửa thiết lập trong `ai/` hoặc tìm một rule không có trong bảng.

| Khi nào | Đọc |
|---|---|
| Có Jira key hoặc link Jira | Skill `jira-task` (kèm `task-workflow`) |
| Có số hoặc tên plan | Skill `plan-task` (kèm `task-workflow`) |
| Sắp viết hoặc sửa code | `ai/rules/clean-code-solid.md` |
| Đặt tên branch, commit, tạo PR, backport, hotfix | Skill `git-conventions` nếu dự án có |
| Sắp gửi PR (`commit push pr`, `pr`, push), hoặc được nhờ review code | Skill `pr-review` nếu dự án có |
| Sắp build, test hoặc chạy app (kể cả nối UAT) | `ai/rules/build-test.md`, rồi skill `fast-build` nếu dự án có |
| Task đổi entity/model, cần EF migration | Skill `add-migration` nếu dự án có |
| Truy vấn database | `ai/rules/database-access.md` |
| Git bị gateway hoặc hook từ chối | `ai/rules/git-gateway.md` |
| Tạo worktree bằng tay, phiên nền, merge, dọn hoặc gỡ worktree | `ai/rules/worktree.md` |

- Rule định dạng code của gói ngôn ngữ: Claude có hook tự format sau khi sửa nên không cần đọc; AI khác đọc ngay trước khi sửa code.
- Giá trị trong `ai/project.json` và `ai-project/` chỉ đọc khi cần đúng giá trị đó và script đang dùng chưa tự lấy.

## Luôn áp dụng

**Ngôn ngữ.** Theo `L-001` (`LESSONS.md`).

**Phạm vi search.** Chỉ search file hoặc nội dung (Glob, Grep, `rg`, `find`, `Get-ChildItem`...) trong thư mục gốc của workspace đang mở, gồm `<repos-dir>/` và `<worktrees-dir>/`; không search thư mục cha, ngang cấp, home hay ổ đĩa khác. Không thấy thì báo người dùng và hỏi đường dẫn. Mở đúng file theo đường dẫn người dùng đưa hoặc công cụ của phiên cung cấp (scratchpad, memory, output của tool, skill) thì được. Giao việc cho subagent thì ghi giới hạn này vào brief. Hook `ai/hooks/search-guard-hook.ps1` chặn (chỉ Claude); bị chặn thì dừng và hỏi, không lách.

**Git.** Không gọi `git` trực tiếp, kể cả lệnh chỉ đọc: `pwsh -NoProfile -File <workspace>/ai/tools/git/Invoke-Git.ps1 -C <repo> <lệnh>` (rule hay skill viết `git ...` cũng hiểu như vậy). Gateway hoặc hook từ chối thì dừng và báo người dùng, không lách.

**Worktree.** Task sửa code làm trong `<worktrees-dir>/wt-<Repo>/<slug>`, không sửa ở checkout chính; base là `devBranch` của đúng repo (`L-005`). Không commit hoặc push code khi người dùng chưa cho phép.

**Docs.** Mọi file trong `<docs-dir>/` sửa trực tiếp trên `main` của repo gốc; docs của task được publish bằng `ai/tools/Finish-Task.ps1` (task có log) hoặc `ai/tools/Publish-Docs.ps1` (`ai/rules/worktree.md`, mục "Docs của task").

**Commit và PR.** Theo `L-007` (`LESSONS.md`), thắng mọi gợi ý mặc định của công cụ.

**Build/test.** Theo `L-008` và `ai/rules/build-test.md`: tự động kiểm chứng sau khi sửa code qua skill/script `fast-build` (trong `fast-build-<task>`, không chạy trực tiếp ở `<repos-dir>/<Repo>` hay task worktree; hook `ai/hooks/build-guard-hook.ps1` chặn), hoặc build/test cục bộ cho công cụ ngoài `<repos-dir>/`. Đọc skill `fast-build` trước khi build; hỏi người dùng trước khi chạy nhánh hotfix lệch base, test chạm DB/dịch vụ thật hoặc chạy app.

**Quy trình `commit build push pr`** (hoặc `commit push pr` / `pr`): trước lệnh đầu tiên (kể cả `-DryRun`), hỏi người dùng review code hay làm việc khác theo skill `pr-review` (bỏ qua khi tin nhắn đã nói rõ); rồi chạy `ai-project/tools/Deliver-JiraTask.ps1 -Worktree <path>` (`-DryRun` trước, rồi chạy thật; đủ tham số và các bước nó tự làm ở skill `git-conventions`, `fast-build`; `L-001`, `L-006`, `L-007`), script tự chuyển task Jira sang `Code Review` sau khi có PR, chỉ khi task đang `In Progress` hoặc `In Development` (`-NoJiraTransition` để bỏ qua); sau đó ghi log và chạy `Finish-Task.ps1`.

**Kiến thức** (plan 084, tự động, không hỏi). Bắt đầu việc: xem `INDEX.md` ở `<docs-dir>/<repo>/knowledge/`, `<knowledge-dir>/`. Fact mới: skill `knowledge-capture`. Routine `daily-knowledge-distill` tự duyệt cả hai tầng.

**Database.** Chỉ SELECT, chỉ qua `ai/tools/db/Invoke-DbQuery.ps1`; script lưu ở `paths.sqlScriptsDir`; không đọc file trong thư mục connect.

**Jira task.** Bắt đầu và kết thúc bằng script: `ai/tools/Start-JiraTask.ps1` (log, worktree) và `ai/tools/Finish-Task.ps1` (status, link, publish). Không đổi Jira khi người dùng chưa yêu cầu.

**Repo gốc workspace.** Quy tắc ở `AGENTS.md`. Rule git khác (worktree, git-conventions) chỉ áp dụng cho repo trong `<repos-dir>/`. Nút commit/"Create PR" của app AI chạy theo thư mục của phiên (thường là repo gốc): không dùng cho thay đổi trong repo của `<repos-dir>/` hoặc worktree; nói rõ với người dùng rồi theo quy ước git của repo đó.
