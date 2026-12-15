# Stripe webhook

## K-stripe-webhook-001 · Xử lý payment_failed và checkout.session.expired
- Điều cần biết: payment_intent.payment_failed -> HandleFailed -> CancelMembership revert charge, ngày, guest pass theo OldMemberInfo nhưng không revert AMM và AutoRenewal; checkout.session.expired chỉ xử lý Purchase; webhook xử lý trễ WebhookDelaySeconds (mặc định 120s).
- Khi nào dùng: Sửa xử lý thanh toán thất bại hoặc bỏ dở, repay.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipWebhookService.cs:462`; `src/Membership/BoApi/Common/Helpers/Settings.cs:369` (mặc định 120s); phần revert theo log YS-12543; nguồn jira YS-12543
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-stripe-webhook-002 · Upgrade thất bại có thể để member kẹt OnHold
- Điều cần biết: Khi thanh toán thất bại, webhook đặt member OnHold, charge inactive, transaction Pending; HandleFailure chỉ hoàn trạng thái cho renewal, upgrade thất bại không có rollback tương ứng nên member còn hạn có thể kẹt OnHold.
- Khi nào dùng: Member còn hạn bị OnHold sau upgrade thất bại.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipWebhookService.cs:495`, `src/Membership/BoApi/Services/Implement/MembershipStripeService.cs:3433` (codex đã mở); nguồn jira YS-12531
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
