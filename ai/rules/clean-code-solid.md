# Quy tắc: code ngắn gọn, dễ đọc

Áp dụng cho code mới hoặc sửa. Nguyên tắc chung (SOLID, đặt tên, xử lý lỗi) model đã biết, không nhắc lại; file này chỉ giữ những điểm riêng của workspace. Cú pháp và đặt tên: skill coding-standards của project nếu có (`projectSkillsDir` trong `ai/project.json`).

- Bắt chước 2-3 file cùng loại trong repo; dùng lại helper, service, extension có sẵn.
- Không thêm tham số, option, lớp cơ sở "để sau này dùng". Chỉ tách interface khi có từ hai cài đặt thật hoặc cần để test/đổi hạ tầng (DB, HTTP, file, giờ hệ thống).
- Ngưỡng tách: hàm khoảng 20-30 dòng, tối đa 3-4 tham số, lồng `if`/`foreach` tối đa 2 cấp, constructor khoảng 5 dependency.
- Controller hoặc handler không chứa logic nghiệp vụ hay truy vấn; lớp `Domain` không tham chiếu `Infrastructure`.
- Trước khi commit, rà diff với `ai-project/skills/pr-comments/review-patterns.md` (mục Chung + mục của repo): đó là các lỗi reviewer và CodeRabbit đã bắt thật trên PR trước. Khớp dấu hiệu thì sửa ngay, đừng chờ PR.
- Chỉ refactor trong phạm vi đang chạm tới; thấy vấn đề lớn ở chỗ khác thì báo, không tự sửa.
