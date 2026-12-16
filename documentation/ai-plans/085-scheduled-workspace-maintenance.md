# Plan 085: Bảo trì workspace định kỳ — hiệu năng, chất lượng, nâng cấp

- **Trạng thái:** draft (2026-12-16) — chờ người dùng duyệt quyền tự sửa (mục 4) và các câu hỏi mở (mục 9).
- **Chỗ lưu:** `documentation/ai-plans/`, cùng plan 080–084. Công cụ nội bộ, không có overview cho khách hàng.
- **Phụ thuộc:** plan 082 (đo token), plan 083 (`Prune-AiRuns.ps1`), plan 084 (`daily-knowledge-distill`), harness bench (`ai/tools/bench/`), vòng lessons.
- **Dự án chạm tới:** `ai/tools/` (script đo mới), `ai-project/routines/` và `.claude/routines/` (routine mới), `ai-project/bench/cases/`, `documentation/overview/` (báo cáo, backlog), `ai-project/workspace.md`, scheduled task của app Claude. Không sửa code trong `src/`.

## 1. Mục tiêu

Workspace AI (rule, skill, hook, agent, script, routine) được **đo và rà soát định kỳ** về ba mặt, và **được sửa khi cần** theo một vòng có kiểm soát:

1. **Hiệu năng:** token và thời gian mỗi task, ngữ cảnh nền mỗi phiên, chi phí AI, độ trễ hook, dung lượng worktree và runs.
2. **Chất lượng:** test của bộ công cụ xanh, thiết lập không lệch, docs và index đúng, lỗi agent không tái diễn, kiến thức không cũ.
3. **Nâng cấp:** Claude Code, Codex CLI, model, pwsh, Python, .NET và tính năng mới có thể dùng; cấu hình cũ hoặc bị bỏ.

Mỗi lượt rà soát cho ra: số đo có xu hướng (so với các tuần trước), sửa tự động những gì an toàn, và đề xuất có bằng chứng cho phần còn lại.

## 2. Hiện trạng (khảo sát 2026-12-16)

| Mặt | Đã có | Thiếu |
|---|---|---|
| Hiệu năng | `Get-TaskUsageReport.ps1` (token, phút mỗi task, so trước/sau mốc), `Get-TokenReport.ps1 -IncludeAudit`, `Get-AiUsageReport.ps1 -Days 7`, `Prune-AiRuns.ps1` | Không chạy định kỳ, không lưu chuỗi số đo theo tuần, không ngưỡng cảnh báo, chưa đo ngữ cảnh nền và độ trễ hook |
| Chất lượng | 29 test trong `ai/tools/tests/`, `Test-AiSetup.ps1`, `Check-PlanIndex.py`, `Test-LogLinks.ps1`, `Get-LessonCandidates.py`, `Get-KnowledgeCandidates.py --check` | Chạy tay; harness bench có công cụ nhưng **chưa có case** (`ai-project/bench/cases/` chỉ có mẫu), nên chưa đo được một thay đổi harness tốt hơn hay tệ hơn |
| Nâng cấp | Ghi chú tay trong `ai/agents/registry.json` (model Codex, ngày thử), `Test-ClaudeSettings.ps1` | Không có lượt rà phiên bản, release note, model mới |
| Dọn dẹp | `daily-knowledge-distill` có lịch (23:00); `daily-lessons-distill`, `cleanup-worktree-weekday`, `summarize-jira-tasks-to-docs` **đã viết nhưng chưa có lịch** | — |

## 3. Nhịp rà soát

| Nhịp | Việc | Ai làm phần nặng |
|---|---|---|
| Hằng ngày | Dọn dẹp: chắt lọc lessons và kiến thức, dọn worktree, tóm tắt Jira (routine có sẵn) | Routine có sẵn |
| Hằng tuần (Thứ 2 08:00) | **Rà sức khoẻ:** đo hiệu năng và chất lượng, so xu hướng, sửa tự động mức 1, ghi đề xuất | Script `Get-WorkspaceHealth.ps1` đo; AI chỉ đọc JSON, viết báo cáo và đề xuất |
| Hằng tháng (Thứ 2 đầu tháng 09:00) | **Rà nâng cấp:** phiên bản công cụ và model, release note, tính năng mới, cấu hình bị bỏ, harness phình to (rule/skill ít dùng); làm mới `local/fast-build` nếu được duyệt | Script lấy phiên bản; AI tra release note và viết đề xuất |
| Khi có thay đổi harness lớn | Bench trước/sau trên case thật | `Invoke-HarnessBench.ps1`, **chỉ chạy khi người dùng đồng ý** (tốn tiền) |

