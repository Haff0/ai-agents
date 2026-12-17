# .NET DateTime và múi giờ

## K-dotnet-datetime-001 · Nhãn DST phải tính từ instant UTC, không từ giờ local đã đổi
- Điều cần biết: `TimeZoneInfo.IsDaylightSavingTime(DateTime)` gọi với giờ local (Kind=Unspecified) sẽ sai ở giờ lặp khi lùi đồng hồ mùa thu (01:30 xuất hiện hai lần ở Europe/London) vì giờ local mơ hồ. Thí nghiệm: UTC 00:30 ngày 2026-10-25 đổi sang local 01:30 rồi hỏi DST cho `false` (sai, lúc đó là BST); hỏi thẳng với `DateTime` Kind=Utc cho `true`. Chọn nhãn BST/GMT từ instant UTC, giờ local chỉ để hiển thị.
- Khi nào dùng: Định dạng giờ UTC sang giờ địa phương kèm nhãn múi giờ hoặc DST; email hay báo cáo hiển thị giờ hết hạn sai một giờ vào cuối tháng 10 hoặc cuối tháng 3.
- Bằng chứng: https://learn.microsoft.com/en-us/dotnet/api/system.timezoneinfo.isdaylightsavingtime; thí nghiệm PowerShell với `GMT Standard Time` và `ConvertTimeFromUtc` ngày 2026-12-17.
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-17
