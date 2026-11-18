# director/ — Engineering Director: chia việc cho nhiều AI

`documentation/plans/` nói *làm gì*. `director/` nói *ai làm, bằng model nào, giao gì, nhận lại gì*.

## Quy trình
1. **Nhận plan** `approved` từ `documentation/plans/`.
2. **Cắt thành work package** (skill `eng-director`) → `director/work-packages/<plan-id>/<pkg-id>.md`, theo [`work-package-template.md`](work-package-template.md).
3. **Gán role & tier**: role theo [`roles.md`](roles.md); tier theo [`model-registry.md`](model-registry.md) (luật cứng → triage AI nhanh → hợp nhất).
4. **Duyệt DAG** (người xem nhanh phụ thuộc và `files_scope` không chồng lấn).
5. **Phát việc**: mỗi package chạy trong worktree/nhánh riêng `ai/<plan-id>/<pkg-id>`.
6. **Thu kết quả** theo [`output-contract.md`](output-contract.md). Không đạt contract = chưa xong.
7. **Review gate** (role `reviewer`) → Accepted / Rejected (sửa tối đa 2 vòng, rồi leo tier).
8. **Tích hợp** vào `integration/<plan-id>`, chạy build/test, báo cáo vào `director/reports/<plan-id>.md`.

## Nguyên tắc
- Một package = một mục tiêu kiểm chứng được, làm xong trong một phiên CLI (khuyến nghị ≤ 30 phút, ≤ ~10 file).
- `files_scope` là hàng rào: package song song không được chồng lấn; ghi ngoài scope = reject tự động.
- Director đọc `result.json`, không đọc log thô.
- Việc mơ hồ hoặc chạm vùng nhạy cảm (auth, migration, secret, CI/CD) → tier tối thiểu T3 và bắt buộc có reviewer.
- Không AI nào merge vào `main`; chỉ người.

## Cấu trúc
```
director/
  README.md                  (file này)
  roles.md                   vai trò & quyền hạn
  model-registry.md          tier ↔ model ↔ CLI, luật chọn
  output-contract.md         đầu ra chuẩn + Definition of Done + schema
  work-package-template.md   mẫu giao việc
  result.schema.json         JSON Schema của result.json
  work-packages/<plan-id>/   các package đã cắt
  reports/                   báo cáo tổng hợp sau mỗi plan
```

Skill liên quan nằm ở `.agents/skills/`.

## Tự động hoá cắt việc và vận hành (plan 055)

Bước 1–4 ở trên (cắt plan, kiểm DAG, người duyệt) có thể chạy qua API: `PlanRun` tự đề xuất DAG từ plan bằng luật xác định, người khác người tạo duyệt đúng hash, rồi Worker chạy bền vững. Quy tắc không đổi: package song song không chồng `files_scope`, vùng nhạy cảm tối thiểu T3 và bắt buộc reviewer, Director chỉ đọc `result.json`, **không AI nào merge vào nhánh gốc**. Chi tiết: [`documentation/ai-execution/plan-runs.md`](../documentation/ai-execution/plan-runs.md). Đường `hrm-worker dispatch` và thư mục `work-packages/` vẫn dùng như cũ.