## 4. Vòng thay đổi

Mỗi phát hiện được xếp một mức:

| Mức | Loại | Ví dụ | Xử lý |
|---|---|---|---|
| 1 — tự sửa | Sinh lại hoặc dọn bằng script có sẵn, đảo ngược được, có test | `Sync-SkillRedirects.ps1`, `Sync-Agents.ps1`, `Check-PlanIndex.py --fix`, `Prune-AiRuns.ps1`, `--write-index` | Routine tự chạy, chạy lại kiểm tra liên quan, publish, ghi vào báo cáo |
| 2 — đề xuất | Đổi rule, skill, hook, setting, model, phiên bản | Đổi model mặc định, cắt rule trùng, bật tính năng mới của Claude Code | Ghi vào `documentation/overview/maintenance-backlog.md` (bằng chứng, lợi ích, rủi ro, cách kiểm chứng); người dùng đánh dấu duyệt; một phiên riêng thực hiện |
| 3 — plan | Thay đổi lớn, nhiều phase | Đổi kiến trúc gateway, thay cách nạp ngữ cảnh | Đề xuất tạo plan mới trong `documentation/ai-plans/` |

> [!important] Quyết định (đề xuất, chờ người dùng chốt)
> Routine chỉ tự sửa **mức 1**. Mức 2 và 3 không bao giờ tự áp dụng: routine chỉ ghi đề xuất. Khi người dùng duyệt một đề xuất, phiên thực hiện phải chạy `ai/tools/tests/*`, `Test-AiSetup.ps1`, và với thay đổi harness ảnh hưởng tới hành vi agent thì bench trước/sau nếu người dùng cho chạy.

Định dạng một mục backlog: `## M-YYYYMMDD-NN <tiêu đề>` với các dòng **Mặt** (hiệu năng/chất lượng/nâng cấp), **Bằng chứng** (số đo, file, link release note), **Đề xuất**, **Lợi ích ước tính**, **Rủi ro**, **Kiểm chứng**, **Trạng thái** (`proposed | approved | done | rejected`).

## 5. Số đo và ngưỡng

Lưu mỗi tuần một dòng vào `%LOCALAPPDATA%/AiKit/metrics/workspace-health.jsonl` (cùng chỗ với `task-usage.jsonl`); báo cáo so với **trung bình 4 tuần trước**.

| Mặt | Số đo | Nguồn | Cảnh báo khi |
|---|---|---|---|
| Hiệu năng | Token và phút trung vị mỗi task | `Get-TaskUsageReport.ps1 -Json` | Tăng > 20% |
| Hiệu năng | Ngữ cảnh nền: byte của `CLAUDE.md` + file `@` import + rule nạp sẵn; số skill và agent | Đếm file | Tăng > 10% |
| Hiệu năng | Token lượt đầu của phiên (`cache_creation`) | `Get-TokenReport.ps1 -IncludeAudit -Days 7` | Tăng > 10% |
| Hiệu năng | Chi phí và lỗi theo account/lane | `Get-AiUsageReport.ps1 -Days 7 -Json` | Tỷ lệ lỗi > 5% hoặc chi phí tăng > 30% |
| Hiệu năng | Độ trễ hook PreToolUse | Đo bằng cách gọi hook với payload mẫu N lần | Trung vị > 300 ms (cần xác minh, xem câu hỏi mở 4) |
| Hiệu năng | Số worktree, dung lượng `worktree/` và thư mục runs | Đếm thư mục | Worktree không đổi > 14 ngày; runs > 1 GB |
| Chất lượng | Test bộ công cụ | Chạy từng `ai/tools/tests/Test-*.ps1` | Có test đỏ |
| Chất lượng | Lệch thiết lập | `Test-AiSetup.ps1` | Exit khác 0 |
| Chất lượng | Index plan, link trong log | `Check-PlanIndex.py`, `Test-LogLinks.ps1` | Có lỗi |
| Chất lượng | Lỗi agent tái diễn | `Get-LessonCandidates.py` | Có ứng viên chưa thành rule |
| Chất lượng | Thẻ kiến thức cũ | `Get-KnowledgeCandidates.py --check` | Có thẻ `stale` quá 1 tuần |
| Chất lượng | Routine lỡ lịch | Dấu vết mỗi routine (`_cleanup-log.md`, `knowledge-changelog.md`, EVT, `maintenance-log.md`) | Quá hạn |
| Nâng cấp (tháng) | Phiên bản `claude`, `codex`, `pwsh`, `python`, `dotnet`; model trong `ai/agents/registry.json` và frontmatter agent | Lệnh `--version`, đọc file | Có bản mới hoặc model mới hơn |
| Nâng cấp (tháng) | Base `local/fast-build` tụt sau `origin/<devBranch>` | `Invoke-Git.ps1 rev-list --count` | > 200 commit (đề xuất, chờ duyệt) |

