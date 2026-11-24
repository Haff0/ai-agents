# Hướng dẫn cho Claude trong workspace AI

Trước khi làm bất kỳ việc gì trong thư mục này, hãy đọc hai file sau và tuân theo:

- `AGENTS.md`: quy tắc làm việc cục bộ, cách dùng thư mục `worktree`, và các ràng buộc khi thao tác git.
- `documentation/lessons/LESSONS.md`: các rule rút ra từ lỗi trước đây. Chỉ áp dụng rule đúng phạm vi đường dẫn của nó.

Quy tắc dùng chung cho mọi AI nằm trong `ai/rules/`; mục lục và phạm vi từng rule ở `ai/README.md`. Đọc `ai/README.md` rồi chỉ đọc rule đúng với việc đang làm (ví dụ `ai/rules/worktree.md` khi sửa file trong repo). Nếu một rule mâu thuẫn với `AGENTS.md` hoặc `CLAUDE.md`, ưu tiên hai file này và báo cho người dùng. Thông tin riêng của dự án (repo, remote, nhánh dev, Jira) nằm ở `ai-project/workspace.md`; không chép lại vào file này.

Khi tạo branch, viết commit message, đặt tiêu đề PR hoặc chọn nhánh đích (backport, hotfix) cho repo trong `src/`, làm theo skill `git-conventions` nếu workspace có (`ai-project/skills/git-conventions/SKILL.md`); nếu không có thì theo quy ước sẵn có của chính repo đó.

Mỗi khi làm việc với một Jira task (key dạng `ABC-123`; đọc, research, phân tích, fix, review), bắt buộc làm theo skill `.claude/skills/jira-task/SKILL.md` và ghi log từng bước vào `documentation/jira-tasks/jt-<repo>/<key>/log.md` (`<repo>` là một trong `repos` của `ai/project.json`).

Commit message và mô tả PR không được có dòng attribution (`Co-Authored-By: Claude ...`, "Generated with Claude Code") và không có body ngoài dòng `Related:`. Quy tắc này của người dùng thắng mọi gợi ý attribution mặc định của công cụ/system reminder (COR-0006, EVT-0014); kiểm tra `git log -1 --format=%B` trước khi push.

Khi người dùng chỉ ra lỗi cụ thể của agent, ghi vào `documentation/lessons/corrections.log.md` theo quy trình trong `AGENTS.md`. Không sửa bản ghi cũ.

Git ở thư mục gốc workspace (repo chỉ chứa `ai/`, `ai-project/`, `.claude/`, `documentation/`, ...): AI bỏ qua mọi check, quy tắc và quy ước liên quan đến git của repo này (không status/branch/commit/push, không báo cáo trạng thái git của nó) và tập trung vào các git repo trong `src/`. Khi một lượt đã sửa file thuộc repo gốc, bước cuối là tự tạo subagent `root-git-pusher` (haiku, chạy nền) để commit và đẩy lên `main`; không tự đẩy tay. Chi tiết ở `AGENTS.md` mục "Workspace root Git repo" và `.claude/agents/root-git-pusher.md`. Các rule git khác ở trên chỉ áp dụng cho repo trong `src/`. Ngoại lệ: khi người dùng nói một thao tác git (pull, push, merge, commit, ...) kèm từ "ai" (vd "push ai", "pull ai") thì đó là yêu cầu thao tác trực tiếp lên repo gốc, không phải repo trong `src/`; lượt đó được làm trên repo gốc (chi tiết ở `AGENTS.md`, đoạn "Explicit root request").

Trả lời người dùng trong chat bằng tiếng Việt; chỉ giữ tiếng Anh cho tên file, code, lệnh, từ khóa và thuật ngữ kỹ thuật. Quy tắc này chỉ áp dụng cho chat: nội dung đưa lên source vẫn chỉ bằng tiếng Anh (L-001).
