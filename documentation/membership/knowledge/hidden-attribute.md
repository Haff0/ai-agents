# Hidden attribute

## K-hidden-attribute-001 · Map hidden attribute thêm thẳng vào DbSet cần MemberId
- Điều cần biết: CreateMembershipAttributeMemberMapWithHiddenAttribute không gán MemberId; thêm thẳng vào AttributeMemberMaps (UpdateMemberForStripe) sẽ có MemberId rỗng, lỗi FK, HTTP 500 khi package có HiddenAttributeIds. Cần xem code đã sửa chưa.
- Khi nào dùng: Upgrade bị 500, package có hidden attribute.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:493`; lỗi MemberId theo log ys-12501, chưa kiểm đã sửa chưa; nguồn jira ys-12501
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-hidden-attribute-002 · Hotfix cadw DEP-348 thiếu hidden attribute ở nhiều luồng
- Điều cần biết: Commit b73afb1c (YS-12504) có trên dev nhưng chưa có trên `hotfix/cadw/DEP-348`: ở hotfix, `MembershipMemberService` chỉ gọi `CreateMembershipAttributeMemberMapWithHiddenAttribute` ở 2 chỗ, dev gọi 5 chỗ. Theo thread, hotfix chỉ gán hidden attribute ở `CreateMemberForStripe` và `StripePurchaseMembership`; `CreateMember` (BO), `UpdateMemberForStripe`, `CreateUpdateMemberAttribute` thì không.
- Khi nào dùng: Member tạo từ BO thiếu hidden attribute trên Pre/prelive, so sánh hotfix cadw với dev.
- Bằng chứng: git grep MembershipMemberService.cs: origin/hotfix/cadw/DEP-348 dòng 1755, 3756; origin/dev dòng 341, 1312, 1810, 2218, 3691; `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:325`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16
