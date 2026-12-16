# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261216-001
- Tier: project; Repo: Membership; Topic: testing
- Fact: Thay K-testing-001: nhánh dev đã có project test BoApi/BoApi.Tests (xUnit 2.9.3 chạy VSTest, net10.0, tham chiếu BoApi.csproj, có trong BoApi.sln), hiện chỉ 5 test cho MembershipMemberController. CI bitbucket-pipelines.yml chỉ build + Sonar, không chạy dotnet test. Repo chưa có .editorconfig hay Directory.Build.props.
- When: Viết hoặc tổ chức unit test cho Membership, đánh giá mức kiểm chứng, cấu hình CI chạy test
- Evidence: `src/Membership/BoApi/BoApi.Tests/BoApi.Tests.csproj` (origin/dev), commit b2423aad, `src/Membership/bitbucket-pipelines.yml:18`
- Source: thread

## KI-20261216-002
- Tier: project; Repo: Membership; Topic: testing
- Fact: 38 file trong Services inject CustomerDbContext cụ thể (không qua interface) và có khoảng 243 chỗ gọi DateTime.Now/UtcNow trực tiếp; unit test thuần chỉ dễ với các static helper trong Services/Helper (PlanChangeEligibility, DirectDebitChangeEligibility, ReturnUrlValidator...), còn service cần DbContext thật hoặc in-memory.
- When: Chọn chỗ bắt đầu viết test cho Membership, cần giả lập thời gian hay DB
- Evidence: `src/Membership/BoApi/Services/Implement/DirectDebitChangeService.cs:21`, `src/Membership/BoApi/Services/Helper/PlanChangeEligibility.cs:22`
- Source: thread
