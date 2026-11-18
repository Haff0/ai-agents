# Vai trò (roles)

**PromptVersion:** roles-v1

Mỗi package có đúng một `role`. Role quyết định skill được nạp, quyền ghi và tier tối thiểu.

| Role | Skill | Làm gì | Được ghi | Tier tối thiểu |
|------|-------|--------|----------|----------------|
| `engineering-director` | `eng-director` | Cắt plan, gán role/tier, duyệt DAG, tổng hợp báo cáo | `director/` | T3 |
| `planner` | `plan-author` | Viết/cập nhật plan trong `documentation/plans/` | `documentation/plans/` | T3 |
| `triage` | `complexity-triage` | Đánh giá độ phức tạp, trả JSON | không ghi file | T0 |
| `implementer` | `work-package-executor` | Hiện thực một package trong `files_scope` | `files_scope` | theo triage |
| `cli-runner-dev` | `cli-runner-dev` | Phát triển lõi chạy CLI (.NET) cho plan 001/002 | project .NET được giao | T2 |
| `reviewer` | `package-reviewer` | Kiểm tra kết quả theo checklist, Accept/Reject | chỉ báo cáo review | ≥ tier của package |
| `integrator` | `eng-director` (mục tích hợp) | Merge nhánh, giải xung đột, chạy build/test | `integration/<plan>` | T3 |

Quy tắc:
- Reviewer **không** là cùng phiên/cùng context với implementer.
- Implementer không sửa plan, contract, hay file ngoài `files_scope`; thấy thiếu → trả `status: "blocked"` với lý do.
- Role chạm `Hrm.Infrastructure/Persistence` migrations, auth, secret, CI/CD → tier ≥ T3.
