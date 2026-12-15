# Kiểm thử (membership)

## K-testing-001 · Solution Membership chưa có project test
- Điều cần biết: không tìm thấy file `*Test*.csproj` nào trong `src/Membership`, nên solution không có unit test. Yêu cầu nghiệm thu có unit test phải tạo project mới, và việc này thay đổi cấu trúc solution. Kiểm chứng của task chỉ có build qua fast-build.
- Khi nào dùng: task yêu cầu unit test cho Membership, hoặc đánh giá mức độ kiểm chứng của một thay đổi.
- Bằng chứng: `src/Membership/`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14

## K-testing-002 · CustomerDbContext.SaveChanges() ghi đè CreatedDate
- Điều cần biết: CustomerDbContext.SaveChanges() luôn đặt CreatedDate = now; seed dữ liệu có ngày cũ trong test thì gọi SaveChanges(true).
- Khi nào dùng: Test cần lùi ngày tạo.
- Bằng chứng: `src/Membership/BoApi/Entities/CustomerDbContext.cs:136`, `:170` (chỉ override `SaveChanges()` không tham số); log yc-962; nguồn jira yc-962
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
