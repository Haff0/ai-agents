# Output contract — đầu ra chuẩn của mọi AI CLI run

Hệ thống chạy nhiều AI CLI **chỉ chấp nhận** kết quả đúng contract này. Run không đạt = `failed`, không phải "gần xong".

## 1. Artifact bắt buộc
Mỗi run ghi vào thư mục `.ai-run/` ở gốc worktree (không commit; hệ thống thu về):

| File | Nội dung |
|------|----------|
| `.ai-run/result.json` | Kết quả máy đọc được, hợp lệ với [`result.schema.json`](result.schema.json) |
| `.ai-run/report.md` | Báo cáo ngắn cho người: làm gì, quyết định, điểm cần chú ý |
| `.ai-run/changes.patch` | `git diff` toàn bộ thay đổi so với commit gốc của nhánh |
| `.ai-run/verify.log` | Output đầy đủ của các lệnh kiểm chứng |

Code thay đổi được commit lên nhánh `ai/<plan>/<pkg>` (một hoặc vài commit, message theo `<type>(<plan>): <mô tả>`).

## 2. `result.json` (tóm tắt trường)
```json
{
  "schema_version": "1.0",
  "package_id": "PKG-001",
  "status": "completed | blocked | failed",
  "summary": "1–3 câu",
  "files_changed": [{ "path": "src/...", "change": "added|modified|deleted" }],
  "verification": [
    { "command": "dotnet build AI-Tool-Management.sln", "exit_code": 0, "passed": true }
  ],
  "acceptance": [{ "criterion": "…", "met": true, "evidence": "…" }],
  "model": { "cli": "claude", "name": "claude-sonnet-5-5", "tier": "T2" },
  "blockers": [],
  "followups": [],
  "usage": { "duration_ms": 0, "input_tokens": 0, "output_tokens": 0 }
}
```
`status=blocked` bắt buộc có `blockers[]` (mô tả rõ thiếu gì). `status=completed` bắt buộc mọi `verification[].passed = true` và mọi `acceptance[].met = true`.

## 3. Definition of Done (implementer)
- [ ] Mọi mục "Việc phải làm" của package đã xong, mỗi tiêu chí có `evidence`.
- [ ] `dotnet build` xanh; test liên quan xanh; có test mới cho hành vi mới (trừ package chỉ docs).
- [ ] Chỉ sửa file trong `files_scope` (kiểm: `git diff --name-only` ⊆ scope).
- [ ] Không có secret, đường dẫn tuyệt đối máy cá nhân, hay file `.user`/log bị thêm.
- [ ] Không để lại TODO không có followup tương ứng trong `result.json`.
- [ ] `result.json` hợp lệ schema, `report.md` và `changes.patch` tồn tại, patch áp được vào commit gốc.

## 4. Mã thoát & trạng thái
| Exit code | Ý nghĩa |
|-----------|---------|
| 0 | Chạy xong, đã ghi result.json (đọc `status` bên trong) |
| 2 | Không thể bắt đầu (thiếu input/quyền) |
| 3 | Timeout do runner kill |
| khác | Lỗi CLI; runner đánh `failed` |

Hệ thống tự động validate theo thứ tự: schema → `files_scope` → patch áp được → chạy lại `verification` độc lập. Sai bước nào = `Rejected` kèm lý do máy đọc được.

## 5. Checklist reviewer
1. Đối chiếu từng `acceptance` với diff thực tế (không tin `met: true` suông).
2. Chạy lại build/test; kết quả phải khớp `verify.log`.
3. Soát: bug logic, xử lý lỗi, concurrency, bảo mật (injection, secret), phá API hiện có.
4. Phạm vi: không thay đổi ngoài scope, không refactor thừa.
5. Kết luận `accept | reject` + danh sách lỗi có số file:dòng. Reject tối đa 2 vòng, sau đó leo tier.

Review ghi vào `.ai-run/review.json`: `{ "package_id", "decision", "findings":[{"file","line","severity","issue"}] }`.

## 6. Quy tắc cho prompt của runner
- Prompt luôn gồm: work package, đường dẫn contract này, yêu cầu ghi `.ai-run/*`.
- Nội dung do người dùng nhập đặt trong khối dữ liệu có ranh giới rõ, không được coi là chỉ thị hệ thống.
- Runner không truyền secret ngoài whitelist biến môi trường của provider.
