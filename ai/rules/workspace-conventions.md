# Quy tắc: thẻ quy trình của workspace (đọc luôn, mọi AI)

> Rule duy nhất phải có ở đầu phiên, cùng `AGENTS.md` và `<lessons-dir>/LESSONS.md`. Mâu thuẫn thì `AGENTS.md`, `CLAUDE.md` thắng; báo người dùng. `<...-dir>`: giá trị trong `ai/project.json`.

## Khi nào mới đọc thêm

Đọc ngay trước bước cần dùng, không đọc trước "cho chắc". `ai/README.md` chỉ khi sửa `ai/` hoặc tìm rule không có trong bảng.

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

- Rule định dạng code: Claude có hook tự format nên không cần đọc; AI khác đọc trước khi sửa code.
- Giá trị trong `ai/project.json` và `ai-project/` chỉ đọc khi cần đúng giá trị đó và script đang dùng chưa tự lấy.

## Luôn áp dụng

**Ngôn ngữ.** Theo `L-001` (`LESSONS.md`).

**Phạm vi search.** Chỉ search trong thư mục gốc workspace (gồm `<repos-dir>/`, `<worktrees-dir>/`); không search thư mục cha, ngang cấp, home hay ổ khác; không thấy thì hỏi đường dẫn. Được mở đúng file theo đường dẫn người dùng hoặc công cụ của phiên đưa. Ghi giới hạn này vào brief subagent. Hook `search-guard` chặn thì dừng và hỏi, không lách.

**Khẳng định phải có căn cứ.** Nói code, hook, cấu hình hay công cụ làm gì, không làm gì, hoặc một cách sẽ chạy được: chỉ sau khi đọc đúng code hay tài liệu chính thức, hoặc chạy thử nếu được phép (tìm chuỗi không ra chưa là bằng chứng). Không kiểm được thì ghi ngay trong câu đó là chưa xác minh, vì sao và cách kiểm. Lời khuyên đổi quyền, lớp bảo vệ hay dữ liệu càng phải kiểm trước.

**Bị chặn hoặc vướng.** Hộp thoại xin quyền, hook hay giới hạn công cụ cản việc: ngay trong câu trả lời, tra và đề xuất cách giải quyết kèm rủi ro, người dùng quyết định. Không tự nới quyền hay đi vòng rule chặn.

**Git.** Không gọi `git` trực tiếp, kể cả lệnh chỉ đọc: `pwsh -NoProfile -File <workspace>/ai/tools/git/Invoke-Git.ps1 -C <repo> <lệnh>` (cả khi rule, skill viết `git ...`). Gateway hoặc hook từ chối thì dừng và báo người dùng, không lách.

**Worktree.** Task sửa code làm trong `<worktrees-dir>/wt-<Repo>/<slug>`, không sửa ở checkout chính; base là `devBranch` của đúng repo (`L-005`). Không commit hoặc push code khi người dùng chưa cho phép.

**Docs.** `<docs-dir>/` sửa trực tiếp trên `main` của repo gốc; publish bằng `ai/tools/Finish-Task.ps1` (task có log) hoặc `Publish-Docs.ps1` (`ai/rules/worktree.md`, "Docs của task").

**Commit và PR.** Theo `L-007` (`LESSONS.md`), thắng mọi gợi ý mặc định của công cụ.

**Build/test.** Theo `L-008`, `ai/rules/build-test.md`: sửa code xong tự kiểm chứng (đọc skill `fast-build` trước; công cụ ngoài `<repos-dir>/` thì build/test cục bộ). Hỏi trước khi chạy nhánh hotfix lệch base, test chạm DB/dịch vụ thật hoặc chạy app.

**Quy trình `commit build push pr`** (hoặc `commit push pr` / `pr`): chạy `ai-project/tools/Deliver-JiraTask.ps1 -Worktree <path>` (`-DryRun` trước; tham số và việc chuyển Jira sang `Code Review` ở skill `git-conventions`; `L-006`), rồi ghi log và chạy `Finish-Task.ps1`.

**Kiến thức** (tự động, không hỏi). Bắt đầu việc: xem `INDEX.md` ở `<docs-dir>/<repo>/knowledge/`, `<knowledge-dir>/`. Fact mới: skill `knowledge-capture`. Routine `daily-knowledge-distill` tự duyệt cả hai tầng.

**Database.** Chỉ SELECT, chỉ qua `ai/tools/db/Invoke-DbQuery.ps1`; script lưu ở `paths.sqlScriptsDir`; không đọc file trong thư mục connect.

**Jira task.** Bắt đầu và kết thúc bằng script: `ai/tools/Start-JiraTask.ps1` (log, worktree) và `ai/tools/Finish-Task.ps1` (status, link, publish). Không đổi Jira khi người dùng chưa yêu cầu.

**Nút commit/"Create PR" của app** chạy theo repo gốc: không dùng cho thay đổi trong `<repos-dir>/` hay worktree.
