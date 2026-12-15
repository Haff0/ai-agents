# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261215-001
- Tier: general; Repo: -; Topic: cors
- Fact: Khi API trả 500 do exception chưa bắt mà không kèm Access-Control-Allow-Origin, trình duyệt chặn response và HttpClient phía FE chỉ thấy status 0 Unknown Error; replay request ngoài trình duyệt để thấy status thật.
- When: FE báo 0 Unknown Error, nghi lỗi CORS.
- Evidence: unverified: tái hiện một lần khi replay request; hành vi CORS chuẩn của trình duyệt
- Source: jira dep-331

## KI-20261215-002
- Tier: general; Repo: -; Topic: aspnet-jwt
- Fact: Trong ASP.NET Core JwtBearer, MapInboundClaims mặc định true nên claim ngắn (sub, email, unique_name) bị đổi sang URI ClaimTypes (NameIdentifier, Email, Name); tra bằng chuỗi sub hay email trả null. Đặt MapInboundClaims = false thì mọi chỗ đang đọc ClaimTypes.NameIdentifier hay User.Identity.Name sẽ gãy.
- When: Nâng cấp .NET, lỗi 401 hoặc lấy sai user id từ JWT, tích hợp OIDC với AddJwtBearer.
- Evidence: https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.authentication.jwtbearer.jwtbeareroptions.mapinboundclaims
- Source: jira yt-2559
