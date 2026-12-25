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

- **P-001** [major] Action hoặc service nhận id người gọi từ JWT nhưng chỉ kiểm tra người đó tồn tại: kiểm tra trạng thái hiện tại trong kho (Active) trước khi đọc hoặc ghi, vì token đã cấp vẫn hợp lệ sau khi admin bị gỡ. (x1, ecr-tms-api, PR #5)
- **P-002** [major] Kiểm tra điều kiện trên nhiều dòng (đếm admin Active, email trùng) bằng một lần đọc, rồi ghi bằng lần gọi repository khác: gộp thành một thao tác repository nguyên tử trên toàn bảng, trả kết quả thua cuộc (`LastAdmin`, `AlreadyExists`). Khóa theo từng id không đủ. (x2, ecr-tms-api, PR #5)
- **P-003** [minor] Ghi lại cả entity đã đọc từ trước (resend ghi đè bản `Invited` cũ): thao tác chỉ đổi token không được ghi dòng entity; nếu phải ghi thì kiểm tra trạng thái dự kiến trong khóa. (x1, ecr-tms-api, PR #5)
- **P-004** [major] Class đọc `IOptions<T>` nhưng khởi động không `Bind` section của `T`: bind section và validate giá trị bắt buộc (URL tuyệt đối, email nhận alert) trước khi đăng ký nơi dùng. (x1, ecr-tms-api, PR #5)
- **P-005** [minor] Mốc thời gian lấy trước bước chậm (hash mật khẩu) rồi truyền vào thao tác kiểm tra hết hạn hoặc claim: lấy lại thời gian ngay tại thao tác claim. (x1, ecr-tms-api, PR #5)
- **P-006** [minor] Bộ kiểm tra mật khẩu thiếu luật nêu trong đặc tả (không chứa tên hoặc email của người dùng, không phân biệt hoa thường): thêm luật đó và trả lỗi `WeakPassword`, không để lại "sẽ làm sau" khi đường dẫn có thể bật. (x1, ecr-tms-api, PR #5)
- **P-007** [major] Controller hoặc service đọc claim JWT bằng tên thô `"sub"` trong khi `AddJwtBearer` (.NET 8+ dùng `JsonWebTokenHandler`) giữ mặc định `MapInboundClaims = true`: đọc `ClaimTypes.NameIdentifier` (hoặc tắt `MapInboundClaims`), không dựa vào `JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Clear()`. (x1, ecr-tms-api, PR #5)
- **P-008** [major] Thao tác lưu mật khẩu mới (chấp nhận lời mời, đổi/đặt lại mật khẩu) chỉ cập nhật `Users.PasswordHash` mà không thêm `PasswordHistory`: ghi dòng `PasswordHistory` trong cùng transaction với cập nhật mật khẩu. (x1, ecr-tms-api, PR #5)
- **P-009** [minor] Đăng ký `AddOptions<T>().Bind(...).Validate(...)` nhưng thiếu `.ValidateOnStart()`: thêm `.ValidateOnStart()` (kèm kiểm tra config mặc định có sẵn) để phát hiện thiếu cấu hình lúc khởi động trước khi endpoint ghi DB rồi mới lỗi. (x1, ecr-tms-api, PR #5)
- **P-010** [minor] Dùng `CreateExecutionStrategy().ExecuteAsync` cho transaction thủ công với `verifySucceeded: null`: bổ sung kiểm tra xác nhận giao dịch đã commit cho thao tác không idempotent để tránh replay sai khi mất kết nối sau commit. (x1, ecr-tms-api, PR #5)
- **P-007** [minor] Nội dung template email khẳng định chỉ một phương thức xác thực được phép trong khi đặc tả hoặc đoạn ngay trên chấp nhận thêm phương thức khác (như recovery code): đối chiếu toàn bộ câu khẳng định với đặc tả và giữ nhất quán giữa bản HTML, text và tài liệu. (x1, ecr-tms-api, PR #6)
- **P-008** [minor] Đăng ký dịch vụ phụ trợ (như email) throw hoặc `ValidateOnStart` bắt buộc cấu hình ngay lúc khởi động host: kiểm tra có chặn health check hoặc luồng khởi tạo không phụ thuộc email (S40 first-admin) khi cấu hình chưa được cấp hay không. (x1, ecr-tms-api, PR #6)
- **P-009** [minor] Nhãn phân biệt môi trường test/UAT trên email (`EnvironmentLabel`) mặc định rỗng và không kiểm tra theo môi trường chạy: đảm bảo môi trường không phải Production không thể gửi email thiếu dấu hiệu `[UAT]` khi quên gán nhãn. (x1, ecr-tms-api, PR #6)
- **P-010** [minor] Boundary gửi email nhận `Link` dạng chuỗi đầy đủ từ caller dù đã cấu hình `Portal:BaseUrl`: tạo link từ đường dẫn tương đối hoặc kiểm tra origin khớp `Portal:BaseUrl` tại sender trước khi gửi. (x1, ecr-tms-api, PR #6)
- **P-011** [minor] Model email cảnh báo nội bộ cho phép caller truyền tự do `To` thay vì gắn cố định với `Alerts:Email`: bỏ tham số `To` tự do hoặc ép đối chiếu khớp `Alerts:Email` tại sender. (x1, ecr-tms-api, PR #6)
- **P-012** [major] Link gửi qua email đặt token một lần sau `?`: đặt sau `#` để token không vào log load balancer/WAF, và khớp quy tắc đặc tả nếu đặc tả đã nêu. (x1, ecr-tms-api, PR #35)
