# Renewal

## K-renewal-001 · Đổi payment type khi renewal ghi AMM ngay, không hoàn tác
- Điều cần biết: Đổi payment type khi renewal ghi AMM payment và Members.AutoRenewal ngay lúc tạo hoặc đổi charge, không hoàn tác khi thanh toán thất bại; StripeJob auto renewal copy PriceMatrixId cũ và không sửa AMM, nên AMM có thể lệch price matrix của charge.
- Khi nào dùng: AMM lệch charge, đổi Card sang DD khi renewal.
- Bằng chứng: unverified: log YS-12543; nguồn jira YS-12543
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-renewal-002 · RenewalDate tính ở HandleMemberData
- Điều cần biết: RenewalDate tính ở HandleMemberData bằng MemberHelper.GetRenewalDate(memberCharge.ValidTo) cho mọi action; nhánh Renew trong MemberSuccessHandler là dead code vì handler chỉ gọi với Purchase.
- Khi nào dùng: Bug RenewalDate hoặc ExpiryDate khi renew.
- Bằng chứng: `src/Membership/BoApi/Services/Helper/MemberHelper.cs:35`; `src/Membership/BoApi/Services/Handler/MemberSuccessHandler.cs:53`; phần dead code theo log ys-12503; nguồn jira ys-12503
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-renewal-003 · Gia hạn bằng thẻ trừ theo PaidTotal của client có chủ ý
- Điều cần biết: Gia hạn bằng thẻ trừ tiền theo PaidTotal từ client có chủ ý (hỗ trợ voucher Tesco), completeMembership kiểm lại tổng.
- Khi nào dùng: Review bảo mật giá gia hạn, voucher.
- Bằng chứng: unverified: log yc-964 (quyết định trên ticket); nguồn jira yc-964
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
