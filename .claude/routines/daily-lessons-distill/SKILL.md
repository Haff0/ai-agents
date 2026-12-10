---
name: daily-lessons-distill
description: Mỗi ngày tổng hợp corrections.log.md thành các rule trong LESSONS.md (và archive.md) cho workspace Claude.
---

Làm việc trong thư mục gốc workspace (thư mục chứa `.claude/`; là một Git repo riêng chỉ theo dõi phần AI và tài liệu; các repo code là Git root riêng, xem AGENTS.md). Trả lời bằng tiếng Việt.

Mục tiêu: chắt lọc lessons hằng ngày. Người dùng đã cho phép tác vụ này tự cập nhật documentation/lessons/LESSONS.md, documentation/lessons/details.md và documentation/lessons/archive.md mà không cần duyệt từng lần (theo AGENTS.md). Không sửa file nào khác.

Các bước:
1. Đọc AGENTS.md, documentation/lessons/LESSONS.md, documentation/lessons/archive.md, documentation/lessons/corrections.log.md. Dùng Test-Path trước khi truy cập; nếu một file thiếu thì ghi nhận và tiếp tục với các file còn lại.
2. Log là append-only: trạng thái và số lần lặp hiện tại của mỗi COR lấy từ sự kiện MỚI NHẤT của COR đó. Không bao giờ sửa hay xóa bản ghi trong corrections.log.md.
3. Chỉ nâng một lỗi thành rule trong LESSONS.md khi có bằng chứng đã lặp ít nhất hai lần, hoặc mức độ cao ngay lần đầu. Không tạo rule từ mẫu hay suy đoán. Không ghi yêu cầu mới, thay đổi sở thích hoặc ngoại lệ do người dùng chấp thuận thành lỗi của agent.
4. Mỗi rule có hai phần theo mẫu trong documentation/lessons/README.md: một dòng trong LESSONS.md (`- **L-NNN** <glob>: <rule> (<COR nguồn>)`), và bản đầy đủ trong documentation/lessons/details.md: tiêu đề `## L-NNN · Tên`, các trường Rule (một câu mệnh lệnh kiểm chứng được), Vì sao, Áp dụng (glob tương đối thư mục gốc Claude/), Nguồn (COR-xxxx), Cưỡng chế (none, trừ khi có lint/test/CI đã triển khai và kiểm chứng kèm đường dẫn/link), Kiểm tra lần cuối (ngày hôm nay, YYYY-MM-DD). Đánh số L-NNN tiếp nối, không trùng.
5. Rule đã có: cập nhật 'Kiểm tra lần cuối' trong details.md khi còn đúng. Rule lỗi thời, đã được thay thế, hoặc không còn lặp thì chuyển sang archive.md kèm lý do và ngày. Giữ tối đa khoảng 50 rule trong LESSONS.md.
6. Khi chưa có rule nào có hiệu lực, giữ dòng 'Chưa có rule có hiệu lực.' và giữ nguyên khối ghi chú mẫu; khi đã có rule, bỏ dòng đó. Không bao giờ ghi credentials, token, mật khẩu hoặc dữ liệu cá nhân vào lessons.
7. Nếu không có gì đủ điều kiện, không sửa file nào.
8. Kết thúc bằng báo cáo ngắn: số COR đã xem xét, rule thêm/cập nhật/archive (kèm ID), hoặc 'không có thay đổi'. Nếu có lỗi, thêm đúng một dòng cuối nêu lỗi, tác động, và trạng thái workspace có thay đổi hay không.