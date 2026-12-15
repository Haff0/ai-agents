# File upload

## K-file-upload-001 · AmazonS3Service.UploadObject nuốt mọi lỗi S3
- Điều cần biết: AmazonS3Service.UploadObject nuốt mọi exception của PutObjectAsync rồi trả HttpStatusCode == OK; FilesController.UploadFile chỉ báo Upload failed, muốn biết nguyên nhân phải thêm log.
- Khi nào dùng: BO báo Upload failed khi upload file, S3.
- Bằng chứng: `src/Stock/BoApi/Common/Helpers/AmazonS3Service.cs:155` (subagent đã mở); nguồn jira dep-343
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
