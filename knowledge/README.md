# Kiến thức tổng quát

Kiến thức dùng được ở **dự án bất kỳ** (kỹ thuật, công cụ, pattern, bẫy hay gặp), rút ra từ các thread làm việc với AI. Kiến thức riêng của một dự án nằm ở `documentation/<repo>/knowledge/`, không ở đây. Thiết kế: [plan 084](../documentation/ai-plans/084-knowledge-tiers.md).

## Đọc

- Mở [INDEX.md](INDEX.md) (mỗi thẻ một dòng), rồi chỉ mở file chủ đề có thẻ liên quan. Không đọc cả thư mục.
- Thẻ là gợi ý đã kiểm chứng tại thời điểm ghi; khi mâu thuẫn với code hay doc chính thức hiện tại thì cái hiện tại thắng, và ghi lại qua inbox.

## Ghi (tự động, không chờ người duyệt)

- Agent ghi điều mới học được bằng `pwsh -NoProfile -File ai/tools/Add-Knowledge.ps1 -Tier general ...` (skill `knowledge-capture`). Script nối vào [inbox.md](inbox.md) và từ chối nội dung có secret, email, tên dự án hay tên repo.
- Routine `daily-knowledge-distill` (`ai-project/routines/daily-knowledge-distill/SKILL.md`) xác minh, gộp trùng, viết thẻ vào `<topic>.md`, sinh lại `INDEX.md` và publish. Không sửa tay `INDEX.md`.
- Người dùng review qua `documentation/overview/knowledge-changelog.md` và lịch sử git.

## Phép thử phân tầng

Bỏ hết tên riêng của dự án (repo, bảng, class, khách hàng) mà câu vẫn đúng và có ích thì thuộc đây. Ví dụ trong thẻ phải trung tính (`Order`, `Customer`), không chép code thật của dự án.

## Mẫu thẻ (trong `<topic>.md`)

```
## K-<topic>-NNN · Tiêu đề
- Điều cần biết: 1–3 câu, kiểm chứng được.
- Khi nào dùng: tình huống hoặc từ khóa.
- Bằng chứng: link doc chính thức, thí nghiệm tái lập được.
- Độ tin cậy: đã xác minh | suy luận | Cần xác minh lại
- Số lần gặp: N · Kiểm tra lần cuối: YYYY-MM-DD
```

Mỗi file chủ đề bắt đầu bằng `# <Tên chủ đề>`. Tên file là `<topic>.md` kebab-case (ví dụ `ef-core.md`, `git.md`, `debugging.md`).
