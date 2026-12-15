# Hidden attribute

## K-hidden-attribute-001 · Map hidden attribute thêm thẳng vào DbSet cần MemberId
- Điều cần biết: CreateMembershipAttributeMemberMapWithHiddenAttribute không gán MemberId; thêm thẳng vào AttributeMemberMaps (UpdateMemberForStripe) sẽ có MemberId rỗng, lỗi FK, HTTP 500 khi package có HiddenAttributeIds. Cần xem code đã sửa chưa.
- Khi nào dùng: Upgrade bị 500, package có hidden attribute.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:493`; lỗi MemberId theo log ys-12501, chưa kiểm đã sửa chưa; nguồn jira ys-12501
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
