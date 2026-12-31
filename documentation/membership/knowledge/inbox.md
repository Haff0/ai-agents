# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261231-001
- Tier: project; Repo: Membership; Topic: dd-payment-failure-email
- Fact: SendPaymentFailureNotificationAsync divides Amount by 100 (expects pence), but HandleSendMailRepay (token path, CancelMembership) passes tokenData.PaidTotal in pounds; the webhook path passes intent.Amount in pence.
- When: Changing or testing the Direct Debit payment failure email
- Evidence: MembershipEmailService.cs SendPaymentFailureNotificationAsync; MembershipStripeService.cs CancelMembership/HandleSendMailRepay (read 2026-12-31, not run)
- Source: YS-12680
