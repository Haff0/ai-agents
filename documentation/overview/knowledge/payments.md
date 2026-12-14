# Cổng thanh toán

## K-payments-001 · Cổng thanh toán theo repo
- Điều cần biết: Stock dùng GlobalPay qua SDK `GlobalPayments.Api` kiểu Hosted Payment Page (`GlobalPaymentHelper`) và Barclaycard ePDQ kiểu hosted redirect ký SHA (`SHASIGN` từ `SHAIN`, `BarclayService`). Ticketing dùng Opayo Pi API server-to-server (`merchant-session-keys` rồi `transactions`, `OpayoPaymentHelper`). Membership chỉ có config Opayo, thanh toán chính qua Stripe. Shopify (`ShopifySharp`) ở Stock và Ticketing chỉ để đồng bộ sản phẩm, stock và đơn, không phải cổng thanh toán.
- Khi nào dùng: tìm code của một cổng thanh toán, thêm cổng mới, refund hay capture theo cổng.
- Bằng chứng: `src/Stock/BoApi/Services/Helpers/GlobalPaymentHelper.cs:71`; `src/Stock/BoApi/Services/Implement/BarclayService.cs:68`; `src/Ticketing/BoApi/Services/Implement/TicketingOpayoPaymentService.cs:62`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14
