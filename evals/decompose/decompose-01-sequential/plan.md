# Sequential feature with a migration

- **Trạng thái:** approved

## 1. Mục tiêu
Add a table and an API for it.

### Phase 1 — Domain model
- **Việc:** Add the entity.
- **File/Project đụng tới:** `Hrm.Domain/Widgets/*`
- **Kiểm chứng:** unit tests for the state machine.
- **Độ phức tạp ước tính:** 2

### Phase 2 — Migration
- **Việc:** Add the EF migration for the entity.
- **File/Project đụng tới:** `Hrm.Infrastructure/Persistence/Migrations/*`
- **Kiểm chứng:** migration applies offline.
- **Độ phức tạp ước tính:** 2

### Phase 3 — API
- **Việc:** Add the controller.
- **File/Project đụng tới:** `Hrm.Api/Controllers/WidgetsController.cs`
- **Kiểm chứng:** endpoint tests.
- **Độ phức tạp ước tính:** 3
