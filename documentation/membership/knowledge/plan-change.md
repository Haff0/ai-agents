# Đổi gói membership (plan change)

## K-plan-change-001 · Chỉ lead mới gửi được yêu cầu đổi gói
- Điều cần biết: `ValidatePlanChangeRequest` trả `PlanChangeLeadMemberRequired` khi người gửi không phải `LeadMember` và khi gói đích không còn chỗ cho lead (`PlanHasRoomForLead`); nó cũng từ chối nếu đã có thay đổi đang chờ (`EnsureNoPendingPlanChange`). Secondary member hiện không tự đổi gói hay downgrade được.
- Khi nào dùng: cho secondary member tự downgrade, đổi luật ai được đổi gói, gặp lỗi `PlanChangeLeadMemberRequired`.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.PlanChange.cs:76`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14

## K-plan-change-002 · Downgrade chỉ được đặt lịch đến kỳ gia hạn
- Điều cần biết: `ScheduleDowngrade` không đổi member hay charge ngay; nó ghi một `MemberPlanChanges` (kèm `MemberPlanChangeDetails` cho người bị bỏ) có hiệu lực ngày sau `ExpiryDate` của lead. Nhóm gồm lead cộng các member có `JointMemberId` = lead, không phải lead, chưa xóa; người giữ lại phải lấp đủ slot gói đích. Cặp gói chỉ được đổi khi có `PriceMatrixUpgradeMap` đang hiệu lực (`PlanChangeEligibility.IsTransitionAllowed`).
- Khi nào dùng: làm downgrade hoặc upgrade membership, điều tra vì sao đổi gói bị từ chối hay chưa áp dụng.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.PlanChangeSchedule.cs:22`; `src/Membership/BoApi/Services/Helper/PlanChangeEligibility.cs:44`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14

## K-plan-change-003 · Pending plan change chỉ kiểm trong code; số tiền upgrade có thể lệch
- Điều cần biết: Giới hạn một pending plan change chỉ kiểm trong code (EnsureNoPendingPlanChange), không có unique index; HardDeleteMember phải xóa cả MemberPlanChanges và MemberPlanChangeDetails. Log ys-12383 ghi Stripe thu theo BalancePrice còn UpdateMemberForStripe tự tính số tiền, nên hai số có thể lệch (xem thêm kiểm giá phía server).
- Khi nào dùng: Sửa luồng đổi gói, giá upgrade, xóa member.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipStripeService.PlanChange.cs:37`; log ys-12383; nguồn jira ys-12383
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-plan-change-004 · Kiểm giá upgrade phía server
- Điều cần biết: ValidateUpgradePrice và ValidatePaidTotal so số tiền client gửi với giá server tính, lệch thì PlanChangePriceMismatch; CalcNewPriceforUpgrade chỉ dùng để báo giá. Việc kiểm này chỉ nằm trên luồng Booking Website, không có ở `UpgradeMembership` của Back Office (`K-plan-change-009`).
- Khi nào dùng: Nâng cấp gói, số tiền từ client, PaidTotal.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.PlanChange.cs:200`; `src/Membership/BoApi/Services/Implement/MembershipStripeService.PlanChange.cs:75`; nguồn jira yc-966
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-plan-change-005 · MemberPlanChangeJob áp dụng thay đổi sau ngày hết hạn
- Điều cần biết: MemberPlanChangeJob áp dụng plan change Pending khi LeadMember.ExpiryDate đã trước ngày UTC hiện tại; khi áp dụng dựng lại attribute map từ gói đích và hidden attribute, dùng chung helper với các luồng khác.
- Khi nào dùng: Lịch áp dụng đổi gói, attribute sau khi đổi plan.
- Bằng chứng: `src/Membership/BoApi/Services/Jobs/MemberPlanChangeJob.cs:60`, `:235` (codex đã mở); nguồn jira YS-12386
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-plan-change-006 · Được phép đổi gói tách khỏi chiều thay đổi giá
- Điều cần biết: PriceMatrixUpgradeMaps quyết định gói đích được phép; chiều Upgrade/Downgrade/Neutral phân loại riêng theo giá niêm yết quy về năm (GetAnnualisedPrice: Monthly nhân 12 rồi so với Annual).
- Khi nào dùng: Hiển thị hoặc submit đổi gói, xác định upgrade hay downgrade.
- Bằng chứng: `src/Membership/BoApi/Services/Helper/PlanChangeEligibility.cs:44`, `src/Membership/BoApi/Services/Implement/MembershipPackageService.cs:679` (codex đã mở); nguồn jira YS-12381
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-plan-change-007 · Backend đổi gói không gửi email nào
- Điều cần biết: `ScheduleDowngrade` chỉ ghi bản ghi Pending và `MemberPlanChangeJob` chỉ đổi gói, không gọi email; `GlobalConstant` và `MembershipEmailService` trên origin/dev không có template plan change hay downgrade. Story YS-12146 yêu cầu email xác nhận lúc submit; lúc job áp dụng downgrade thì không có email riêng, chỉ có email renew ở kỳ sau.
- Khi nào dùng: QA hỏi email downgrade hay upgrade, thiếu email xác nhận đổi gói.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipStripeService.PlanChange.cs:116` (gọi `ScheduleDowngrade`, định nghĩa ở `:130`; file không có chữ Email nào); `src/Membership/BoApi/Services/Jobs/MemberPlanChangeJob.cs`; git grep origin/dev ngày 2026-12-16; story YS-12146 phần Email đọc qua Jira (session 4a0e540a). Người dùng có nhắc đã nhận một email sau downgrade, nguồn chưa rõ.
- Độ tin cậy: đã xác minh
- Số lần gặp: 2 · Kiểm tra lần cuối: 2026-12-22

## K-plan-change-008 · UpgradeMembership của Back Office xử lý cả ba chiều đổi gói
- Điều cần biết: Downgrade chỉ đặt lịch (`ScheduleDowngradeResponse`, `IsDowngrade`); neutral áp dụng ngay, không thu tiền và gỡ thành viên bị bỏ; response là `MembershipStripeCreditModel` thay cho `Guid`, kể cả upgrade. Story YS-12146 ghi giá bằng nhau coi là downgrade, còn code xử lý neutral riêng.
- Khi nào dùng: đổi gói từ Back Office, FE gọi `UpgradeMembership`, QA hỏi đổi gói ngang giá.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:4093`; PR 2322 đã merge vào dev
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-31

## K-plan-change-009 · Upgrade qua Back Office thiếu các bước bảo vệ của Booking Website
- Điều cần biết: Nhánh upgrade của `UpgradeMembership` không kiểm lại giá client gửi và không gỡ thành viên bị bỏ. Khi tạo giao dịch thu tiền (Direct Debit) không được, gói đã đổi vẫn được lưu và API chỉ trả lỗi (`PaymentFailed`), trong khi Booking Website khôi phục gói cũ.
- Khi nào dùng: upgrade qua Back Office, thu tiền lỗi, so Back Office với Booking Website.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:4197`; `src/Membership/BoApi/Services/Implement/MembershipStripeService.cs:1069`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-31

## K-plan-change-010 · Neutral đặt giao dịch về 0 và Success
- Điều cần biết: Đổi gói neutral ở cả Back Office và Booking Website gọi `SettleWithoutPayment`, đặt số tiền của giao dịch về 0 và trạng thái `Success`. Nếu member còn khoản upgrade chưa trả thì khoản đó có thể mất (chưa chạy thử).
- Khi nào dùng: đổi gói ngang giá khi còn khoản chưa trả.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.PlanChange.cs:257`
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-31
