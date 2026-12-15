# Email

## K-email-001 · Email xác nhận đổi DD lỗi khi thiếu cấu hình
- Điều cần biết: SendDirectDebitUpdatedEmailAsync ném lỗi khi thiếu SendMailConfiguration:DirectDebitNoticeWorkingDays; DirectDebitChangeService chỉ log lỗi, không ghi MailingLogs.
- Khi nào dùng: Không nhận email sau khi đổi Direct Debit.
- Bằng chứng: `src/Membership/BoApi/Services/Common/Implement/MembershipEmailService.cs:132`; `src/Membership/BoApi/Services/Implement/DirectDebitChangeService.cs:184`; nguồn jira ys-12529
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
