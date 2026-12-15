# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261215-001
- Tier: project; Repo: overview; Topic: membership-proxy
- Fact: MembershipWebsiteProxyController ở Ticketing nhận mọi route api/Members/Website/{*path} (GET/POST/PUT/DELETE) và chuyển tiếp sang Membership API. MembershipAuthController không có API đăng nhập hay đăng ký riêng, chỉ POST api/Members/Website/Auth/ResetPassword nhận password trong body rồi gọi nội bộ CustomerSignIn.
- When: Debug lỗi trên trang web Membership, truy route /api/Members/Website, rà endpoint auth.
- Evidence: `src/Ticketing/BoApi/BoApi/Controllers/MembershipWebsiteProxyController.cs:14`, `src/Membership/BoApi/BoApi/Controllers/MembershipAuthController.cs:14` (agy đã mở)
- Source: jira yt-2615

## KI-20261215-002
- Tier: project; Repo: overview; Topic: ef-migration
- Fact: Directory.Build.props và Directory.Build.targets ở gốc workspace loại mọi Migrations/**/*.cs (trừ ModelSnapshot) khỏi project Entities, nên build thường báo 0 lỗi mà không biên dịch migration; muốn kiểm compile migration phải tắt import hai file này (-p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false).
- When: Thêm hoặc sửa EF migration và cần xác nhận nó compile.
- Evidence: `Directory.Build.props:6`, `Directory.Build.targets:1` (agy đã mở)
- Source: jira yt-2559
