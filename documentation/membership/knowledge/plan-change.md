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
