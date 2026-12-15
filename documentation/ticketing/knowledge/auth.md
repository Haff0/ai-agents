# Auth

## K-auth-001 · Quy ước claim JWT của Ticketing
- Điều cần biết: JWTHelper ghi sub = accountId và ClaimTypes.Name = userName; với MapInboundClaims mặc định, sub thành ClaimTypes.NameIdentifier mà UserResolverService.GetUserId và các CustomAuthorize filter đọc, GetEmailUser đọc Identity.Name. TicketingAuthController truyền chuỗi literal Settings.DEFAULT_AZURE_AD_ROLE làm role (bug sẵn có).
- Khi nào dùng: Lỗi 401 sau đăng nhập, sửa filter phân quyền, đăng nhập Azure AD (bearer2).
- Bằng chứng: `src/Ticketing/BoApi/DTOs/Helpers/JWTHelper.cs:15`, `src/Ticketing/BoApi/Common/Helpers/UserResolverService.cs:18`, `src/Ticketing/BoApi/BoApi/Controllers/TicketingAuthController.cs:528` (agy đã mở); nguồn jira yt-2559
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
