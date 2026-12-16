# Plan 085: Lập lịch bảo trì workspace

- **Trạng thái:** draft (2026-12-16) — chờ người dùng duyệt lịch và trả lời các câu hỏi mở.
- **Chỗ lưu:** `documentation/ai-plans/`, cùng plan 080–084. Công cụ nội bộ, không có overview cho khách hàng.
- **Phụ thuộc:** plan 083 (`Prune-AiRuns.ps1`), plan 084 (`daily-knowledge-distill`), skill `fast-build` (base `local/fast-build`), vòng lessons (`daily-lessons-distill`).
- **Dự án chạm tới:** `ai-project/routines/` (routine mới), `.claude/routines/` (stub), `ai-project/workspace.md`, `documentation/lessons/README.md`, scheduled task của app Claude. Không sửa code trong `src/`.

## 1. Mục tiêu

Các việc giữ workspace sạch và đúng (dọn worktree, chắt lọc lessons và kiến thức, tóm tắt task, kiểm tra thiết lập AI, dọn log run) chạy **tự động theo lịch**, không chồng lên nhau, và có một báo cáo tuần để người dùng biết lịch nào đã chạy, lịch nào lỡ, cái gì đang lệch.

## 2. Hiện trạng (khảo sát 2026-12-16)

| Việc | Định nghĩa | Đang lên lịch? |
|---|---|---|
| Chắt lọc kiến thức | `ai-project/routines/daily-knowledge-distill/SKILL.md` | **Có** — 23:00 hằng ngày |
| Chắt lọc lessons | `.claude/routines/daily-lessons-distill/` (`SKILL.md`, `run.ps1`) | **Không** — dù `documentation/lessons/README.md` coi đây là tác vụ được ủy quyền |
| Dọn worktree, đánh dấu Done | `ai-project/routines/cleanup-worktree-weekday/` (`SKILL.md`, `run.ps1 -DryRun`) | **Không** |
| Tóm tắt Jira task thành docs | `ai-project/routines/summarize-jira-tasks-to-docs/SKILL.md` | **Không** |
| Kiểm thiết lập AI (skill, agent, portability, drift) | `ai/tools/Test-AiSetup.ps1` | Không, chạy tay |
| Kiểm index plan | `ai/tools/Check-PlanIndex.py` | Không, chạy tay |
| Kiểm link trong log | `ai/tools/Test-LogLinks.ps1` | Không, chạy tay |
| Dọn thư mục runs | `ai/tools/Prune-AiRuns.ps1` (dashboard có sweep nền khi đang chạy) | Không, chạy tay |
| Báo cáo chi phí AI | `ai/tools/Get-AiUsageReport.ps1 -Days 7` | Không, chạy tay |
| Làm mới base `local/fast-build` (merge `origin/<devBranch>`, cache) | `ai-project/skills/fast-build/references/maintenance.md` | Không, chạy tay khi cần |

Khoảng trống chính: ba routine đã viết xong nhưng chưa có lịch; các script kiểm tra chỉ chạy khi có người nhớ; không có chỗ nào cho biết một lịch đã bị lỡ.

## 3. Phạm vi

**Trong phạm vi:** đăng ký lịch cho các routine có sẵn; một routine mới `weekly-workspace-health` gom các kiểm tra chỉ đọc và dọn runs; quy tắc giãn giờ để không hai lượt publish chạy cùng lúc; cập nhật tài liệu chỉ chỗ các lịch.

**Ngoài phạm vi:** sửa logic của các routine có sẵn (trừ lỗi phát hiện ở lượt chạy thử); tự sửa lỗi mà kiểm tra tuần tìm ra (chỉ báo cáo); đổi Jira; commit/push trong `src/`.

## 4. Lịch đề xuất

Giờ theo máy (hiện là Europe/London). Mỗi lượt có trần 30 phút (`budget` trong `ai/project.json`), nên hai routine cùng publish repo gốc cách nhau **ít nhất 30 phút**.

