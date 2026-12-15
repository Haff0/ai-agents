# Knowledge index: kiến thức dự án Ticketing

<!-- generated-by: ai/tools/Get-KnowledgeCandidates.py --write-index; không sửa tay -->

Mỗi thẻ một dòng: chỉ mở file chủ đề của thẻ liên quan đến việc đang làm.

## [auth](auth.md)

- `K-auth-001` Quy ước claim JWT của Ticketing: Lỗi 401 sau đăng nhập, sửa filter phân quyền, đăng nhập Azure AD (bearer2).

## [ef-migration](ef-migration.md)

- `K-ef-migration-001` Thứ tự Database.Migrate() và SqlException bị nuốt: Viết migration chéo giữa Stock/Ticketing và Main DB, app chạy nhưng migration không áp dụng.
- `K-ef-migration-002` MigrationsModelDiffer tùy biến của hai Transaction DbContext: Tạo migration cho hai Transaction DbContext, PendingModelChangesWarning, migration tự sinh DropForeignKey/CreateIndex.

## [hotfix-branches](hotfix-branches.md)

- `K-hotfix-branches-001` Nhánh hotfix khách hàng còn netcoreapp3.1, chưa có Redis: Backport hoặc cherry-pick vào nhánh hotfix khách hàng. _(suy luận)_

## [logging](logging.md)

- `K-logging-001` Serilog đẩy toàn bộ HTTP session lên CloudWatch, chỉ che password: Thêm endpoint auth cần che mật khẩu trong log, rà rò dữ liệu auth trong log.

## [main-db](main-db.md)

- `K-main-db-001` Số order sinh bằng main.GenOrderNo: Lỗi sinh OrderNo, GenOrderNo, procedure sau khi tách Main DB.
- `K-main-db-002` Synonym giữ stored procedure cũ chạy sau khi tách Main DB: Report hoặc procedure lỗi invalid object sau khi tách Main DB; thêm synonym cho bảng mới chuyển.
- `K-main-db-003` Tên DbSet bảng report là số nhiều: QA không tìm thấy bảng report, tìm bảng report sau khi tách Main DB. _(suy luận)_
- `K-main-db-004` Đọc Main qua IMainReferenceService; UnitOfWork lưu hai transaction: Viết query hoặc ghi dữ liệu chạm cả bảng Main lẫn bảng Stock/Ticketing.
- `K-main-db-005` SqsBackgroundService chạy ở mọi môi trường; seed Main DB: Trước khi chạy BoApi local trên config môi trường chung, vận hành seed hoặc drop bảng chuyển sang Main.
