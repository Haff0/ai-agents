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
| Người dùng gửi PR (hỏi trước: review, check comment hay việc khác), nhờ review code change hoặc check comment PR | Skill `pr-review`, `pr-comments` nếu dự án có |
| Sắp build, test hoặc chạy app (kể cả nối UAT) | `ai/rules/build-test.md`, rồi skill `fast-build` nếu dự án có |
| Task đổi entity/model, cần EF migration | Skill `add-migration` nếu dự án có |
| Truy vấn database | `ai/rules/database-access.md` |
| Git bị gateway hoặc hook từ chối | `ai/rules/git-gateway.md` |
| Tạo worktree bằng tay, phiên nền, merge, dọn hoặc gỡ worktree | `ai/rules/worktree.md` |

- Rule định dạng code của gói ngôn ngữ: Claude có hook tự format sau khi sửa nên không cần đọc; AI khác đọc ngay trước khi sửa code.
- Giá trị trong `ai/project.json` và `ai-project/` chỉ đọc khi cần đúng giá trị đó và script đang dùng chưa tự lấy.

## Luôn áp dụng

**Ngôn ngữ.** Theo `L-001` (`LESSONS.md`).

**Phạm vi search.** Chỉ search file hoặc nội dung trong thư mục gốc của workspace đang mở, gồm `<repos-dir>/` và `<worktrees-dir>/`; không search thư mục cha, ngang cấp, home hay ổ đĩa khác. Không thấy thì báo người dùng và hỏi đường dẫn. Mở đúng file theo đường dẫn người dùng đưa hoặc công cụ của phiên cung cấp (scratchpad, memory, output của tool, skill) thì được. Giao việc cho subagent thì ghi giới hạn này vào brief. Hook `ai/hooks/search-guard-hook.ps1` chặn (chỉ Claude); bị chặn thì dừng và hỏi, không lách.

**Khẳng định phải có căn cứ.** Trước khi nói code, hook, cấu hình hay công cụ làm gì, không làm gì hoặc một cách sẽ chạy được: đọc đúng code hoặc tài liệu chính thức, hoặc chạy thử nếu được phép; tìm chuỗi không ra chưa phải bằng chứng là không có. Còn kiểm được thì kiểm xong mới trả lời, không đưa phỏng đoán. Không kiểm được thì nói ngay trong câu đó là chưa xác minh, vì sao và cách kiểm; không viết như đã chắc. Lời khuyên làm đổi quyền, lớp bảo vệ hoặc dữ liệu càng phải kiểm trước.

**Bị chặn hoặc vướng.** Khi hộp thoại xin quyền, hook hay giới hạn công cụ cản người dùng hoặc việc đang làm: ngay trong câu trả lời, đề xuất cách giải quyết và chủ động tra cách làm, không chỉ báo "không được". Mỗi cách nêu rủi ro, người dùng quyết định. Đề xuất không phải là phép lách: không tự nới quyền hay đi vòng rule chặn.

**Git.** Không gọi `git` trực tiếp, kể cả lệnh chỉ đọc: `pwsh -NoProfile -File <workspace>/ai/tools/git/Invoke-Git.ps1 -C <repo> <lệnh>` (rule hay skill viết `git ...` cũng hiểu như vậy). Gateway hoặc hook từ chối thì dừng và báo người dùng, không lách.

**Worktree.** Task sửa code làm trong `<worktrees-dir>/wt-<Repo>/<slug>`, không sửa ở checkout chính; base là `devBranch` của đúng repo (`L-005`). Không commit hoặc push code khi người dùng chưa cho phép.

**Docs.** Mọi file trong `<docs-dir>/` sửa trực tiếp trên `main` của repo gốc; docs của task được publish bằng `ai/tools/Finish-Task.ps1` (task có log) hoặc `ai/tools/Publish-Docs.ps1` (`ai/rules/worktree.md`, mục "Docs của task").

**Commit và PR.** Theo `L-007` (`LESSONS.md`), thắng mọi gợi ý mặc định của công cụ.

**Build/test.** Theo `L-008` và `ai/rules/build-test.md`: tự động kiểm chứng sau khi sửa code qua skill `fast-build` (hook `build-guard` chặn build trực tiếp), hoặc build/test cục bộ cho công cụ ngoài `<repos-dir>/`. Đọc skill `fast-build` trước khi build; hỏi người dùng trước khi chạy nhánh hotfix lệch base, test chạm DB/dịch vụ thật hoặc chạy app.

**Quy trình `commit build push pr`** (hoặc `commit push pr` / `pr`): chạy `ai-project/tools/Deliver-JiraTask.ps1 -Worktree <path>` (`-DryRun` trước, rồi chạy thật; tham số, bước tự làm và chuyển Jira sang `Code Review` ở skill `git-conventions`; `L-006`), rồi ghi log và chạy `Finish-Task.ps1`.

**Kiến thức** (tự động, không hỏi). Bắt đầu việc: xem `INDEX.md` ở `<docs-dir>/<repo>/knowledge/`, `<knowledge-dir>/`. Fact mới: skill `knowledge-capture`. Routine `daily-knowledge-distill` tự duyệt cả hai tầng.

**Database.** Chỉ SELECT, chỉ qua `ai/tools/db/Invoke-DbQuery.ps1`; script lưu ở `paths.sqlScriptsDir`; không đọc file trong thư mục connect.

**Jira task.** Bắt đầu và kết thúc bằng script: `ai/tools/Start-JiraTask.ps1` (log, worktree) và `ai/tools/Finish-Task.ps1` (status, link, publish). Không đổi Jira khi người dùng chưa yêu cầu.

**Repo gốc workspace.** Quy tắc ở `AGENTS.md`; rule git khác chỉ cho repo trong `<repos-dir>/`. Nút commit/"Create PR" của app chạy theo repo gốc: không dùng cho thay đổi trong `<repos-dir>/` hoặc worktree, mà theo quy ước git của repo đó.
