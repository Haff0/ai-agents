# Renewal

## K-renewal-001 · Đổi payment type khi renewal ghi AMM ngay, không hoàn tác
- Điều cần biết: Đổi payment type khi renewal ghi AMM payment và Members.AutoRenewal ngay lúc tạo hoặc đổi charge, không hoàn tác khi thanh toán thất bại; StripeJob auto renewal copy PriceMatrixId cũ và không sửa AMM, nên AMM có thể lệch price matrix của charge.
- Khi nào dùng: AMM lệch charge, đổi Card sang DD khi renewal.
- Bằng chứng: unverified: log YS-12543; nguồn jira YS-12543
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-renewal-002 · RenewalDate tính ở HandleMemberData
- Điều cần biết: RenewalDate tính ở HandleMemberData bằng MemberHelper.GetRenewalDate(memberCharge.ValidTo) cho mọi action; nhánh Renew trong MemberSuccessHandler là dead code vì handler chỉ gọi với Purchase.
- Khi nào dùng: Bug RenewalDate hoặc ExpiryDate khi renew; RenewalDate lệch ExpiryDate, renewal chạy trước khi downgrade áp dụng.
- Công thức: `GetRenewalDate` đặt ngày `MembershipConfig:MembershipRenewalDay` của tháng `ValidTo` (giá trị không hợp lệ thì lấy ngày cuối tháng), nên RenewalDate có thể đến trước ExpiryDate và `StripeJob` chạy trước khi downgrade đến hạn.
- Bằng chứng: `src/Membership/BoApi/Services/Helper/MemberHelper.cs:35`; `src/Membership/BoApi/Common/Helpers/Settings.cs:1087`; `src/Membership/BoApi/Services/Handler/MemberSuccessHandler.cs:53`; phần dead code theo log ys-12503; nguồn jira ys-12503, session c86545b8
- Độ tin cậy: suy luận
- Số lần gặp: 2 · Kiểm tra lần cuối: 2026-12-23

## K-renewal-003 · Gia hạn bằng thẻ trừ theo PaidTotal của client có chủ ý
- Điều cần biết: Gia hạn bằng thẻ trừ tiền theo PaidTotal từ client có chủ ý (hỗ trợ voucher Tesco), completeMembership kiểm lại tổng.
- Khi nào dùng: Review bảo mật giá gia hạn, voucher.
- Bằng chứng: unverified: log yc-964 (quyết định trên ticket); nguồn jira yc-964
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-renewal-004 · StripeJob chọn charge theo AutoRenewal, RenewalDate và AccountStatus
- Điều cần biết: `StripeJob` chỉ chọn charge `Active`, chưa xóa, `Retry = 0`, `JobId` rỗng, của member có `AutoRenewal`, `RenewalDate <= hôm nay (UTC)` và `AccountStatus = Active`; job không đọc `MemberPlanChanges`. Ngày chạy lấy từ `StripeJob:FirstScheduleDate`/`SecondScheduleDate`; `Hangfire:IsDisableRenewalJob = true` thì job bị gỡ.
- Khi nào dùng: Member không được auto renew, không có email renew, renewal chạy trước khi downgrade được áp dụng.
- Bằng chứng: `src/Membership/BoApi/Services/Jobs/StripeJob.cs:61`; `src/Membership/BoApi/Common/Helpers/Settings.cs:1286`, `:1495`; session 4807374b
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16

## K-renewal-005 · ProcessChargeAsync bỏ qua charge mà không email, không log lý do
- Điều cần biết: `StripeJob` tắt charge cũ (`Active = false`) và nhân bản charge mới trước khi thu tiền. Trong `ProcessChargeAsync`, nếu customer không có payment method trong `paymentMethodsDic` (session ghi: cần payment method `Active` và `isDefault`) hoặc `GetMembershipPriceMatrix` trả `null` (ví dụ price matrix của gói mới sau downgrade chưa hiệu lực tại `RenewalDate`), job chỉ `ReleaseBatchClaim` rồi `return`: không email, không log lý do.
- Khi nào dùng: Auto renew không thu tiền, không có email renew hay email thất bại, sau downgrade hoặc với customer không có payment method mặc định.
- Bằng chứng: `src/Membership/BoApi/Services/Jobs/StripeJob.cs:83`, `:142`, `:149`; session 4807374b
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16

## K-renewal-006 · Renew thành công vẫn cập nhật joint member đã bị loại
- Điều cần biết: Khi thanh toán thành công, `CheckPaymentIntentAsync` lấy joint members theo `JointMemberId == lead && !LeadMember`, không lọc `Deleted`, nên member bị loại khỏi nhóm khi downgrade (`Deleted = 1`) vẫn được cập nhật ngày hạn cùng lead.
- Khi nào dùng: Sửa luồng renew joint membership, member đã bị loại khi downgrade vẫn có `ExpiryDate` mới.
- Bằng chứng: `src/Membership/BoApi/Services/Jobs/StripeJob.cs:346` (origin/dev `:366`); session 4807374b
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16

## K-renewal-007 · Member hủy auto renew bị MembershipJob cho hết hạn, StripeJob bỏ qua
- Điều cần biết: `MembershipJob` chuyển member không auto renew đã quá hạn sang Expired và gửi email `MEMBERSHIP_EXPIRED_EMAIL`; `StripeJob` không chọn member đó nên không có charge hay email renew. `MemberPlanChangeJob` vẫn áp dụng downgrade pending cho membership đã hủy auto renew (story chưa chốt cách xử lý). Thứ tự quan sát trên UAT CADW (UTC): 01:00 plan change, 03:00 `MembershipJob`, 05:00 `StripeJob`.
- Khi nào dùng: Không có email renew sau downgrade, chuẩn bị dữ liệu test renewal (cần `AutoRenewal = true`, payment method mặc định, `ExpiryDate` đã qua).
- Bằng chứng: `src/Membership/BoApi/Services/Jobs/MembershipJob.cs:108`, `:253`; dữ liệu UAT CADW trong session 4807374b
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16

## K-renewal-008 · CancelSubscription là luồng tắt AutoRenewal khi hủy
- Điều cần biết: `CancelSubscription` đặt `CancellationDate` và `AutoRenewal = false` cho lead lẫn joint member; `CancelMember` và `CancelMemberByChargeId` chỉ đặt `CancellationDate`. Theo session, DB không lưu người thao tác nên muốn biết ai hủy phải xem log app.
- Khi nào dùng: Member bị `AutoRenewal = false` kèm `CancellationDate`, điều tra ai hoặc luồng nào hủy auto renew.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:753`, `:770`, `:1541`; session 51687135
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-24
