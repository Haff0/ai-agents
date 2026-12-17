# Review patterns - lỗi reviewer và CodeRabbit từng bắt

Checklist tự kiểm tra **trước khi commit/push** và khi review. Mỗi dòng là một kiểu lỗi đã bị bắt thật trên PR (verdict `valid` ở skill `pr-comments`), viết thành việc kiểm tra được trên diff. Không phải nơi ghi sở thích hay suy đoán.

Cách dùng:
- Viết code: đọc mục "Chung" và mục của repo đang sửa; khi diff xong, rà từng dòng với diff trước khi commit.
- Review hoặc check comment: dùng làm checklist bổ sung, không thay cho việc đọc diff.
- Ghi thêm: chỉ qua bước 4 của skill `pr-comments` (quy tắc ở đó). Không sửa tay ngoài bước đó, trừ khi gộp/xóa dòng trùng hoặc lỗi thời.

Định dạng một dòng: `- **P-NNN** [<mức>] <dấu hiệu trong diff>: <việc phải làm/kiểm tra>. (x<số lần>, <repo>, PR #<id> gần nhất)`. `<mức>` = blocker|major|minor. Số `P-NNN` tăng dần, không dùng lại. Lỗi lặp lại: tăng số lần, không thêm dòng mới.

## Chung (mọi repo)

_Chưa có mục nào._

## Membership

_Chưa có mục nào._

## Ticketing

_Chưa có mục nào._

## Stock

_Chưa có mục nào._

## Partner

_Chưa có mục nào._

## ecr-tms-api

_Chưa có mục nào._
