# Main db

## K-main-db-001 · Membership đọc SaleChannels/Branches từ Main DB
- Điều cần biết: Membership chỉ còn 2 truy vấn SQL trực tiếp sang Main DB qua ConnectionStrings:MainConnection: GetListStartingPackage đọc [main].SaleChannels, GetBranchName đọc [main].[Branches] (truyền Guid? thẳng vào AddWithValue nên lỗi thiếu @BranchId khi null). MembershipLocalizationService chỉ ghi Localizations của Membership, đã bỏ sync sang Ticketing/Stock. Migration cũ Add_MemberActivities_Report vẫn dùng TicketingConnection chèn vào bảng tickets đã chuyển sang Main.
- Khi nào dùng: API StartingPackages hoặc GetMemberActivitiesByMemberId lỗi, cấu hình MainConnection, chạy migration trên DB mới.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/MembershipPackageService.cs:756`, `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:3132`, `src/Membership/BoApi/Entities/Migrations/CustomerDb/20230427032338_Add_MemberActivities_Report.cs:11` (agy đã mở); nguồn jira yt-2615
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
