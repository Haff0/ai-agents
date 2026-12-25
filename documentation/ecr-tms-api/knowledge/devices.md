# Device

## K-devices-001 · Luật nghiệp vụ device nằm trong DeviceRepository
- Điều cần biết: Luật register, update, đổi trạng thái và config của device nằm trong `DeviceRepository` (Infrastructure), ngay trong các hàm ghi và hàm private của nó. `DeviceCommandHelpers` ở Application chỉ còn được nhắc trong code đã comment, sửa ở đó không có tác dụng.
- Khi nào dùng: Sửa luật register, update, đổi trạng thái hoặc config của device.
- Bằng chứng: `src/ecr-tms-api/ECR.TMS.INFRASTRUCTURE/Persistence/Repositories/DeviceRepository.cs:850`; `src/ecr-tms-api/ECR.TMS.APPLICATION/Devices/Common/DeviceCommandHelpers.cs:8`
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-23
