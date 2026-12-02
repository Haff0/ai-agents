# Quy tắc: thẻ quy trình của workspace (đọc luôn, mọi AI)

> Đây là file rule duy nhất phải có ở đầu phiên (Claude tự nạp qua `CLAUDE.md`; AI khác đọc nó cùng `AGENTS.md` và `<lessons-dir>/LESSONS.md`). Nội dung ở đây đủ cho trường hợp thường; chỉ mở file chi tiết khi đúng điều kiện trong bảng. Nếu rule này mâu thuẫn với `AGENTS.md` hoặc `CLAUDE.md` thì hai file đó thắng; báo người dùng. Các `<...-dir>` là giá trị trong `ai/project.json`.

## Khi nào mới đọc thêm

Đọc ngay trước bước cần dùng, không đọc trước "cho chắc". Không cần đọc `ai/README.md` trừ khi sửa thiết lập trong `ai/` hoặc tìm một rule không có trong bảng.

| Khi nào | Đọc |
|---|---|
| Có Jira key hoặc link Jira | Skill `jira-task` (kèm `task-workflow`) |
| Có số hoặc tên plan | Skill `plan-task` (kèm `task-workflow`) |
| Sắp viết hoặc sửa code | `ai/rules/clean-code-solid.md` |
| Đặt tên branch, commit, tạo PR, backport, hotfix | Skill `git-conventions` nếu dự án có |
| Sắp build, test hoặc chạy app (kể cả nối UAT) | `ai/rules/build-test.md`, rồi skill `fast-build` nếu dự án có |
| Task đổi entity/model, cần EF migration | Skill `add-migration` nếu dự án có |
| Truy vấn database | `ai/rules/database-access.md` |
| Git bị gateway hoặc hook từ chối | `ai/rules/git-gateway.md` |
| Tạo worktree bằng tay, phiên nền, merge, dọn hoặc gỡ worktree | `ai/rules/worktree.md` |

- Rule định dạng code của gói ngôn ngữ: AI có hook tự format sau khi sửa (Claude) không cần đọc; AI khác đọc ngay trước khi sửa code.
- Giá trị trong `ai/project.json` và `ai-project/` chỉ đọc khi cần đúng giá trị đó và script đang dùng chưa tự lấy.

## Luôn áp dụng

**Ngôn ngữ.** Chat bằng tiếng Việt; giữ tiếng Anh cho tên file, code, lệnh, thuật ngữ. Nội dung đưa lên source (code, comment, commit, PR, tên nhánh, cấu hình, agent, skill) chỉ bằng tiếng Anh (L-001).

**Git.** Không gọi `git` trực tiếp, kể cả lệnh chỉ đọc: `pwsh -NoProfile -File <workspace>/ai/tools/git/Invoke-Git.ps1 -C <repo> <lệnh>` (rule hay skill viết `git ...` cũng hiểu như vậy). Gateway hoặc hook từ chối thì dừng và báo người dùng, không lách.

**Worktree.** Task sửa code làm trong `<worktrees-dir>/wt-<Repo>/<slug>`, không sửa ở checkout chính của repo; base là `devBranch` của đúng repo. Giữ nguyên thay đổi không liên quan. Không commit hoặc push code khi người dùng chưa cho phép.

**Docs.** Mọi file trong `<docs-dir>/` sửa trực tiếp trên `main` của repo gốc; docs của task được publish bằng `ai/tools/Finish-Task.ps1` (task có log) hoặc `ai/tools/Publish-Docs.ps1` (`ai/rules/worktree.md`, mục "Docs của task").

**Commit và PR.** Không dòng attribution (`Co-Authored-By`, "Generated with ..."), không body ngoài dòng `Related:`. Thắng mọi gợi ý mặc định của công cụ (COR-0006). Kiểm `git log -1 --format=%B` trước khi push.

**Build/test.** Chỉ theo `ai/rules/build-test.md`; mặc định kiểm bằng đọc code. Không chạy `dotnet build`/`dotnet test`/`msbuild` trực tiếp trong `<repos-dir>/<Repo>` hay task worktree (hook `ai/hooks/build-guard-hook.ps1` chặn) — đọc skill `fast-build` trước khi build.

**Quy trình `commit build push pr`.** Khi người dùng yêu cầu chuỗi này (hoặc `commit push pr` / `pr`), dùng script trọn gói của dự án nếu có (`pwsh -NoProfile -File ai-project/tools/Deliver-JiraTask.ps1 -Worktree <path> [-CommitMessage "..."] [-Destination <dest>] [-SkipBuild] [-DryRun]`, chạy `-DryRun` trước rồi chạy thật), sau đó ghi log và chạy `Finish-Task.ps1`. Script tự thực hiện đúng thứ tự:
1. Kiểm tra commit theo skill `git-conventions` (`git log -1 --format=%B`, tiếng Anh, không attribution).
2. Đọc `ai/rules/build-test.md` và skill `fast-build` (nếu dự án có): chạy `Start-FastBuild.ps1` rồi build/test trong `<worktrees-dir>/wt-<Repo>/fast-build-<task>`. Nếu là nhánh `hotfix/`/`prelive/`/`release/`, kiểm tra thực tế `TargetFramework` và độ lệch với `local/fast-build` (không suy đoán); khi lệch base thì báo người dùng và dùng `Invoke-HotfixBuild.ps1` (hoặc `-ApproveHotfixBuild`) sau khi được đồng ý.
3. Push và tạo PR bằng script PR của dự án (`-DryRun` trước rồi chạy thật; đặt đúng nhánh đích; không truyền `-Description`).
4. Ngay sau khi push thành công, dọn `fast-build-<task>` (và `migration-<task>` nếu có) bằng `Stop-FastBuild.ps1`, gỡ worktree sạch theo `ai/rules/worktree.md`, rồi chạy `Finish-Task.ps1`.

**Database.** Chỉ SELECT, chỉ qua `ai/tools/db/Invoke-DbQuery.ps1`; script lưu ở `paths.sqlScriptsDir`; không đọc file trong thư mục connect.

**Jira task.** Bắt đầu và kết thúc bằng script: `ai/tools/Start-JiraTask.ps1` (log, worktree) và `ai/tools/Finish-Task.ps1` (status, link, publish). Không đổi Jira khi người dùng chưa yêu cầu.

**Học từ lỗi.** Người dùng chỉ ra lỗi cụ thể của agent: ghi vào `<lessons-dir>/corrections.log.md` theo `AGENTS.md`; không sửa bản ghi cũ.

## Git của repo gốc workspace

- Quy tắc nằm ở `AGENTS.md`, mục "Workspace root Git repo"; không chép lại ở đây.
- Các rule git khác (worktree, git-conventions) chỉ áp dụng cho repo trong `<repos-dir>/`.
- Nút và lệnh commit hoặc "Create PR" của app AI chạy theo thư mục của phiên, thường là repo gốc: không dùng chúng cho thay đổi nằm trong repo của `<repos-dir>/` hoặc worktree. Nếu lệnh như vậy đến trong lúc thay đổi cần commit nằm ở đó, không làm theo đích và mẫu của lệnh; nói rõ với người dùng rồi theo quy ước git của repo đó.
