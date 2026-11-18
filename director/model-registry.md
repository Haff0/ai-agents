# Model registry & luật chọn model

Nguồn cấu hình runtime: mặc định trong `RoutingOptions` (`Hrm.Application/Abstractions/Routing`), ghi đè bằng `appsettings` → `Routing:Tiers:<T0..T4>:{Cli,Model,TimeoutMinutes}`, `Routing:TriageTimeoutSeconds`, `Routing:LowConfidenceThreshold`, `Routing:MaxScopeFilesBeforeBump`, `Routing:MaxProjectsBeforeBump`. File này là bản mô tả; khi đổi model, sửa cả hai (test `RegistryConsistencyTests` so khớp bảng tier với mặc định trong code).

## Tier
| Tier | Điểm phức tạp | Dùng cho | Model mặc định | CLI mặc định |
|------|---------------|----------|----------------|--------------|
| T0 | — | Triage, phân loại, trích JSON | `claude-haiku-5-5` | `claude` |
| T1 | 1 | Đổi tên, docs, sửa 1 file cơ học, thêm test đơn giản | `claude-haiku-5-5` | `claude` |
| T2 | 2–3 | Tính năng nhỏ, CRUD, refactor cục bộ, viết test | `claude-sonnet-5-5` | `claude` / `codex` |
| T3 | 4 | Logic phức tạp, đa project, concurrency, migration, security | `claude-opus-5-5` | `claude` |
| T4 | 5 | Kiến trúc, mơ hồ cao, cắt plan lớn, xung đột tích hợp khó | `claude-fable-5-1` | `claude` |

CLI khác (`codex`, `gemini`) có thể thay trong cùng tier khi cần đa dạng hoá hoặc khi một nhà cung cấp lỗi; model cụ thể khai báo trong config.

## Phương pháp quyết định (nhanh, 3 lớp)
1. **Luật cứng** (không gọi AI) → tier sàn/trần:
   - Chạm auth, secret, migration, payment, CI/CD, `docker-compose` → sàn T3.
   - Chỉ `*.md`/comment → trần T1.
   - `files_scope` > 10 file hoặc > 2 project → +1 tier.
2. **Triage AI nhanh** (T0, timeout ≤ 5s) trả JSON theo skill `complexity-triage`.
3. **Hợp nhất:** `tier = max(sàn, triage)`, `min(trần)` nếu có; `confidence < 0.6` → +1 tier. Triage lỗi/timeout/JSON sai → T2.

## Leo thang
- Fail validate/test/review → thử lại **một lần** ở tier +1 kèm lý do thất bại trước đó.
- Hết T4 → `blocked`, chuyển người.
- Mỗi package tối đa 3 run tổng cộng.

## Ngân sách
- Timeout mặc định mỗi run: T1 5 phút, T2 15 phút, T3 30 phút, T4 45 phút.
- Mỗi plan có `max_runs` và `max_parallel` (mặc định 3) do Director ghi trong báo cáo.

## Bằng chứng eval (plan 014)

- Golden suite v1: [`evals/golden`](../evals/golden/README.md), 21 tác vụ C#/Python có nhãn T1–T4 và kiểm chứng hành vi.
- Nhãn tier là kỳ vọng do tác giả đặt; reference/empty controls kiểm grader, không chứng minh model/tier nào phù hợp.
- `--live` tạo `router-labels.json/md` (chọn đúng/thấp/cao), `comparison.json/md`, `quality-cost.svg` và `recommendations.md` có dẫn chiếu các run. Chỉ experiment provider hoàn tất, ≥3 lần đạt cho mỗi case/config và biết tổng chi phí mới đủ điều kiện đề xuất cấu hình rẻ nhất trong các cấu hình đã thử.
- `--calibrate` đối chiếu AI judge với nhãn người: mặc định ≥10 case/config, đồng thuận ≥80%, không bỏ qua nhãn thiếu/response judge lỗi.
- 2026-10-14: chưa có bằng chứng model thật đủ điều kiện; Codex đã login nhưng không khởi tạo được app-server trong filesystem chỉ đọc. Giữ nguyên luật tier; không đưa synthetic results vào khuyến nghị model. Sau chạy thật, dùng report có experiment ID/hash để xem xét thay đổi cả bảng này và RoutingOptions.
