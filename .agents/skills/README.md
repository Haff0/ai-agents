# Skills

Mỗi skill là một thư mục `<tên>/SKILL.md` (frontmatter `name`, `description`). Chia theo **vị trí (role)** và **tính năng**.

| Skill | Loại | Role | Dùng khi |
|-------|------|------|----------|
| [`eng-director`](eng-director/SKILL.md) | vị trí | engineering-director, integrator | Cắt plan thành work package, gán role/tier, tích hợp |
| [`plan-author`](plan-author/SKILL.md) | vị trí | planner | Viết/cập nhật plan trong `documentation/plans/` |
| [`docs-author`](docs-author/SKILL.md) | vị trí | docs author | Viết/tái cấu trúc tài liệu theo câu hỏi người đọc, dựng index docs |
| [`complexity-triage`](complexity-triage/SKILL.md) | tính năng (plan 002) | triage | Đánh giá nhanh độ phức tạp, trả JSON |
| [`work-package-executor`](work-package-executor/SKILL.md) | vị trí | implementer | Làm đúng một work package, ghi output contract |
| [`package-reviewer`](package-reviewer/SKILL.md) | vị trí | reviewer | Review độc lập kết quả package |

## Nạp skill
- **Claude Code:** thư mục này được khai báo cho dự án bằng `.claude/skills` (symlink hoặc copy) — hoặc chỉ định đường dẫn trong prompt của runner.
- **Codex/Gemini CLI:** runner đưa nội dung `SKILL.md` của role vào đầu prompt (`AiCliRequest.Prompt`).

Mọi skill tuân thủ [`director/output-contract.md`](../../director/output-contract.md).