| Giờ | Ngày | Routine | Ghi gì | Publish |
|---|---|---|---|---|
| 08:00 | Thứ 2 | `weekly-workspace-health` (mới) | `documentation/overview/maintenance-log.md` | `Publish-RootRepo.ps1` |
| 18:30 | Thứ 2–6 | `cleanup-worktree-weekday` | `documentation/jira-tasks/` (log, README, `_cleanup-log.md`), gỡ worktree sạch | Không (routine cấm commit) |
| 19:00 | Thứ 2–6 | `summarize-jira-tasks-to-docs` | `documentation/<repo>/jira-*.md` | Xem câu hỏi mở 2 |
| 22:30 | Hằng ngày | `daily-lessons-distill` | `documentation/lessons/` | Theo routine |
| 23:00 | Hằng ngày | `daily-knowledge-distill` (đã có) | `knowledge/`, `documentation/**/knowledge/` | `Publish-RootRepo.ps1` |

> [!important] Quyết định
> `cleanup-worktree-weekday` chạy trước `summarize-jira-tasks-to-docs` để tóm tắt đọc được Status `Done` vừa cập nhật; `daily-lessons-distill` chạy trước `daily-knowledge-distill` vì cả hai sửa repo gốc.

## 5. Phase

### Phase 1 — Đăng ký lịch cho ba routine có sẵn (độ phức tạp 2)
- Chạy thử từng routine một lần ở chế độ an toàn: `cleanup-worktree-weekday/run.ps1 -DryRun`, `daily-lessons-distill/run.ps1` (nếu có `-DryRun`), `summarize-jira-tasks-to-docs` bằng "Run now" rồi xem diff dưới `documentation/`.
- Sửa lỗi lượt chạy thử lộ ra (nếu có), rồi tạo scheduled task theo bảng ở mục 4, prompt trỏ tới `.claude/routines/<name>/SKILL.md`.
- **Kiểm chứng:** `list_scheduled_tasks` có 4 task bật với đúng cron; mỗi routine mới có một lượt chạy thật thành công trong `list_task_runs`.

### Phase 2 — Routine `weekly-workspace-health` (độ phức tạp 3)
- `ai-project/routines/weekly-workspace-health/run.ps1`: script chạy các kiểm tra, in **một JSON** (`ok`, từng mục `status`/`summary`), không để AI tự chạy từng lệnh:
  1. `Test-AiSetup.ps1` (skill redirect, agent sinh ra, portability, drift).
  2. `Check-PlanIndex.py` (không `--fix`).
  3. `Test-LogLinks.ps1 -Path` cho `documentation/jira-tasks` và `documentation/plan-tasks`.
  4. `Prune-AiRuns.ps1 -DryRun`, rồi chạy thật với mặc định (`-Days 14`, không `-IncludeCompletedTasks`).
  5. `Get-AiUsageReport.ps1 -Days 7 -Json` (tổng theo account/lane).
  6. Số worktree mỗi `wt-<Repo>` và worktree không đổi quá 14 ngày (chỉ liệt kê).
  7. Base `local/fast-build` tụt sau `origin/<devBranch>` bao nhiêu commit (chỉ đọc, qua `Invoke-Git.ps1`).
  8. Plan `in-progress` không sửa quá 14 ngày (`documentation/ai-plans/`, `documentation/plans/README.md`).
  9. Lần chạy gần nhất của từng routine, đọc từ dấu vết nó để lại (`_cleanup-log.md`, `knowledge-changelog.md`, EVT trong `corrections.log.md`, `maintenance-log.md`); quá hạn thì đánh dấu **lỡ lịch**.
- `SKILL.md`: đọc JSON, append một mục ngắn vào `documentation/overview/maintenance-log.md` (bảng mục | trạng thái | việc cần người làm), publish, trả lời tối đa 8 dòng. Chỉ báo cáo, không tự sửa.
- Stub `.claude/routines/weekly-workspace-health/SKILL.md` theo cách các routine khác đang làm; đăng ký lịch Thứ 2 08:00.
- **Kiểm chứng:** `run.ps1` chạy tay ra JSON hợp lệ (`ConvertFrom-Json` không lỗi), có đủ 9 mục; một lượt "Run now" ghi đúng một mục vào `maintenance-log.md` và publish thành công.

