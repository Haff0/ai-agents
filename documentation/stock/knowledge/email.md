# Email

## K-email-001 · Email đơn online coi là Collect from Bar khi Seat hoặc Coach rỗng
- Điều cần biết: EmailService.SendEmailOnlineOrder coi đơn là Collect from Bar khi Seat HOẶC Coach rỗng, không xét OrderType; KdsService dòng 127 dùng || còn dòng 270 dùng &&.
- Khi nào dùng: Email collect from bar sai, Seat/Coach, KDS.
- Bằng chứng: `src/Stock/BoApi/Services/Common/Implement/EmailService.cs:633`, `src/Stock/BoApi/Services/Implement/KdsService.cs:127` (subagent đã mở); nguồn jira dep-337
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
