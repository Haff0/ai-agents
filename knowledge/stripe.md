# Stripe

## K-stripe-001 · Webhook chỉ nhận sự kiện đã đăng ký
- Điều cần biết: Stripe chỉ gửi các sự kiện có trong `enabled_events` của endpoint webhook. Sự kiện không đăng ký thì app không bao giờ nhận, dù code đã có xử lý. Đường dẫn endpoint trong code và trong dashboard phải khớp nhau.
- Khi nào dùng: thêm xử lý một loại sự kiện Stripe mới, hoặc một sự kiện không chạy trên UAT hay live.
- Bằng chứng: https://docs.stripe.com/webhooks
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14

## K-stripe-002 · charge.refunded cho cả hoàn một phần lẫn toàn phần
- Điều cần biết: sự kiện `charge.refunded` được gửi cho cả hoàn tiền toàn phần và một phần. Charge có `refunded = true` chỉ khi đã hoàn hết; `amount_refunded` cho biết số tiền đã hoàn.
- Khi nào dùng: xử lý hoàn tiền qua webhook và cần phân biệt hoàn toàn phần với một phần.
- Bằng chứng: https://docs.stripe.com/api/charges/object
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14
