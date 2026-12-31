# Quy tắc: code ngắn gọn, dễ đọc

Áp dụng cho code mới hoặc sửa. Nguyên tắc chung (SOLID, đặt tên, xử lý lỗi) model đã biết, không nhắc lại; file này chỉ giữ những điểm riêng của workspace. Cú pháp và đặt tên: skill coding-standards của project nếu có (`projectSkillsDir` trong `ai/project.json`).

- Bắt chước 2-3 file cùng loại trong repo; dùng lại helper, service, extension có sẵn.
- Sửa một lỗi: trước khi báo xong, tìm mọi chỗ cùng logic. Chỗ trong phạm vi task thì sửa hết; chỗ còn lại nêu `path:line` và hỏi.
- Chủ động tổ chức cho phần sẽ mở rộng đã thấy rõ, không đợi nhắc: thứ chắc còn thêm hoặc lặp ở nhiều chỗ (ngôn ngữ chỉ là một ví dụ) thì gom một nơi ngay từ đầu để thêm mới dễ và ít sót. Đó là cách làm đúng phần được giao, không phải tính năng ngoài yêu cầu.
- Không thêm tham số, option, lớp cơ sở cho nhu cầu chỉ phỏng đoán. Chỉ tách interface khi có từ hai cài đặt thật hoặc cần để test/đổi hạ tầng (DB, HTTP, file, giờ hệ thống).
- Tách khi hàm làm hơn một việc, danh sách tham số hay dependency khó theo dõi, hoặc `if`/`foreach` lồng sâu làm khó đọc.
- Controller hoặc handler không chứa logic nghiệp vụ hay truy vấn; lớp `Domain` không tham chiếu `Infrastructure`.
- Trước khi commit, rà diff với `ai-project/skills/pr-comments/review-patterns.md` (mục Chung + mục của repo): đó là các lỗi reviewer và CodeRabbit đã bắt thật trên PR trước. Khớp dấu hiệu thì sửa ngay, đừng chờ PR.
- Chỉ refactor trong phạm vi đang chạm tới; thấy vấn đề lớn ở chỗ khác thì báo, không tự sửa.
