# Hướng dẫn cho Claude trong workspace `Claude`

Trước khi làm bất kỳ việc gì trong thư mục này, hãy đọc hai file sau và tuân theo:

- `AGENTS.md`: quy tắc làm việc cục bộ, cách dùng thư mục `worktree`, và các ràng buộc khi thao tác git.
- `documentation/lessons/LESSONS.md`: các rule rút ra từ lỗi trước đây. Chỉ áp dụng rule đúng phạm vi đường dẫn của nó.

Mỗi khi làm việc với một Jira task (key như YT-2597, DEP-308; đọc, research, phân tích, fix, review), bắt buộc làm theo skill `ai/skills/jira-task/SKILL.md` và ghi log từng bước vào `documentation/jira-tasks/jt-<Membership|Ticketing|Stock>/<key>/log.md`.

Mỗi khi làm việc với một plan trong `documentation/plans/` (số/tên plan hoặc phase; đọc, research, triển khai, review), bắt buộc làm theo skill `ai/skills/plan-task/SKILL.md` (quy trình chung ở `ai/skills/task-workflow/SKILL.md`) và ghi log từng bước vào `documentation/plan-tasks/<plan-id>/log.md`.

Mọi skill (`SKILL.md`) phải được viết bằng tiếng Anh.

Khi người dùng chỉ ra lỗi cụ thể của agent, ghi vào `documentation/lessons/corrections.log.md` theo quy trình trong `AGENTS.md`. Không sửa bản ghi cũ.

Không quét cả `documentation/`: tra `documentation/README.md` (chỉ mục theo câu hỏi) rồi chỉ mở đúng file cần; xem `ai/rules/docs-reading.md`.

Thiết lập AI dùng chung nằm ở `ai/`: đọc `ai/README.md` và tuân theo mọi file trong `ai/rules/` (gồm quy tắc chạy CSharpier sau khi sửa `.cs`). Hook của Claude ở `ai/hooks/`, đăng ký trong `.claude/settings.json`.
