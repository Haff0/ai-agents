# Gift Aid (membership)

## K-gift-aid-001 · Unique index GiftAidAllocations chỉ có ở nhánh YC-968
- Điều cần biết: nhánh `bugfix/YC-968-Fix-gift-aid-allocation-compliance` (PR #2300, chưa merge) thêm unique index trên `GiftAidAllocations(SourceType, SourceId)`, lọc `Active = 1 AND SourceType = 'membership_payment'`. Index này chưa có trong `src/Membership` hiện tại. Nếu UAT hay production đã có allocation trùng thì migration sẽ lỗi, nên phải kiểm trùng trước bằng SELECT.
- Khi nào dùng: deploy migration Gift Aid, hoặc review PR #2300.
- Bằng chứng: `documentation/jira-tasks/jt-Membership/yc-968/log.md`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14
