# Plan 084: Hai tầng kiến thức tự học qua mỗi thread

- **Trạng thái:** in-progress (2026-12-13). Phase 1–4 đã dựng; Phase 5 (đo hiệu quả) còn mở.
- **Chỗ lưu:** `documentation/ai-plans/`, cùng plan 080–082. Công cụ nội bộ, không có overview cho khách hàng.
- **Phụ thuộc:** vòng lessons (`Add-Correction.ps1`, `Get-LessonCandidates.py`), plan 082 (giữ ngữ cảnh nền rẻ).
- **Dự án chạm tới:** `knowledge/` (mới), `documentation/<repo>/knowledge/`, `ai/tools/`, `ai/hooks/`, `ai/skills/`, `ai/rules/workspace-conventions.md`, `ai-project/routines/`, `.claude/settings.json`, `.gitignore`. Không chạm repo trong `src/`.

## 1. Mục tiêu

Mỗi thread làm việc với AI để lại kiến thức dùng lại được, được tự kiểm, tự gộp và tự nạp lại cho các phiên sau. Người dùng **không tham gia vòng chạy**: chỉ đọc lại kết quả (changelog, git log) và nâng cấp hệ thống khi cần.

> [!important] Quyết định (người dùng, 2026-12-13)
> 1. Kiến thức dự án được git theo dõi trong repo gốc (`documentation/<repo>/**`), không còn chỉ nằm trên máy.
> 2. Routine tự duyệt **cả hai tầng**; không có bước chờ người duyệt.
> 3. Toàn bộ quy trình tự động; vai trò người dùng là review và nâng cấp.

## 2. Hai tầng

| | Kiến thức dự án | Kiến thức tổng quát |
|---|---|---|
| Chỗ lưu | `documentation/<repo>/knowledge/` (liên repo: `documentation/overview/knowledge/`) | `knowledge/` ở gốc workspace (`paths.knowledgeDir`) |
| Nội dung | Luật nghiệp vụ, flow, bảng DB, bẫy riêng của code, quyết định thiết kế | Kỹ thuật dùng được ở dự án bất kỳ: .NET/EF, thanh toán, Git, debug, cloud, pattern |
| Bằng chứng | Đường dẫn `src/<Repo>/...` (kèm `:dòng` nếu có), commit, Jira key | Doc chính thức, thí nghiệm tái lập được, ví dụ đã trung tính hóa |
| Chặn phân loại sai | — | `Add-Knowledge.ps1` từ chối nếu có tên dự án, tên repo, `src/` hay chuỗi `forbidden` của `ai/kit.json` |

Phép thử: bỏ hết tên riêng của dự án mà câu vẫn đúng và có ích thì là tổng quát.

Khác với các kho đang có: `lessons/` giữ rule hành vi của agent (từ lỗi), memory của Claude giữ sở thích người dùng; hai tầng này giữ **fact về hệ thống và kỹ thuật**.

## 3. Vòng tự học

```mermaid
flowchart LR
  T[Thread / task] -->|agent tự ghi| A[Add-Knowledge.ps1]
  T -->|Stop hook ghi đường dẫn transcript| S[sessions.jsonl]
  S -->|Get-SessionDigest.py| D[digest]
  D -->|routine trích fact| A
  A -->|nối vào| I[inbox.md]
  I -->|routine kiểm, gộp, viết thẻ| C[thẻ theo chủ đề]
  C -->|--write-index| X[INDEX.md]
  X -->|rule nạp theo việc| T
  C -->|--check bằng chứng| C
```
> **Đường:** nét liền là đường chính mỗi ngày; vòng `--check` chạy trong cùng routine để gắn cờ thẻ cũ.

