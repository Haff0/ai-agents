# Lessons

Bộ lessons của workspace `Claude`: ghi lỗi của agent, rút ra rule và lưu rule đã gỡ.

| File | Vai trò | Ai được sửa |
|---|---|---|
| [`LESSONS.md`](LESSONS.md) | Rule đang có hiệu lực (`L-001`, `L-002`...). Chỉ áp dụng rule đúng phạm vi đường dẫn của nó. | Tác vụ `daily-lessons-distill` (đã được ủy quyền, xem `AGENTS.md`); ngoài tác vụ này cần người dùng duyệt. |
| [`corrections.log.md`](corrections.log.md) | Log lỗi (`COR-xxxx`) và sự kiện (`EVT-xxxx`). **Append-only:** chỉ thêm vào cuối, không sửa bản ghi cũ. | Agent, khi người dùng chỉ ra lỗi cụ thể. |
| [`details.md`](details.md) | Bản đầy đủ của từng rule (mẫu bên dưới). Không nạp tự động. | Như `LESSONS.md`. |
| [`archive.md`](archive.md) | Rule đã gỡ khỏi `LESSONS.md`. Không phải rule đang có hiệu lực. | Tác vụ `daily-lessons-distill`. |

## Quy trình ngắn
1. Người dùng chỉ ra lỗi cụ thể của agent: tra `corrections.log.md`, rồi thêm bản ghi vào bộ lessons sở hữu lỗi (workspace cho thao tác chung, repo cho lỗi riêng nếu bộ đó tồn tại): COR mới, hoặc EVT tham chiếu COR cũ nếu lỗi tái diễn hay đổi trạng thái. Log append-only, không sửa bản ghi trước; trạng thái và số lần lặp lấy từ sự kiện mới nhất.
2. Không ghi yêu cầu mới, đổi sở thích hay ngoại lệ được người dùng chấp thuận thành lỗi của agent. Yêu cầu hiện tại cho phép ngoại lệ rõ ràng thì làm theo và nêu ngoại lệ; xung đột chưa rõ thì hỏi.
3. Chỉ nâng lỗi lặp ít nhất hai lần, hoặc mức cao ngay lần đầu, thành rule; không tạo rule từ mẫu hay suy đoán. Tác vụ `daily-lessons-distill` được tự cập nhật `LESSONS.md` và `archive.md`; ngoài tác vụ này, đề xuất để người dùng duyệt trước.
4. Khi rule được thêm hoặc đổi trong `LESSONS.md`: thêm một EVT ghi trạng thái mới và nguồn phê duyệt. Không sửa COR cũ.

Không ghi credentials, token, mật khẩu hay dữ liệu cá nhân vào bất kỳ file nào ở đây. Quyền tự cập nhật của tác vụ chắt lọc được nêu ở mục "Học từ chỉnh sửa" của `AGENTS.md`.

## Mẫu một rule

`LESSONS.md` được nạp ở mọi phiên nên mỗi rule chỉ một dòng: `- **L-NNN** <glob áp dụng>: <rule> (<COR nguồn nếu có>)`. Bản đầy đủ ghi vào `details.md`:

```
## L-NNN · Tên
- Rule: một câu mệnh lệnh kiểm chứng được.
- Vì sao:
- Áp dụng: glob tương đối thư mục gốc workspace.
- Nguồn: COR-YYYYMMDD-NNN
- Cưỡng chế: none (trừ khi có lint/test/CI đã triển khai và kiểm chứng, kèm đường dẫn/link)
- Kiểm tra lần cuối: YYYY-MM-DD
```
