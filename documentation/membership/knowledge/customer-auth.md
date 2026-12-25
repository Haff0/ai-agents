# Xác thực khách trên member website

## K-customer-auth-001 · Lấy id khách từ token, không từ header X-User-Name
- Điều cần biết: Action cho member website phải lấy id khách bằng `IUserResolverService.GetUserId` (claim `NameIdentifier`), không đọc header `X-User-Name` do client gửi. `UpdateCustomer` đã làm theo cách này (YC-974) và có test header giả mạo.
- Khi nào dùng: Thêm endpoint website cần biết khách đang đăng nhập, dùng `AuthorizeV2`, rà lỗi IDOR.
- Bằng chứng: `src/Membership/BoApi/BoApi/Controllers/MembershipMemberController.cs:626`; `src/Membership/BoApi/Common/Helpers/UserResolverService.cs:42`; `src/Membership/BoApi/Tests/BoApi.UnitTests/CustomerAuth/UpdateCustomerTests.cs:32`; commit b2423aad; nguồn jira ys-12650
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-23