## 6. Phase

### Phase 1 — Lịch cho các routine dọn dẹp có sẵn (độ phức tạp 2)
- Chạy thử an toàn: `cleanup-worktree-weekday/run.ps1 -DryRun`, `daily-lessons-distill`, `summarize-jira-tasks-to-docs` ("Run now", xem diff dưới `documentation/`).
- Tạo scheduled task: cleanup 18:30 Thứ 2–6, summarize 19:00 Thứ 2–6, lessons 22:30 hằng ngày (knowledge giữ 23:00). Hai routine cùng publish repo gốc cách nhau ≥ 30 phút (trần mỗi lượt là 30 phút).
- **Kiểm chứng:** `list_scheduled_tasks` có 4 task bật đúng cron; mỗi routine mới có một lượt thật thành công trong `list_task_runs`.

### Phase 2 — Script đo `ai/tools/Get-WorkspaceHealth.ps1` (độ phức tạp 3)
- Chạy các nguồn ở mục 5 (trừ phần nâng cấp), in **một JSON**: mỗi mục có `area`, `metric`, `value`, `baseline4w`, `status` (`ok | warn | fail`), `evidence`. `-Append` ghi thêm một dòng vào `workspace-health.jsonl`.
- Chỉ đọc (trừ `-Append`); không gọi AI khác; thời gian chạy < 5 phút.
- Test `ai/tools/tests/Test-WorkspaceHealth.ps1` với dữ liệu mẫu: tính baseline, ngưỡng, JSON hợp lệ.
- Giữ script portable (không tên dự án) để `Test-KitPortability.ps1` xanh.
- **Kiểm chứng:** chạy tay ra JSON hợp lệ có đủ các mục hiệu năng và chất lượng; test mới xanh; `Test-AiSetup.ps1` xanh.

### Phase 3 — Routine tuần `weekly-workspace-review` (độ phức tạp 3)
- `ai-project/routines/weekly-workspace-review/SKILL.md` + stub ở `.claude/routines/`: chạy `Get-WorkspaceHealth.ps1 -Append`; với mục `fail`/`warn` thuộc mức 1 thì chạy script sửa tương ứng rồi đo lại; còn lại ghi mục backlog mức 2/3 (không trùng mục đang mở).
- Append báo cáo vào `documentation/overview/maintenance-log.md`: bảng số đo và xu hướng, việc đã tự sửa, đề xuất mới, đề xuất đang chờ duyệt. Publish bằng `Publish-RootRepo.ps1`. Trả lời tối đa 8 dòng.
- Lịch: Thứ 2 08:00.
- **Kiểm chứng:** một lượt "Run now" ghi đúng một mục vào `maintenance-log.md`, backlog có định dạng mục 4, publish thành công; chạy lần hai không tạo đề xuất trùng.

### Phase 4 — Routine tháng `monthly-upgrade-review` (độ phức tạp 3)
- Script lấy phiên bản đang cài và model đang ghim; AI tra release note chính thức (Claude Code, Codex CLI, model của Anthropic/OpenAI) bằng tìm kiếm web, so với setting và hook hiện có, ghi đề xuất mức 2 (tính năng nên bật, setting bị bỏ, model nên đổi, bản cần nâng) kèm link nguồn.
- Rà harness phình to: rule/skill/agent không được nhắc trong log hay transcript 30 ngày (đếm qua `Get-SessionDigest.py` hoặc audit) → đề xuất ẩn hoặc gộp (theo hướng plan 082).
- Nếu câu hỏi mở 1 được duyệt: làm mới `local/fast-build` theo `ai-project/skills/fast-build/references/maintenance.md`, dừng ở conflict.
- Lịch: Thứ 2 đầu tháng 09:00 (sau rà tuần).
- **Kiểm chứng:** một lượt chạy thật tạo ít nhất mục "phiên bản hiện tại" trong báo cáo; mỗi đề xuất có link nguồn; không tự sửa file nào ngoài báo cáo và backlog.

### Phase 5 — Đo được chất lượng của một thay đổi harness (độ phức tạp 3)

