# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261217-001
- Tier: project; Repo: ecr-tms-api; Topic: email
- Fact: AddEmails() bắt buộc SendGrid:ApiKey và ValidateOnStart cho Email, Alerts, Portal: thiếu bất kỳ giá trị nào host không khởi động, kể cả health endpoint, dù chưa luồng nào gửi mail. Trước khi thay instance UAT hoặc production phải cấp key (AWS Secrets Manager, S41) và đủ ba nhóm setting; local dùng user secrets (csproj đã có UserSecretsId).
- When: deploy hoặc rollback API ecr-tms-api sau khi thêm gửi email; API không lên sau khi nâng bản; thêm cấu hình email mới
- Evidence: `src/ecr-tms-api/ECR.TMS.API/Emails/EmailServiceCollectionExtensions.cs:48-53`, PR #6 comment 927892866
- Source: YS-12596
