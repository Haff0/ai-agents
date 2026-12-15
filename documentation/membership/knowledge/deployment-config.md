# Deployment config

## K-deployment-config-001 · Key appsettings mới không tự lên server
- Điều cần biết: Pipeline xóa appsettings.json khỏi bản publish, nên key cấu hình mới phải thêm tay vào config từng server.
- Khi nào dùng: Thêm key cấu hình mới, tính năng chạy local nhưng không chạy trên UAT.
- Bằng chứng: `src/Membership/bitbucket-pipelines.yml:32`; nguồn jira ys-12529
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-deployment-config-002 · Tag deploy UAT lấy zip mới nhất trên S3, không build branch
- Điều cần biết: Tag `API-DEPLOY-<CLIENT>-UAT` không build code: script deploy của client chỉ lấy file zip mới nhất trong S3 prefix `Membership-API/`. Muốn đưa một branch lên UAT phải push tag `API-BUILD-UAT` (build + upload S3) trên commit đó trước, rồi mới push tag deploy của client; tag `all-mem-uat-*` build và deploy mọi site membership UAT trong một lần. PR và branch `dev` chỉ chạy Sonar, không deploy.
- Khi nào dùng: Đưa branch hoặc PR lên UAT để test, UAT vẫn chạy code cũ sau khi push tag deploy.
- Bằng chứng: `src/Membership/bitbucket-pipelines.yml:70` (API-BUILD-UAT), `:119` (API-DEPLOY-CADW-UAT), `:23` (all-mem-uat-*), `:210` (pull-requests/branches chỉ Sonar); `src/Membership/Scripts/Membership-CADW.ps1:10`; nguồn session 7593b962
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
