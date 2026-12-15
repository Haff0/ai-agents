# Member attributes

## K-member-attributes-001 · Tesco Clubcard là attribute PaymentType, phải lọc khi đổi payment type
- Điều cần biết: Tesco Clubcard là Attribute loại PaymentType (PaymentOption TescoClubcard); price matrix thường có cả Clubcard lẫn Card/DD. Code chọn dòng AMM payment mà không lọc PaymentOption != TescoClubcard có thể ghi đè dòng Tesco, sinh 2 AMM trùng AttributeId.
- Khi nào dùng: Đổi payment type, AMM trùng, member thiếu AMM Tesco Clubcard.
- Bằng chứng: `src/Membership/BoApi/Common/Constant/EnumHelper.cs:1577`; lọc Tesco ở `src/Membership/BoApi/Services/Implement/MembershipStripeService.cs:3485`; `UpdateChargeForCreditPayment` (`:1269`) và `UpdateDataRepay` (`:2170`) chưa kiểm có lọc hay không; nguồn jira YS-12543
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-member-attributes-002 · AttributeMemberMaps là bản chụp lúc mua
- Điều cần biết: AttributeMemberMaps là bản chụp price matrix lúc mua; upgrade xóa mềm rồi tạo lại; UpdatePriceMatrix không đồng bộ AMM của member đã mua. Member nối package chỉ qua MemberCharges.PriceMatrixId -> PackagePriceMatrixMaps -> Packages.
- Khi nào dùng: Member thiếu hoặc sai attribute, query member theo package.
- Bằng chứng: unverified: log YS-12543; nguồn jira YS-12543
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
