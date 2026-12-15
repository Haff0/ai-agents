# Direct Debit

## K-direct-debit-001 · Đổi DD là tạo payment method mới, không chuyển mandate
- Điều cần biết: `DirectDebitChangeService` xử lý SetupIntent có metadata `MemberId` và `OldPaymentMethodId`: lưu `PaymentMethods` mới, đặt làm mặc định, gán `Members.PreferredPaymentMethodId`, rồi detach payment method cũ (việc này hủy Bacs mandate cũ). Mandate thuộc tài khoản ngân hàng của người trả, nên khi đổi người trả (ví dụ đổi lead) phải để người mới thiết lập DD qua luồng này, không chuyển `CustomerId` của dòng cũ.
- Khi nào dùng: đổi phương thức DD, đổi lead của nhóm đang trả DD, mandate cũ còn hiệu lực.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/DirectDebitChangeService.cs:234`, `:277`, `:335`; nguồn session 3a85bcbd, 9d1f82d4
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
