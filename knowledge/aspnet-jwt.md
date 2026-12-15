# Aspnet jwt

## K-aspnet-jwt-001 · JwtBearer MapInboundClaims đổi tên claim ngắn
- Điều cần biết: Trong ASP.NET Core JwtBearer, MapInboundClaims mặc định true nên claim ngắn (sub, email, unique_name) bị đổi sang URI ClaimTypes (NameIdentifier, Email, Name); tra bằng chuỗi sub hay email trả null. Đặt MapInboundClaims = false thì mọi chỗ đang đọc ClaimTypes.NameIdentifier hay User.Identity.Name sẽ gãy.
- Khi nào dùng: Nâng cấp .NET, lỗi 401 hoặc lấy sai user id từ JWT, tích hợp OIDC với AddJwtBearer.
- Bằng chứng: https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.authentication.jwtbearer.jwtbeareroptions.mapinboundclaims; nguồn jira yt-2559
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
