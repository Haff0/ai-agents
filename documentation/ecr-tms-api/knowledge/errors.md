# Xử lý lỗi

## K-errors-001 · PersistenceException không được map, lỗi trùng khoá ra 500
- Điều cần biết: `RunInTransactionAsync` bọc lỗi DB thành `PersistenceException`, còn `GlobalExceptionHandler` chỉ map `DbUpdateException` trùng khoá sang 409 chứ không map loại bọc này. Muốn trả lỗi nghiệp vụ thì handler hoặc repository phải tự bắt, như `ReplaceAsync` bắt trùng `Serial`. Chưa kiểm bằng runtime.
- Khi nào dùng: Thêm thao tác ghi mới, điều tra lỗi 500 khi ghi.
- Bằng chứng: `src/ecr-tms-api/ECR.TMS.API/Common/GlobalExceptionHandler.cs:72`; `src/ecr-tms-api/ECR.TMS.INFRASTRUCTURE/Persistence/Repositories/DeviceRepository.cs:794`, `:203`
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-23
