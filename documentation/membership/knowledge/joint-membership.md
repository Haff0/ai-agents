# Joint membership (lead và secondary)

## K-joint-membership-001 · Chưa có chức năng đổi lead; mọi thứ gắn với Id của lead
- Điều cần biết: `LeadMember` chỉ được gán lúc tạo member (thành viên đầu tiên là lead); các member khác trỏ về lead qua `JointMemberId`. Charge (`MemberCharges`), thẻ (`MemberCards`), `MemberPlanChanges.LeadMemberId` (FK `Restrict`) và tra cứu Stripe/email (`LeadMember == true && Id == charge.MemberId`) đều gắn với Id của lead. Không có ràng buộc DB nào bảo đảm mỗi nhóm đúng một lead.
- Khi nào dùng: đổi primary account holder, swap lead, tách hoặc hạ cấp joint membership, tìm lead của một nhóm.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:1787`; `src/Membership/BoApi/Services/Implement/MembershipStripeService.cs:104`; `src/Membership/BoApi/Entities/Migrations/CustomerDb/CustomerDbContextModelSnapshot.cs:3621`
- Độ tin cậy: đã xác minh
- Số lần gặp: 2 · Kiểm tra lần cuối: 2026-12-15

## K-joint-membership-002 · BO upgrade chỉ tạo joint member khi payload có member phụ
- Điều cần biết: BO UpgradeMembership -> UpdateMemberForStripe chỉ tạo joint member khi CustomerInfo có hơn 1 phần tử và phần tử sau có MemberId rỗng; member mới nhận JointMemberId = lead.
- Khi nào dùng: Upgrade individual lên joint qua BO, joint member thiếu sau thanh toán.
- Bằng chứng: `src/Membership/BoApi/DTOs/MembershipMemberModel.cs:590`; điều kiện tạo joint member theo log ys-12488; nguồn jira ys-12488
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
