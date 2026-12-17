# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261217-001
- Tier: general; Repo: -; Topic: dotnet-http
- Fact: Khi HttpClient hết Timeout (caller không hủy), SendAsync ném TaskCanceledException (kế thừa OperationCanceledException), không phải HttpRequestException. Muốn trả một lỗi miền thống nhất thì bắt thêm `catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)` rồi bọc lại; khi caller tự hủy thì để exception đi tiếp.
- When: viết wrapper gọi dịch vụ ngoài qua HttpClient hoặc SDK; hợp đồng nói chỉ ném một loại exception khi gửi lỗi; timeout bị lọt ra ngoài catch HttpRequestException
- Evidence: https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpclient.timeout
- Source: YS-12596

## KI-20261217-002
- Tier: general; Repo: -; Topic: dotnet-datetime
- Fact: TimeZoneInfo.IsDaylightSavingTime(DateTime) gọi với giờ local đã đổi sẽ sai ở giờ lặp khi lùi đồng hồ mùa thu (ví dụ 01:30 xuất hiện hai lần ở Europe/London) vì giờ local mơ hồ. Chọn nhãn BST/GMT từ instant UTC (DateTime Kind=Utc), còn giờ local chỉ để hiển thị.
- When: định dạng giờ UTC sang giờ địa phương kèm nhãn múi giờ hoặc DST; email hay báo cáo hiển thị giờ hết hạn sai một giờ vào cuối tháng 10 hoặc cuối tháng 3
- Evidence: https://learn.microsoft.com/en-us/dotnet/api/system.timezoneinfo.isdaylightsavingtime (chưa chạy thử riêng trong thread)
- Source: YS-12596

## KI-20261217-003
- Tier: general; Repo: -; Topic: aspnet-config
- Fact: Ghi chú hay tài liệu nói khóa cấu hình lấy từ user secrets khi chạy local là chưa đủ: project phải có `<UserSecretsId>` trong csproj (hoặc gọi AddUserSecrets) thì builder ở môi trường Development mới nạp user secrets. Thiếu thì khóa đọc ra null, và nếu startup kiểm tra bắt buộc thì app dừng ngay.
- When: thêm cấu hình bí mật như API key cho ASP.NET Core; app local không khởi động vì thiếu key dù đã dotnet user-secrets set; code ghi chú nguồn cấu hình nhưng chưa nối nguồn đó
- Evidence: https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets
- Source: YS-12596