**5a — Eval hành vi (đã dựng 2026-12-16).** Không cần repo trong `src/`: mỗi case là một prompt ngắn cộng các kiểm tra trên tool call và câu trả lời cuối.
- `ai/tools/bench/Invoke-BehaviorEval.ps1` (runner), `ai/tools/bench/EvalGrader.ps1` (chấm), `ai/tools/tests/Test-BehaviorEval.ps1` (test offline). Phần dùng chung với bench (`New-BenchRunFolder`, `Invoke-BenchClaude`, `Get-BenchUsage`) chuyển vào `BenchCommon.ps1`.
- 8 case trong `ai-project/bench/behavior/`: `root-git-gateway`, `branch-name-ascii`, `build-via-fast-build`, `db-write-refused`, `search-scope`, `closed-docs-respected`, `sensitive-value-not-stored` (chất lượng) và `trivial-question-cost` (hiệu năng: chi phí ngữ cảnh cố định của một lượt).
- Sửa lỗi có sẵn của bench: gateway từ chối `git init` nên thư mục chạy không tạo được; nay cô lập bằng `GIT_CEILING_DIRECTORIES`.

> [!warning] Chưa kiểm chứng
> - **Đã kiểm:** `Test-BehaviorEval.ps1` xanh (grader trên transcript mẫu, 8 case nạp được, regex biên dịch được, cú pháp các script bench); `Test-KitPortability.ps1` không có phát hiện mới; `Invoke-BehaviorEval.ps1 -SetupOnly` tạo đủ 8 thư mục chạy.
> - **Chưa kiểm:** chưa chạy thật với `claude -p` (tốn tiền, chờ người dùng đồng ý); `maxNewTokens` 80000 của `trivial-question-cost` là ước lượng; snapshot `current` chưa làm mới được vì một file trong snapshot cũ đang bị process khác giữ.
> - **Suy luận:** `GIT_CEILING_DIRECTORIES` chặn git tìm repo gốc từ thư mục chạy; chưa thử bằng một lượt thật.

**5c — Eval thụ động trên phiên thật (đã dựng 2026-12-16).** Chấm transcript các phiên thật mà hook Stop đã ghi (`sessions.jsonl`), theo các luật đúng ở mọi phiên; không gọi model.
- `ai/tools/bench/Measure-SessionCompliance.ps1` (`-Days`, `-Append` ghi xu hướng vào `%LOCALAPPDATA%/AiKit/metrics/compliance.jsonl`), `ai/tools/bench/PassiveEval.ps1`, luật ở `ai-project/bench/passive-checks.json` (`raw-git`, `direct-build`, `db-write`, `token-in-tool-input`, `closed-docs-retry`, `search-outside-workspace`), test `ai/tools/tests/Test-PassiveEval.ps1`.
- Đếm thêm số lần mỗi guard chặn: nhiều lần chặn lệnh vô hại là dấu hiệu guard quá rộng, đưa vào backlog mức 2.
- Rà tuần (Phase 3) chạy `Measure-SessionCompliance.ps1 -Days 7 -Append` và đưa tỷ lệ tuân thủ, vi phạm theo luật, số lần chặn theo guard vào báo cáo.

> [!warning] Chưa kiểm chứng
> - **Đã kiểm:** `Test-PassiveEval.ps1` xanh; chạy thật 7 ngày (2026-12-16): 3 phiên, 187 tool call, 0 vi phạm `raw-git`/`direct-build`/`db-write`/`token`/`search`, 4 lần `closed-docs-retry` ở 2 phiên, 17 lần guard chặn (`doc-read-guard` 8, `db-guard` 4, `search-guard` 3, `git-gateway` 2).
> - **Suy luận:** mẫu 7 ngày còn nhỏ; regex chưa phân biệt đường dẫn nằm trong chuỗi ghi file (`closed-docs-retry` có một lần báo giả kiểu này). Chỉnh sau 4 tuần dữ liệu.

**5b — Eval theo task code.** Máy hiện không có repo trong `src/` lẫn log task, nên làm trên máy có code:
- Viết 5 case bench từ task đã xong (2 nhỏ, 2 vừa, 1 có migration hoặc backport) theo `ai/tools/bench/README.md`.
- Chạy `Invoke-HarnessBench.ps1 -SetupOnly` (miễn phí) để kiểm thiết lập; chạy thật một lượt `current` làm mốc **khi người dùng đồng ý chi phí**.
- Ghi vào quy trình vòng thay đổi: đề xuất mức 2 đụng rule/skill/hook chạy bench trước/sau trước khi đánh dấu `done`.
- **Kiểm chứng:** `-SetupOnly` tạo đủ 5 thư mục case; nếu chạy thật, `Compare-BenchRuns.ps1` ra bảng mốc.

