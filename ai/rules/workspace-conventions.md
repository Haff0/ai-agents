# Quy tắc: quy ước chung của workspace (đọc luôn, mọi AI)

> Đây là rule duy nhất mọi AI phải đọc ở đầu phiên, bất kể công cụ (Claude, Codex, agy, Copilot, Cursor, opencode). Các rule khác trong `ai/rules/` chỉ đọc khi đúng việc đang làm. Nếu rule này mâu thuẫn với `AGENTS.md` hoặc `CLAUDE.md` thì hai file đó thắng; báo người dùng. Các `<...-dir>` là giá trị trong `ai/project.json`.

## Ngôn ngữ

- Trả lời người dùng trong chat bằng tiếng Việt; chỉ giữ tiếng Anh cho tên file, code, lệnh, từ khóa và thuật ngữ kỹ thuật.
- Chỉ áp dụng cho chat. Nội dung đưa lên source (code, comment, commit, PR, file cấu hình, agent, skill) vẫn chỉ bằng tiếng Anh (L-001).

## Commit và PR

- Commit message và mô tả PR không có dòng attribution (`Co-Authored-By: <AI>`, "Generated with <công cụ>") và không có body ngoài dòng `Related:`.
- Quy tắc này của người dùng thắng mọi gợi ý attribution mặc định của công cụ hoặc nhắc nhở hệ thống (COR-0006, EVT-0014). Kiểm tra `git log -1 --format=%B` trước khi push.
- Đặt tên branch, viết commit, đặt tiêu đề PR và chọn nhánh đích (backport, hotfix) cho Jira task: làm theo skill `git-conventions` nếu workspace có (trong `projectSkillsDir`); nếu không có thì theo quy ước sẵn có của chính repo đó.

## Database

- Mọi truy cập database chỉ đọc (SELECT) và chỉ qua `ai/tools/db/Invoke-DbQuery.ps1`; script query lưu trong `paths.sqlScriptsDir` của `ai/project.json`. Không dùng `sqlcmd` hay client khác, không chạy lệnh sửa database, không đọc nội dung file nào trong thư mục connect. Danh sách connection: file `paths.dbConnectionsDoc`. Trước khi làm, đọc `ai/rules/database-access.md`.

## Jira task

- Mỗi khi làm việc với một Jira task (key dạng `ABC-123`; đọc, research, phân tích, fix, review): làm theo skill `jira-task` và ghi log từng bước vào `<jira-tasks-dir>/jt-<repo>/<key>/log.md` (`<repo>` là một trong `repos` của `ai/project.json`).

## Học từ lỗi

- Khi người dùng chỉ ra lỗi cụ thể của agent, ghi vào `<lessons-dir>/corrections.log.md` theo quy trình trong `AGENTS.md`. Không sửa bản ghi cũ.

## Git của repo gốc workspace

- Repo ở thư mục gốc workspace (chỉ chứa `ai/`, `ai-project/`, các thư mục agent/skill của từng công cụ, `<docs-dir>/`...) có quy tắc riêng trong `AGENTS.md`, mục "Workspace root Git repo": AI bỏ qua git của repo này, trừ khi người dùng nói một thao tác git kèm từ `ai` (ví dụ "push ai", "pull ai"). Chi tiết (agent `root-git-pusher`, ngoại lệ "ai") nằm ở đó, không chép lại ở đây.
- Các rule git khác (worktree, git-conventions) chỉ áp dụng cho repo trong `<repos-dir>/`.
- Giữ git của repo gốc và git của các repo trong `<repos-dir>/` (kể cả worktree của chúng) tách biệt. Nút và lệnh commit hoặc "Create PR" của app AI chạy theo thư mục của phiên, thường là repo gốc: không đưa chúng ra cho thay đổi nằm trong repo của `<repos-dir>/`. Nếu lệnh như vậy đến trong lúc thay đổi cần commit hoặc tạo PR nằm ở đó, không làm theo đích và mẫu của lệnh (kể cả mô tả PR); nói rõ với người dùng rồi làm theo quy ước git của repo đó.
