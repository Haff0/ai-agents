# Email

## K-email-001 · Email xác nhận đổi DD lỗi khi thiếu cấu hình
- Điều cần biết: SendDirectDebitUpdatedEmailAsync ném lỗi khi thiếu SendMailConfiguration:DirectDebitNoticeWorkingDays; DirectDebitChangeService chỉ log lỗi, không ghi MailingLogs.
- Khi nào dùng: Không nhận email sau khi đổi Direct Debit.
- Bằng chứng: `src/Membership/BoApi/Services/Common/Implement/MembershipEmailService.cs:132`; `src/Membership/BoApi/Services/Implement/DirectDebitChangeService.cs:184`; nguồn jira ys-12529
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-email-002 · Email gia hạn thành công gửi ở nơi khác nhau theo phương thức
- Điều cần biết: `SendRenewalSuccessEmail` không do `StripeJob` gửi với thẻ: thẻ gửi qua webhook Stripe (`MembershipStripeService`, `TransactionService`), Bacs Debit gửi trong `StripeJob` sau `CheckPaymentIntentAsync`, Pay on Arrival và Tesco có chỗ gọi riêng. Webhook không về môi trường thì renew bằng thẻ không có email.
- Khi nào dùng: Không nhận email renew, tìm nơi gửi email gia hạn.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipStripeService.cs:2412`, `:3142`, `:935`; `src/Membership/BoApi/Services/Implement/TransactionService.cs:185`; `src/Membership/BoApi/Services/Implement/TescoService.cs:316`; `src/Membership/BoApi/Services/Jobs/StripeJob.cs:398`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16