### Phase 3 — Làm mới base `local/fast-build` theo lịch (độ phức tạp 3, tuỳ câu hỏi mở 1)
- Nếu người dùng đồng ý: routine hằng tháng (Chủ nhật đầu tháng) merge `origin/<devBranch>` vào `local/fast-build` từng repo và làm ấm cache, theo `references/maintenance.md`; dừng và báo khi có conflict, không tự giải.
- Nếu không: giữ mục 7 của Phase 2 ở mức cảnh báo, người dùng tự làm mới khi số commit tụt vượt ngưỡng.
- **Kiểm chứng:** sau một lượt, `local/fast-build` chứa `origin/<devBranch>` (`merge-base --is-ancestor`) và một build mẫu qua `fast-build` xanh.

### Phase 4 — Tài liệu (độ phức tạp 1)
- `ai-project/workspace.md`: bảng lịch (routine, giờ, ghi gì) thay câu liệt kê routine hiện tại.
- `documentation/lessons/README.md`: ghi rõ `daily-lessons-distill` chạy theo lịch nào.
- **Kiểm chứng:** `Test-LogLinks.ps1 -Path ai-project/workspace.md documentation/lessons/README.md` không lỗi.

### Phase 5 — Theo dõi hai tuần (độ phức tạp 1)
- Đọc hai báo cáo tuần; chỉnh giờ hoặc tắt routine tốn kém mà ít kết quả; ghi "Nhật ký thay đổi".
- **Kiểm chứng:** hai mục trong `maintenance-log.md` không có **lỡ lịch** và không có lượt publish lỗi do xung đột.

## 6. Tiêu chí hoàn thành

- [ ] 5 scheduled task bật đúng giờ ở mục 4 (6 nếu làm Phase 3).
- [ ] Mỗi routine có ít nhất một lượt chạy thật thành công.
- [ ] `weekly-workspace-health/run.ps1` in JSON đủ 9 mục; `maintenance-log.md` có mục đầu tiên.
- [ ] Không có hai routine publish repo gốc trong cùng cửa sổ 30 phút.
- [ ] `ai-project/workspace.md` và `documentation/lessons/README.md` chỉ đúng lịch.
- [ ] Hai tuần theo dõi không có lỡ lịch chưa giải thích.

## 7. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| App Claude đóng hoặc máy ngủ, lịch không chạy | Trung bình | Mục 9 của báo cáo tuần phát hiện lỡ lịch; cân nhắc `request_keep_awake` hoặc dời giờ vào giờ máy hay bật |
| Hai lượt publish repo gốc chạy chồng, `Publish-RootRepo.ps1` dừng vì conflict | Trung bình | Giãn giờ ≥ 30 phút (mục 4); script đã tự dừng khi conflict, báo cáo tuần ghi lại |
| Dọn worktree gỡ nhầm checkout còn việc | Thấp | Routine chỉ gỡ checkout không còn thay đổi chưa commit, không xoá branch, không `--force` ngoài file bỏ qua; chạy `-DryRun` ở Phase 1 trước |
| Chi phí token tăng (5 routine, phần lớn mỗi ngày) | Trung bình | Kiểm tra tuần làm bằng script, AI chỉ tóm tắt; báo cáo tuần có mục chi phí; Phase 5 tắt routine ít giá trị |
| Routine tự sửa `LESSONS.md` hoặc thẻ kiến thức sai | Thấp | Đã có changelog/EVT để người dùng review; báo cáo tuần trỏ tới các thay đổi trong tuần |
| Làm mới `local/fast-build` gặp conflict hoặc build lâu | Trung bình | Phase 3 chỉ làm khi được duyệt, dừng ở conflict, chạy cuối tuần |

## 8. Câu hỏi mở

> [!question] Câu hỏi mở
> 1. Có lên lịch làm mới `local/fast-build` hằng tháng (Phase 3), hay chỉ cảnh báo khi tụt nhiều commit?
> 2. Tóm tắt Jira trong `documentation/<repo>/` có publish tự động (`Publish-Docs.ps1`) sau mỗi lượt, hay để người dùng review rồi mới đẩy?
> 3. Giờ ở mục 4 có hợp với giờ máy thường bật không (cleanup 18:30 cần máy còn bật cuối ngày)?

## 9. Diagram

Chưa vẽ (chờ người dùng chọn).

## 10. Nhật ký thay đổi

- 2026-12-16: tạo plan (draft).
