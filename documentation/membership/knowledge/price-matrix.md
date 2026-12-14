# Bảng giá thành viên (price matrix)

## K-price-matrix-001 · Chọn bảng giá theo tập con attribute
- Điều cần biết: `GetMembershipPriceMatrix` chọn bảng giá bằng `PriceMatrixAttributes.All(a => attributeIds.Contains(a.AttributeId))`. Hàm không so sánh số lượng attribute và không sắp xếp, nên bảng ít attribute hơn, hoặc không có attribute nào, vẫn khớp. Khi nhiều bảng cùng khớp, kết quả không xác định. Hàm này dùng chung cho email nhắc gia hạn và số tiền charge Stripe, nên hai bên luôn cùng một giá.
- Khi nào dùng: sửa logic giá, hoặc điều tra vì sao một thành viên bị tính sai giá hay email nhắc không khớp số tiền charge.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:3937`; `documentation/jira-tasks/jt-Membership/yc-969/log.md`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14
