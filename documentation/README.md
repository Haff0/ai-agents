# Tài liệu AI-Tool-Management (HRM)

> Điểm bắt đầu của `documentation/`. Hiện thư mục này chỉ giữ phần bài học rút ra từ lỗi của agent. Tài liệu chi tiết của hệ thống (tổng quan, kiến trúc, API, vận hành, bảo mật, plan, nhật ký task...) đã bị xoá ngày 2026-11-18 và chưa được viết lại. Trang này chỉ chỉ đường; nội dung nằm ở các file được liên kết.

## Bắt đầu ở đây

- Tôi vừa bị agent làm sai và muốn biết quy tắc đã rút ra → [Lessons](lessons/LESSONS.md)
- Tôi muốn xem agent đã sai những gì, theo thời gian → [Nhật ký chỉnh sửa](lessons/corrections.log.md)
- Tôi muốn biết hệ thống làm gì, chạy thế nào, hoặc cần tài liệu kỹ thuật → hiện chưa có tài liệu; đọc mã nguồn trong `src/` và `web/`, hoặc xem [Tài liệu còn thiếu](#tài-liệu-còn-thiếu).

## Bản đồ thư mục

| Thư mục | Trả lời câu hỏi | Nội dung chính |
|---|---|---|
| [lessons/](lessons/LESSONS.md) | Agent từng sai gì, đã rút ra quy tắc nào? | `LESSONS.md` (quy tắc đang áp dụng, hiện trống), `corrections.log.md` (log append-only), `archive.md` (bản lưu, hiện trống) |

## Tài liệu còn thiếu

Các thư mục sau từng tồn tại và đã bị xoá. Các file ngoài `documentation/` (`CLAUDE.md`, `AGENTS.md`, `ai/`, các skill `plan-task`, `jira-task`) vẫn trỏ tới chúng, nên đường dẫn đó hiện không còn:

- `plans/`, `plan-tasks/`: plan và nhật ký task theo plan.
- `overview/`, `getting-started/`, `architecture/`, `api/`: tổng quan, hướng dẫn chạy, kiến trúc, API contract.
- `ai-execution/`, `security/`, `integrations/`, `operations/`, `testing/`: điều phối AI, bảo mật, tích hợp, vận hành, nghiệm thu.
- `knowledge/`, `learning/`, `archive/`, `temp/`, `local-deployment/`: kiến thức, ghi chú học, lưu trữ, nháp.

Khi viết lại một nhóm, tạo thư mục tương ứng và thêm một dòng vào bảng "Bản đồ thư mục" ở trên.

## Trạng thái tài liệu

- Owner: Chưa xác minh
- Cập nhật: 2026-11-18 (xoá toàn bộ tài liệu chi tiết, chỉ giữ `lessons/`)
- Phạm vi: trang này là chỉ mục; mô tả lấy từ trạng thái thực tế của thư mục, không đối chiếu với code.
- Khi thêm hoặc đổi chỗ một tài liệu: sửa dòng tương ứng ở đây cùng lúc. Quy trình viết docs: skill `docs-author` (`ai/skills/docs-author/SKILL.md`).
