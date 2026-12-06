# Lessons

Bộ lessons của workspace `Claude`: ghi lỗi của agent, rút ra rule và lưu rule đã gỡ.

| File | Vai trò | Ai được sửa |
|---|---|---|
| [`LESSONS.md`](LESSONS.md) | Rule đang có hiệu lực (`L-001`, `L-002`...). Chỉ áp dụng rule đúng phạm vi đường dẫn của nó. | Tác vụ `daily-lessons-distill` (đã được ủy quyền, xem `AGENTS.md`); ngoài tác vụ này cần người dùng duyệt. |
| [`corrections.log.md`](corrections.log.md) | Log lỗi (`COR-xxxx`) và sự kiện (`EVT-xxxx`). **Append-only:** chỉ thêm vào cuối, không sửa bản ghi cũ. | Agent, khi người dùng chỉ ra lỗi cụ thể. |
| [`archive.md`](archive.md) | Rule đã gỡ khỏi `LESSONS.md`. Không phải rule đang có hiệu lực. | Tác vụ `daily-lessons-distill`. |

## Quy trình ngắn
1. Người dùng chỉ ra lỗi: tra `corrections.log.md`, rồi thêm COR mới (hoặc EVT nếu lỗi tái diễn).
2. Lỗi lặp lần hai hoặc mức cao ngay lần đầu: đề xuất rule.
3. Khi rule được thêm hoặc đổi trong `LESSONS.md`: thêm một EVT ghi trạng thái mới và nguồn phê duyệt. Không sửa COR cũ.

Không ghi credentials, token, mật khẩu hay dữ liệu cá nhân vào bất kỳ file nào ở đây. Chi tiết đầy đủ nằm ở mục "Học từ chỉnh sửa" của `AGENTS.md`.

## Mẫu một rule trong `LESSONS.md`

```
## L-NNN · Tên
- Rule: một câu mệnh lệnh kiểm chứng được.
- Vì sao:
- Áp dụng: glob tương đối thư mục gốc workspace.
- Nguồn: COR-YYYYMMDD-NNN
- Cưỡng chế: none (trừ khi có lint/test/CI đã triển khai và kiểm chứng, kèm đường dẫn/link)
- Kiểm tra lần cuối: YYYY-MM-DD
```
