# Danh sách connection database

> Sinh bởi `ai/tools/db/Update-DbConnectionList.ps1` từ **tên file** trong `Sql/base-ecr/base`. Chỉ sửa tay cột "Ghi chú"; các phần khác bị ghi đè.

**Không ai (AI) được mở, đọc, tìm trong, chép hay sửa bất kỳ file nào trong thư mục đó.** File connect chỉ được runner dùng để kết nối ngay trước khi chạy script:

```powershell
pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env <env> -File Sql/ai/<yyyy-MM-dd>/<script>.sql
```

Quy tắc đầy đủ: `ai/rules/database-access.md`.

## 15 môi trường

| `-Env` | Login chỉ đọc | Ghi chú (client, loại môi trường) |
|---|---|---|
| `arm` | chưa |  |
| `awc` | chưa |  |
| `cadw` | chưa |  |
| `cadwpre` | chưa |  |
| `cadwtmp` | chưa |  |
| `gwr` | chưa |  |
| `hcc` | chưa |  |
| `lner` | chưa |  |
| `lnerpre` | chưa |  |
| `ontc` | chưa |  |
| `ontcpre` | chưa |  |
| `sr` | chưa |  |
| `tfw` | chưa |  |
| `tfwpre` | chưa |  |
| `via` | chưa |  |
