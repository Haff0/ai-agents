# Đường truy vấn database của dự án: UAT đi qua `haff`

> Bổ sung cho `ai/rules/database-access.md`; mọi quy tắc ở đó (chỉ SELECT, chỉ qua runner, không đọc thư mục connect) vẫn áp dụng nguyên.

`haff` là SQL Server local của người dùng. Nó đọc database UAT của các client qua linked server và synonym.

## Chọn `-Env`

| Cần gì | `-Env` |
|---|---|
| Dữ liệu bảng hoặc view của UAT `arm`, `awc`, `cadw`, `gwr`, `hcc`, `lner`, `ontc`, `sr`, `tfw`, `via` | `haff` |
| `cadwpre`, `lnerpre`, `ontcpre`, `tfwpre`, `cadwtmp` (không có trên `haff`) | đúng tên môi trường đó |
| Stored procedure, index, constraint và metadata khác (synonym chỉ trỏ tới bảng và view) | đúng tên client |

- `haff` chưa có trong danh sách connection, `haff` lỗi, hoặc không có synonym của client ở database cần dùng: báo người dùng và hỏi có đi thẳng tới client không; không tự đổi đường.
- Lỗi `no login-mapping exists`: linked server của client đó thiếu `User ID`; nhờ người dùng chạy lại bước 2 ở mục "Thiết lập" với `-Env <client> -Recreate`.
- Người dùng chưa nói client nào thì hỏi. Chỉ truy vấn nhiều client khi người dùng yêu cầu.

## Cách gọi tên

| Database trên `haff` | `-Database` | Chứa |
|---|---|---|
| `UAT_Ticketing` (mặc định) | `DbName` | Ticketing |
| `UAT_Stock` | `DbStockName` | Stock |
| `UAT_Customer` | `DbCustomerName` | Customer |
| `UAT_Tms` | `DbTmsName` | ECR TMS (synonym ở schema `DLSPA_dbo`) |

Mỗi bảng là synonym `<CLIENT>_<schema>.<Table>`, ví dụ `HCC_tickets.<Table>`. Cần hai loại database trong một câu thì viết đủ ba phần, ví dụ `[$(DbCustomerName)].HCC_customer.<Table>`.

## Viết query

- Xem client và schema đang có:

  ```sql
  SELECT s.name AS client_schema, COUNT(*) AS synonyms
  FROM sys.synonyms AS y
  JOIN sys.schemas AS s ON s.schema_id = y.schema_id
  GROUP BY s.name
  ORDER BY s.name;
  ```

- Tìm bảng: lọc `sys.synonyms` theo `name`, chỉ lấy tên schema và tên synonym.
- Xem cột của một bảng: `SELECT TOP (0) * FROM HCC_tickets.<Table>;` (runner in danh sách cột).
- So sánh nhiều client: `UNION ALL`, mỗi nhánh có cột hằng ghi tên client.
- Dữ liệu đi qua mạng: luôn có `WHERE` và `TOP`. Join giữa hai client hoặc hai database có thể kéo cả bảng về; lấy từng phía rồi so sánh nếu chậm. Cần lâu hơn 60 giây thì tăng `-TimeoutSec`.
- Ghi rõ kết quả lấy từ client nào.

## Cấm

- Không truy vấn `sys.servers`, `sys.linked_logins`, cột `base_object_name` của `sys.synonyms` hay database `LinkAdmin`: chúng lộ địa chỉ server, tài khoản hoặc tên database mà runner vốn che.
- Không viết tên bốn phần `[linked server].[database].[schema].[object]`; chỉ đi qua synonym.

## Giới hạn

- Kiểm tra quyền ghi, kiểm tra cuối và `ROLLBACK` của runner chỉ xét login và log trên `haff`, **không xét phía UAT**. Không thấy cảnh báo quyền ghi không có nghĩa tài khoản UAT của linked server chỉ đọc. Phía UAT hiện chỉ được bộ lọc `SELECT` bảo vệ.
- Synonym không tự cập nhật. Thiếu bảng mới thì nhờ người dùng chạy `EXEC LinkAdmin.dbo.SyncUat;`.

## Thiết lập (chỉ người dùng chạy)

1. `Sql/ai/2026-12-03/haff-uat-client-schema.sql` trong SSMS trên `haff`.
2. `Sql/haff/New-HaffUatSetup.ps1 -Env <danh sách client UAT>`, rồi chạy SQL được chép vào clipboard.
3. `Sql/haff/create-haff-reader.sql`: tạo login chỉ đọc `ai_readonly` trên `haff`.
4. Tạo file connect tên `haff.ro` trong thư mục connect: dòng kết nối như các file khác (login `ai_readonly`) và ba `:setvar` `DbName`, `DbStockName`, `DbCustomerName` theo bảng trên.
5. `pwsh ai/tools/db/Update-DbConnectionList.ps1`.

Thư mục `Sql/` không nằm trong Git: máy khác phải tự có các script này.
