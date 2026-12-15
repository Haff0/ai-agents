# Membership proxy

## K-membership-proxy-001 · Route /api/Members/Website đi qua proxy ở Ticketing
- Điều cần biết: MembershipWebsiteProxyController ở Ticketing nhận mọi route api/Members/Website/{*path} (GET/POST/PUT/DELETE) và chuyển tiếp sang Membership API. MembershipAuthController không có API đăng nhập hay đăng ký riêng, chỉ POST api/Members/Website/Auth/ResetPassword nhận password trong body rồi gọi nội bộ CustomerSignIn.
- Khi nào dùng: Debug lỗi trên trang web Membership, truy route /api/Members/Website, rà endpoint auth.
- Bằng chứng: `src/Ticketing/BoApi/BoApi/Controllers/MembershipWebsiteProxyController.cs:14`, `src/Membership/BoApi/BoApi/Controllers/MembershipAuthController.cs:14` (agy đã mở); nguồn jira yt-2615
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
