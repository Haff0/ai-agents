# Delete member job

## K-delete-member-job-001 · Phạm vi DeleteMemberJob
- Điều cần biết: DeleteMemberJob chỉ chọn lead tạo cách đây 1-7 ngày, AccountStatus Inactive, không billing, không part payment (OnHold là POA chưa trả nên bị loại có chủ ý), rồi gọi HardDeleteMember với kiểm tra hợp lệ bị tắt; nới điều kiện có thể xóa nhầm thành viên cũ.
- Khi nào dùng: Sửa DeleteMemberJob, member bị xóa nhầm, POA, OnHold.
- Bằng chứng: `src/Membership/BoApi/Services/Jobs/MembershipJob.cs:563` (codex đã mở); nguồn jira YS-12560, yc-962
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
