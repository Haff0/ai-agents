# Hard delete

## K-hard-delete-001 · HardDeleteMember chạy trong một transaction
- Điều cần biết: HardDeleteMember xóa member chính, joint member và dữ liệu liên quan trong một transaction có XACT_ABORT ON, lỗi ở câu SQL nào cũng rollback cả thao tác (log yc-960 ghi không có transaction là trạng thái cũ). Thêm bảng cần xóa thì giữ trong transaction và rà FK.
- Khi nào dùng: Sửa xóa cứng member, joint member, bảng mới có FK tới Members.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:3763` (codex đã mở); nguồn jira YS-12560
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
