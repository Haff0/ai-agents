# Kiểm thử (membership)

## K-testing-001 · Có project test BoApi.Tests nhưng CI không chạy test
- Điều cần biết: Từ commit b2423aad (2026-12-10), origin/dev có `BoApi/BoApi.Tests` (xUnit 2.9.3, net10.0, tham chiếu `BoApi.csproj`, có trong `BoApi.sln`), mới có 5 test cho `MembershipMemberController`. `bitbucket-pipelines.yml` chỉ build và chạy Sonar, không chạy `dotnet test`. Nhánh cắt trước commit này chưa có project test.
- Khi nào dùng: Viết hoặc tổ chức unit test cho Membership, đánh giá mức kiểm chứng của một thay đổi, cấu hình CI chạy test.
- Bằng chứng: origin/dev:BoApi/BoApi.Tests/BoApi.Tests.csproj (chưa có ở checkout dev cục bộ), commit b2423aad; `src/Membership/bitbucket-pipelines.yml:18`
- Độ tin cậy: đã xác minh
- Số lần gặp: 2 · Kiểm tra lần cuối: 2026-12-16

## K-testing-002 · CustomerDbContext.SaveChanges() ghi đè CreatedDate
- Điều cần biết: CustomerDbContext.SaveChanges() luôn đặt CreatedDate = now; seed dữ liệu có ngày cũ trong test thì gọi SaveChanges(true).
- Khi nào dùng: Test cần lùi ngày tạo.
- Bằng chứng: `src/Membership/BoApi/Entities/CustomerDbContext.cs:136`, `:170` (chỉ override `SaveChanges()` không tham số); log yc-962; nguồn jira yc-962
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-testing-003 · Service phụ thuộc CustomerDbContext cụ thể và DateTime trực tiếp
- Điều cần biết: Khoảng 40 file trong `BoApi/Services` inject `CustomerDbContext` cụ thể (không qua interface) và có hơn 200 chỗ gọi `DateTime.Now`/`UtcNow` trực tiếp. Unit test thuần dễ nhất với static helper trong `Services/Helper` (ví dụ `PlanChangeEligibility`, `DirectDebitChangeEligibility`); service cần DbContext thật hoặc in-memory.
- Khi nào dùng: Chọn chỗ bắt đầu viết test cho Membership, cần giả lập thời gian hay DB.
- Bằng chứng: `src/Membership/BoApi/Services/Implement/DirectDebitChangeService.cs:21`; `src/Membership/BoApi/Services/Helper/PlanChangeEligibility.cs:22`; rg ngày 2026-12-16: 43 file, 216 chỗ
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16