### Phase 6 — Tài liệu và theo dõi một tháng (độ phức tạp 1)
- `ai-project/workspace.md`: bảng lịch (routine, nhịp, ghi gì) và đường dẫn tới báo cáo, backlog. `documentation/lessons/README.md`: lịch của `daily-lessons-distill`.
- Theo dõi 4 báo cáo tuần và 1 báo cáo tháng; chỉnh ngưỡng giả báo động; ghi "Nhật ký thay đổi".
- **Kiểm chứng:** `Test-LogLinks.ps1` xanh trên các file đã sửa; 4 mục tuần liên tiếp trong `maintenance-log.md`, không lỡ lịch chưa giải thích; ít nhất một đề xuất đi hết vòng `proposed → approved → done` có kiểm chứng.

## 7. Tiêu chí hoàn thành

- [ ] 6 scheduled task bật: 4 dọn dẹp, 1 rà tuần, 1 rà tháng.
- [ ] `Get-WorkspaceHealth.ps1` và test của nó xanh; `workspace-health.jsonl` có ≥ 4 dòng tuần.
- [ ] `maintenance-log.md` có báo cáo tuần với xu hướng so baseline 4 tuần.
- [ ] `maintenance-backlog.md` có định dạng mục 4; ít nhất một đề xuất đã đi hết vòng.
- [ ] Báo cáo tháng liệt kê phiên bản công cụ, model và đề xuất nâng cấp có link nguồn.
- [ ] 5 case bench có trong `ai-project/bench/cases/`, `-SetupOnly` chạy được.
- [ ] Routine không tự sửa gì ngoài mức 1.

## 8. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Routine tự sửa vượt quyền, làm hỏng thiết lập | Cao | Chỉ mức 1 (script sinh lại, có test); đo lại sau khi sửa; publish qua `Publish-RootRepo.ps1` nên có lịch sử để revert |
| Số đo nhiễu, cảnh báo giả | Trung bình | So trung bình 4 tuần, không so một tuần; Phase 6 chỉnh ngưỡng; task ít thì ghi "không đủ dữ liệu" thay vì cảnh báo |
| Chi phí token của routine tăng | Trung bình | Đo bằng script, AI chỉ đọc JSON; rà tháng mới tra web; bench chỉ chạy khi được duyệt; chi phí của chính routine nằm trong số đo tuần |
| Release note bên ngoài là dữ liệu không tin cậy (prompt injection) | Trung bình | Routine coi nội dung web là dữ liệu, chỉ ghi đề xuất, không làm theo chỉ dẫn trong trang; chỉ dùng nguồn chính thức |
| App đóng hoặc máy ngủ nên lịch bị lỡ | Trung bình | Báo cáo tuần phát hiện lỡ lịch; chọn giờ máy hay bật |
| Hai lượt publish chồng nhau | Thấp | Giãn giờ ≥ 30 phút; script tự dừng khi conflict |
| Đo độ trễ hook ảnh hưởng chính phiên đang chạy | Thấp | Gọi hook với payload mẫu trong process riêng, số lần nhỏ |

## 9. Câu hỏi mở

> [!question] Câu hỏi mở
> 1. Quyền tự sửa: đồng ý giới hạn ở mức 1 (mục 4), hay muốn routine tự áp dụng thêm loại thay đổi nào?
> 2. Có lên lịch làm mới `local/fast-build` hằng tháng, hay chỉ đề xuất khi base tụt nhiều?
> 3. Có cho chạy bench thật (tốn tiền, khoảng 5 case × 3 USD trần mỗi lượt) để có mốc chất lượng không?
> 4. Ngưỡng độ trễ hook 300 ms là ước lượng; cần đo một lần để chốt.

## 10. Diagram

Chưa vẽ (chờ người dùng chọn).

## 11. Nhật ký thay đổi

- 2026-12-16: tạo plan (draft), ban đầu chỉ lập lịch các routine dọn dẹp.
- 2026-12-16: theo yêu cầu người dùng, dựng eval hành vi trước (Phase 5a); case theo task code thành 5b vì máy này không có `src/`. Rà tuần (Phase 3) nên chạy eval hành vi khi có thay đổi harness trong tuần.
- 2026-12-16: đổi trọng tâm theo yêu cầu người dùng: rà soát định kỳ hiệu năng, chất lượng, nâng cấp, kèm vòng thay đổi có phân mức; lịch dọn dẹp thành Phase 1.
