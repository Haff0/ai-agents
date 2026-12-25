# Danh sách connection database

> Sinh bởi `ai/tools/db/Update-DbConnectionList.ps1` từ **tên file** trong `Sql/base-ecr/base`. Chỉ sửa tay cột "Ghi chú"; các phần khác bị ghi đè.

**Không ai (AI) được mở, đọc, tìm trong, chép hay sửa bất kỳ file nào trong thư mục đó.** File connect chỉ được runner dùng để kết nối ngay trước khi chạy script:

```powershell
pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env <env> -File Sql/ai/<yyyy-MM-dd>/<script>.sql
```

Quy tắc đầy đủ: `ai/rules/database-access.md`.

## 17 môi trường

| `-Env` | Login chỉ đọc | Ghi chú (client, loại môi trường) |
|---|---|---|
| `arm` | chưa | UAT; truy vấn qua `haff` |
| `awc` | chưa | UAT; truy vấn qua `haff` |
| `cadw` | chưa | UAT; truy vấn qua `haff` |
| `cadwpre` | chưa |  |
| `cadwtmp` | chưa | Bản UAT cũ, dữ liệu đã làm mờ |
| `dtms` | chưa |  |
| `gwr` | chưa | UAT; truy vấn qua `haff` |
| `haff` | có | SQL Server local; cửa truy vấn UAT (`ai-project/db-access.md`) |
| `hcc` | chưa | UAT; truy vấn qua `haff` |
| `lner` | chưa | UAT; truy vấn qua `haff` |
| `lnerpre` | chưa |  |
| `ontc` | chưa | UAT; truy vấn qua `haff` |
| `ontcpre` | chưa |  |
| `sr` | chưa | UAT; truy vấn qua `haff` |
| `tfw` | chưa | UAT; truy vấn qua `haff` |
| `tfwpre` | chưa |  |
| `via` | chưa | UAT; truy vấn qua `haff` |