1. **Thu trong thread:** agent học được điều mới, kiểm chứng được, chưa có trong INDEX thì gọi `ai/tools/Add-Knowledge.ps1` ngay (skill `knowledge-capture`; bước 6 Handover của `task-workflow`).
2. **Thu ngoài thread:** hook `Stop` (`ai/hooks/knowledge-capture-hook.ps1`) chỉ ghi `session_id` và `transcript_path` vào `%LOCALAPPDATA%\AiKit\knowledge\sessions.jsonl`. `Get-SessionDigest.py` đọc phần mới của các transcript đó (chỉ text người dùng và trả lời cuối của AI, bỏ output công cụ, che secret) thành một digest. Đường dẫn transcript do Claude Code đưa cho hook, không duyệt ổ đĩa.
3. **Chắt lọc hằng ngày:** routine `daily-knowledge-distill` (`ai-project/routines/daily-knowledge-distill/SKILL.md`, chạy bằng scheduled task) xử lý digest và inbox: xác minh với code, gộp trùng (`Số lần gặp`), viết hoặc sửa thẻ, xóa mục đã xử lý khỏi inbox, sinh lại INDEX, ghi changelog, publish bằng `Publish-RootRepo.ps1`.
4. **Nạp lại:** `workspace-conventions.md` có dòng đọc `INDEX.md` của đúng tầng khi bắt đầu việc trên repo hoặc gặp chủ đề kỹ thuật. INDEX chỉ một dòng mỗi thẻ để giữ token thấp.
5. **Kiểm lại:** `Get-KnowledgeCandidates.py --check` báo thẻ có bằng chứng trỏ tới file không còn; routine xác minh lại hoặc gắn `Cần xác minh lại`. Code thắng thẻ.
6. **Review của người dùng:** `documentation/overview/knowledge-changelog.md` (mỗi lượt routine một mục: thẻ mới, thẻ sửa, mục bị loại và lý do) và commit trên `main`.

## 4. Định dạng

Mục inbox (`inbox.md`, hàng đợi; routine xóa mục đã xử lý, lịch sử nằm trong git):

```
## KI-YYYYMMDD-NNN
- Tier: general | project; Repo: <Repo>|overview|-; Topic: <kebab>
- Fact: ...
- When: ...
- Evidence: ...
- Source: ...
```

Thẻ (`<topic>.md`):

```
## K-<topic>-NNN · Tiêu đề
- Điều cần biết: 1–3 câu, kiểm chứng được.
- Khi nào dùng: tình huống hoặc từ khóa.
- Bằng chứng: `src/<Repo>/...:dòng`, commit, link.
- Độ tin cậy: đã xác minh | suy luận | Cần xác minh lại
- Số lần gặp: N · Kiểm tra lần cuối: YYYY-MM-DD
```

## 5. Phase

| Phase | Việc | Trạng thái |
|---|---|---|
| 1 Khung | `knowledge/` (README, INDEX, inbox), `documentation/<repo>/knowledge/`, `.gitignore`, `paths.knowledgeDir`, bỏ `documentation/knowledge/` rỗng | done |
| 2 Thu | `Add-Knowledge.ps1`, skill `knowledge-capture`, Handover trong `task-workflow`, rule trong `workspace-conventions.md` | done |
| 3 Thu ngoài thread | Hook `Stop`, `Get-SessionDigest.py` | done |
| 4 Chắt lọc | `Get-KnowledgeCandidates.py` (`--check`, `--write-index`), routine và scheduled task, quyền tự duyệt trong `workspace-conventions.md` (không đặt ở `AGENTS.md` để giữ ngữ cảnh nạp sẵn dưới trần) | done |
| 5 Đo | Đếm thẻ được trích trong task log, số COR mỗi tuần, số mục bị loại; xem lại sau 2 tuần chạy thật | open |

## 6. Rủi ro

- **Rác tích tụ:** routine bị yêu cầu loại mục không kiểm chứng được và ghi lý do vào changelog; thẻ không được trích lâu ngày sẽ được đề xuất gỡ ở Phase 5.
- **Lộ dữ liệu khách hàng khi git theo dõi docs dự án:** script chặn secret và email; routine không chép dữ liệu thật (tên khách, số tiền cụ thể của khách) vào thẻ; `Publish-RootRepo.ps1` vẫn chặn file giống secret.
- **Transcript chứa thông tin nhạy cảm:** digest chỉ lưu ở `%LOCALAPPDATA%`, không commit; chỉ fact đã trung tính hóa đi vào thẻ.
