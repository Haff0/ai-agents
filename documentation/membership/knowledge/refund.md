# Hoàn tiền và webhook Stripe

## K-refund-001 · Membership chưa có luồng hoàn tiền trong app
- Điều cần biết: `src/Membership` có định nghĩa `StripeHelper.StripeRefund` nhưng không có chỗ nào gọi. Không có endpoint hay service hoàn tiền cho membership. Theo code, một khoản membership được hoàn tiền chỉ được app biết qua webhook từ Stripe (suy luận).
- Khi nào dùng: thiết kế hoàn tiền hoặc đảo phân bổ Gift Aid cho membership.
- Bằng chứng: `src/Membership/BoApi/Services/Helper/StripeHelper.cs:1259`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14

## K-refund-002 · Đường dẫn webhook charge có thể không khớp controller
- Điều cần biết: `StripeHelper` tạo endpoint Stripe `{ApiUrl}/api/webhook/charge`, còn controller webhook của membership có route `api/Members/Webhook`. Chưa xác minh được endpoint trên Stripe thật có trỏ tới `MembershipWebhookService` hay không, cũng như sự kiện `charge.refunded` có được bật ở đó không.
- Khi nào dùng: trước khi deploy phần xử lý hoàn tiền qua webhook, hoặc khi sự kiện Stripe của membership không chạy.
- Bằng chứng: `src/Membership/BoApi/Services/Helper/StripeHelper.cs:353`; `src/Membership/BoApi/BoApi/Controllers/MembershipWebhookController.cs:12`
- Độ tin cậy: Cần xác minh lại
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14
