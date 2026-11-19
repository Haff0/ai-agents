# Chính sách worktree của project AI-Tool-Management

> Bổ sung cho [ai/rules/worktree.md](../ai/rules/worktree.md) (quy tắc chung của kit). File này chỉ chứa phần riêng của project; đường dẫn của nó nằm ở khoá `worktreePolicy` trong [ai/project.json](../ai/project.json). Paths in angle brackets resolve from that file.

## Vị trí

- `<worktrees-dir>\wt-<Repo>\<slug>` (`<worktrees-dir>` = `worktree`). `<Repo>` là một trong `project` và `repos` của `ai/project.json`; repo chính của project dùng `wt-AI-Tool`.
- `<slug>` là tên task dạng kebab-case: `plan-049-system-resource-monitoring`, `ys-12474-filter-by-date`.
- Trong repo AI-Tool, `worktree/` đã có trong `.gitignore` — không được commit thư mục này.
- Routine dọn dẹp `.claude/routines/cleanup-worktree-weekday` chỉ quét `<worktrees-dir>`, không quét `.claude\worktrees\`.

## Tên nhánh và base branch

- Nhánh của plan: `plan/<NNN>-<slug>` (ví dụ `plan/049-system-resource-monitoring`).
- Nhánh của Jira task: theo skill `git-conventions` của project (`<type>/<KEY>-<Short-description>`).
- Base branch: `main` cho AI-Tool, `dev` cho các repo anh em trong `repos`. Khi tạo worktree cho plan, `<base>` là `main` cục bộ nếu nó chứa tài liệu plan cần dùng, ngược lại `origin/main`.

## Phiên nền bắt buộc `EnterWorktree`

Ví dụ lệnh tạo checkout: `git worktree add worktree\wt-AI-Tool\<slug> -b plan/<NNN>-<slug> <base>`, rồi vào bằng `EnterWorktree` với `path`.

Lỡ tạo ở `.claude\worktrees\`: `ExitWorktree` với `keep`, rồi `git worktree move <cũ> worktree\wt-AI-Tool\<slug>` từ checkout chính (không di chuyển được thư mục đang là thư mục làm việc).

## Quy tắc thường trực: mọi thứ trong `<docs-dir>/` luôn nằm trên `main` và luôn được push

Mọi file thuộc `<docs-dir>/` được làm trực tiếp ở checkout chính trên `main`, rồi **commit và push lên `origin/main` trong cùng task**. Không đặt tài liệu trong worktree/nhánh riêng, không để tài liệu chỉ tồn tại cục bộ hoặc chưa commit khi kết thúc task. Người dùng đã cho phép thường trực việc sửa, stage, commit và push này; không hỏi lại và không tạo worktree chỉ để sửa các tài liệu này.

- Phạm vi: toàn bộ `<docs-dir>/`, gồm `<plans-dir>/` (plan, overview, index, template), `<plan-tasks-dir>/`, `<jira-tasks-dir>/` (log, research, evidence, tracking), `<diagram-dir>/`, `<handoff-dir>/`, `<lessons-dir>/`, `<learning-dir>/` và mọi thư mục con khác (kể cả bản nháp, ghi chú, tài liệu triển khai cục bộ). Việc cập nhật rule/skill/workflow để duy trì quy tắc này cũng thuộc phạm vi. Mọi skill tạo hoặc sửa file trong `<docs-dir>/` đều phải tuân theo mục này.
- Ngoài phạm vi (vẫn dùng worktree riêng): code, test, script, cấu hình runtime/deploy, migration. Các file này không trở thành tài liệu chỉ vì được nhắc trong tài liệu. Task có cả hai loại thì tách: phần `<docs-dir>/` đi theo mục này, phần còn lại ở worktree.
- Trước khi sửa, kiểm tra đường dẫn (`Test-Path`), Git root (`rev-parse --show-toplevel`), remote (`remote -v`), nhánh (`branch --show-current`) và trạng thái (`status --short`). Chỉ dùng luồng trực tiếp khi checkout chính đang ở `main`; nếu đang ở nhánh khác và có thay đổi chưa commit, không tự đổi nhánh: báo người dùng.
- Đọc diff trước khi stage/commit; chỉ lấy file/hunk của task, giữ nguyên thay đổi có sẵn của người khác và không dùng `git add -A`.
- Có thể thay toàn bộ chuỗi kiểm tra, stage, commit, fetch, rebase, push và ghi log bên dưới bằng một lệnh: `pwsh ai/tools/Publish-Docs.ps1 -Paths <file...> -Message <msg> [-LogFile <log.md>]` (không dùng `-Force`, từ chối khi sai nhánh hoặc có commit chưa push chứa file ngoài `<docs-dir>/`).
- Commit xong thì push: `git -C <git-root> push origin main`. Trước khi push, chạy `git -C <git-root> fetch origin` và `git log origin/main..main --stat`; nếu `origin/main` đã đi trước thì `pull --rebase` trước. Không `--force`. Nếu các commit chưa push (kể cả của phiên khác) có chứa thay đổi ngoài phạm vi ở trên (ví dụ code), không push cả cụm: báo người dùng. Push lỗi thì ghi nguyên văn lỗi vào log và báo, không nói là đã push.
- Nếu tài liệu lỡ được làm trong nhánh/worktree riêng (ví dụ phiên nền bị chặn sửa ở checkout chính), chỉ dùng nó làm đường chuyển: tách phần `<docs-dir>/`, đưa về `main` (merge/cherry-pick, giữ nguyên thay đổi chưa commit ở checkout chính), push, rồi dọn worktree, tất cả trong cùng task. Không nhánh có code nào được merge nguyên khối chỉ vì nó chứa tài liệu.
- Trong log của task, ghi checkout, nhánh `main`, hash commit và kết quả push thực tế. Chưa push được thì ghi rõ lý do ở mục "chưa xong", không đánh dấu task hoàn tất.
