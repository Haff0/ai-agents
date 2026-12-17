# Email

## K-email-001 · AddEmails() bắt buộc SendGrid:ApiKey và ba nhóm setting, thiếu thì host không khởi động
- Điều cần biết: `AddEmails()` ném `InvalidOperationException` khi thiếu `SendGrid:ApiKey`, và dùng `ValidateOnStart` cho `Email` (`SupportAddress`), `Alerts` (`Email`), `Portal` (`BaseUrl` phải là https). Thiếu bất kỳ giá trị nào thì host không khởi động, kể cả health endpoint, dù chưa luồng nào gửi mail. Trước khi thay instance UAT hoặc production phải cấp key (AWS Secrets Manager, S41) và đủ ba nhóm setting; local dùng user secrets (csproj đã có `UserSecretsId`).
- Khi nào dùng: Deploy hoặc rollback API ecr-tms-api sau khi thêm gửi email; API không lên sau khi nâng bản; thêm cấu hình email mới.
- Bằng chứng: `src/ecr-tms-api/ECR.TMS.API/Emails/EmailServiceCollectionExtensions.cs:25-52`; `src/ecr-tms-api/ECR.TMS.API/ECR.TMS.API.csproj:8`; PR #6 comment 927892866; nguồn jira ys-12596
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-17
