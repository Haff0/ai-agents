# .NET HttpClient

## K-dotnet-http-001 · HttpClient hết Timeout ném TaskCanceledException, không phải HttpRequestException
- Điều cần biết: Khi `HttpClient.Timeout` hết mà caller không hủy, `SendAsync` ném `TaskCanceledException` (kế thừa `OperationCanceledException`), không phải `HttpRequestException`. Muốn trả một lỗi miền thống nhất thì bắt thêm `catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)` rồi bọc lại; khi caller tự hủy thì để exception đi tiếp.
- Khi nào dùng: Viết wrapper gọi dịch vụ ngoài qua HttpClient hoặc SDK; hợp đồng nói chỉ ném một loại exception khi gửi lỗi; timeout lọt ra ngoài `catch (HttpRequestException)`.
- Bằng chứng: https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpclient.timeout
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-17
