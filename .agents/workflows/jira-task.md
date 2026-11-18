# Jira Task Fast-Analysis Workflow

> Workflow này chỉ dành cho phân tích nhanh. Khi xử lý Jira task đầy đủ (research, sửa code, kiểm chứng) hoặc cần ghi log, dùng skill `.claude/skills/jira-task/SKILL.md` và ghi vào `documentation/jira-tasks/jt-<Membership|Ticketing|Stock>/<key>/log.md`. Phần "KHÔNG tự ý sửa code" bên dưới chỉ áp dụng cho chế độ phân tích nhanh.

Quy trình tối ưu hóa tốc độ để phân tích và làm rõ yêu cầu từ Jira task mà không can thiệp sâu vào code.

## 1. Thu thập thông tin (Max 1-2 phút)

- Chạy script lấy dữ liệu: `powershell -File get_jira_details.ps1 -IssueKey {TASK_KEY}`
- Chỉ đọc Description và Comments để nắm bắt bối cảnh.

## 2. Phân tích & Overview (Tập trung logic)

Dựa trên thông tin lấy được, đưa ra báo cáo nhanh:

- **Vấn đề cốt lõi (Core Issue):** Ghi rõ điều gì đang sai.
- **Kết quả mong đợi (Expectation):** Hệ thống nên chạy như thế nào.
- **Phạm vi ảnh hưởng (Scope):** Website, Mobile, hay API cụ thể nào.

## 3. Xác định vị trí liên quan (Quick Search)

- Sử dụng `grep_search` với các keyword quan trọng nhất để tìm các file liên quan (không cần đọc nội dung chi tiết từng file nếu không cần thiết).
- Mục tiêu: Chỉ ra "Vấn đề có thể nằm ở đâu" thay vì "Sửa như thế nào".

## 4. Làm rõ yêu cầu (Clarification)

Đặt câu hỏi ngay lập tức nếu:

- Yêu cầu mâu thuẫn giữa mô tả và comment.
- Thiếu thông tin về môi trường (UAT/Live).
- Cần confirm logic nghiệp vụ đặc thù.

## 5. Quy tắc nghiêm ngặt

- **KHÔNG** tự ý sửa code.
- **KHÔNG** tạo implementation plan chi tiết trừ khi được yêu cầu.
- **KHÔNG** đọc toàn bộ file code nếu chỉ cần hiểu logic chung.
- **ƯU TIÊN:** Tốc độ phản hồi và tính chính xác của tài liệu phân tích.
