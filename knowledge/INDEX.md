# Knowledge index: kiến thức tổng quát

<!-- generated-by: ai/tools/Get-KnowledgeCandidates.py --write-index; không sửa tay -->

Mỗi thẻ một dòng: chỉ mở file chủ đề của thẻ liên quan đến việc đang làm.

## [aspnet-config](aspnet-config.md)

- `K-aspnet-config-001` User secrets chỉ nạp khi project có UserSecretsId: Thêm cấu hình bí mật như API key cho ASP.NET Core; app local không khởi động vì thiếu key dù đã `dotnet user-secrets set`; code ghi chú nguồn cấu hình nhưng chưa nối nguồn đó.

## [aspnet-jwt](aspnet-jwt.md)

- `K-aspnet-jwt-001` JwtBearer MapInboundClaims đổi tên claim ngắn: Nâng cấp .NET, lỗi 401 hoặc lấy sai user id từ JWT, tích hợp OIDC với AddJwtBearer.

## [claude-code](claude-code.md)

- `K-claude-code-001` Hook Stop và file transcript JSONL: cần đọc lại hội thoại của phiên AI từ hook hoặc script; trích nội dung thread; viết hook Stop.
- `K-claude-code-002` Hook PostToolUse có thể format lại file sau khi sửa: sửa file trong repo có hook formatter tự chạy sau khi ghi.
- `K-claude-code-003` Scheduled task cục bộ của app desktop: lên lịch routine hằng ngày bằng app, routine không chạy đúng giờ hoặc không thấy trong danh sách. _(suy luận)_

## [cors](cors.md)

- `K-cors-001` Status 0 Unknown Error có thể là 500 thiếu header CORS: FE báo 0 Unknown Error, nghi lỗi CORS. _(suy luận)_

## [dotnet-datetime](dotnet-datetime.md)

- `K-dotnet-datetime-001` Nhãn DST phải tính từ instant UTC, không từ giờ local đã đổi: Định dạng giờ UTC sang giờ địa phương kèm nhãn múi giờ hoặc DST; email hay báo cáo hiển thị giờ hết hạn sai một giờ vào cuối tháng 10 hoặc cuối tháng 3.

## [dotnet-http](dotnet-http.md)

- `K-dotnet-http-001` HttpClient hết Timeout ném TaskCanceledException, không phải HttpRequestException: Viết wrapper gọi dịch vụ ngoài qua HttpClient hoặc SDK; hợp đồng nói chỉ ném một loại exception khi gửi lỗi; timeout lọt ra ngoài `catch (HttpRequestException)`.

## [ef-core](ef-core.md)

- `K-ef-core-001` Query không thấy entity mới Add khi chưa SaveChanges: tạo dòng còn thiếu rồi đồng bộ sang bản ghi liên quan trước SaveChanges; query trả null dù vừa Add.

## [git](git.md)

- `K-git-001` Stash dùng chung giữa các worktree: làm nhiều worktree hoặc nhiều session trên cùng repo và cần cất tạm thay đổi.
- `K-git-002` Xóa worktree và branch có kiểm tra an toàn: gỡ task worktree, hoặc xóa branch sau khi đẩy code lên remote.

## [playwright](playwright.md)

- `K-playwright-001` ng-select và mat-select không dùng được selectOption: Tự động điền form Angular bằng Playwright, `selectOption` báo lỗi phần tử không phải select, dropdown không chọn được.
- `K-playwright-002` Lưu trang đã render để xem offline bằng MHTML: Lưu trang web đã render để xem offline, HTML lưu ra mất giao diện.
- `K-playwright-003` Checkbox Angular Material: bấm khung bao thay vì input: Playwright không tick được checkbox Angular Material hoặc checkbox tùy biến.
- `K-playwright-004` Profile trình duyệt đang mở thì không launch thêm được: `launch_persistent_context` lỗi, exit code 21, profile bị khóa.

## [pytest](pytest.md)

- `K-pytest-001` Lỗi ở teardown của fixture được báo là ERROR: Fixture tự kiểm tra lỗi (5xx, JS error) sau `yield`, test hiện ERROR thay vì FAILED.

## [search](search.md)

- `K-search-001` ripgrep bỏ qua thư mục bị .gitignore: search từ gốc không ra kết quả trong repo con, nested repo, thư mục bị ignore.

## [sql-server](sql-server.md)

- `K-sql-server-001` Unique index trên dữ liệu đã có trùng: thêm unique index hoặc unique filtered index vào bảng đang có dữ liệu UAT hoặc production.

## [stripe](stripe.md)

- `K-stripe-001` Webhook chỉ nhận sự kiện đã đăng ký: thêm xử lý một loại sự kiện Stripe mới, hoặc một sự kiện không chạy trên UAT hay live. _(suy luận)_
- `K-stripe-002` charge.refunded cho cả hoàn một phần lẫn toàn phần: xử lý hoàn tiền qua webhook và cần phân biệt hoàn toàn phần với một phần. _(suy luận)_
