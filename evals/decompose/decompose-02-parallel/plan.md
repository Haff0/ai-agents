# Parallel phases with a dependency table

- **Trạng thái:** approved

## 1. Mục tiêu
Two independent features then a join.

| Phase | Tên | Cần xong trước |
|---|---|---|
| 1 | Alpha | — |
| 2 | Beta | — |
| 3 | Join | 1, 2 |

### Phase 1 — Alpha
- **Việc:** Build alpha.
- **File/Project đụng tới:** `Hrm.Domain/Alpha/*`
- **Kiểm chứng:** alpha tests.
- **Độ phức tạp ước tính:** 2

### Phase 2 — Beta
- **Việc:** Build beta.
- **File/Project đụng tới:** `Hrm.Domain/Beta/*`
- **Kiểm chứng:** beta tests.
- **Độ phức tạp ước tính:** 2

### Phase 3 — Join
- **Việc:** Combine alpha and beta.
- **File/Project đụng tới:** `Hrm.Application/Features/Join/*`
- **Kiểm chứng:** join tests.
- **Độ phức tạp ước tính:** 3
