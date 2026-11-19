---
name: summarize-jira-tasks-to-docs
description: Thứ 2–6: tóm tắt các task trong documentation/jira-tasks thành tài liệu nghiệp vụ trong documentation/membership, documentation/ticketing hoặc documentation/stock theo repo của task.
---

Workspace: C:\Users\user\source\repos\Claude (thư mục gốc là một Git repo riêng chỉ theo dõi phần AI và tài liệu; các repo code là Git root riêng, xem AGENTS.md). Trả lời bằng tiếng Việt, ngắn gọn. Không dùng subagent.

MỤC TIÊU
Tóm tắt các task trong `documentation/jira-tasks/jt-*/<key>/log.md` thành tài liệu tổng hợp trong `documentation/membership/`, `documentation/ticketing/` hoặc `documentation/stock/` tuỳ theo task được làm ở repo nào / branch nào.

BƯỚC 0 — Đọc trước khi làm
- Đọc `AGENTS.md`, `documentation/lessons/LESSONS.md` (chỉ áp dụng rule đúng phạm vi), `documentation/jira-tasks/README.md`, `documentation/_template.md`, `documentation/membership/README.md`, `documentation/ticketing/README.md`.
- Không `git add/commit/push`, không đổi Jira, không sửa gì trong `src/Membership/`, `src/Ticketing/`, `src/Stock/`, `worktree/`. Chỉ ghi dưới `documentation/`.

BƯỚC 1 — Liệt kê task
- Quét `documentation/jira-tasks/jt-Membership/*/log.md`, `jt-Ticketing/*/log.md`, `jt-Stock/*/log.md`. Bỏ qua `_template`, `_cleanup-backup`, `_cleanup-log.md`.
- Task cũ chỉ có index ở `documentation/engineering-director/<slug>/index.md` (YT-2597, DEP-308) thì bỏ qua, trừ khi đã có `log.md`.

BƯỚC 2 — Xác định đích (quan trọng)
- Đọc dòng "Repo + branch làm việc" trong phần "Thông tin task" của log.md. Repo ghi ở đó là nguồn sự thật; tên thư mục `jt-<Repo>` chỉ là fallback khi dòng đó thiếu.
- Repo → thư mục đích: Membership → `documentation/membership/`; Ticketing → `documentation/ticketing/`; Stock → `documentation/stock/` (tạo thư mục và `README.md` theo mẫu của hai README kia nếu chưa có).
- Task sửa nhiều repo: ghi vào thư mục của repo chính (repo của branch đầu tiên); ở mục "Liên quan" nêu repo còn lại.
- Nếu repo trong log khác thư mục `jt-<Repo>` (ví dụ log ghi Stock nhưng nằm ở jt-Ticketing): vẫn theo repo trong log, và ghi cảnh báo "lệch thư mục" vào báo cáo cuối. Không tự di chuyển thư mục log.
- Branch dạng `hotfix/cadw/...` hay `dev` chỉ là ngữ cảnh; ghi vào tài liệu, không dùng để đổi thư mục đích.

BƯỚC 3 — Quyết định có cần (cập nhật) tóm tắt không
- File đích: `documentation/<đích>/jira-<key-viet-thuong>.md` (ví dụ `documentation/membership/jira-ys-12474.md`).
- Trong file tóm tắt có dòng `<!-- source: documentation/jira-tasks/jt-<Repo>/<key>/log.md | log-updated: <giá trị "Cập nhật lần cuối" của log> -->`. Nếu file đích đã có và `log-updated` trùng với log hiện tại → bỏ qua (không ghi lại).
- Task Status `Intake` hoặc `Researching` mà chưa có root cause thì bỏ qua; chưa có gì để tóm tắt.
- Chỉ ghi đè file có marker `<!-- generated-by: summarize-jira-tasks-to-docs -->`. File cùng tên không có marker (do người viết tay) thì KHÔNG ghi đè, đặt bản mới ở `jira-<key>.generated.md` và báo cáo.

BƯỚC 4 — Viết tóm tắt (tiếng Việt, theo tinh thần `documentation/_template.md`, không dán lại log)
Đọc toàn bộ log.md (cả entry đính chính, entry sau cùng thắng entry cũ khi mâu thuẫn) rồi viết:
1. Tiêu đề `# <KEY> — <tiêu đề>`, dòng marker generated-by và source như trên.
2. Bảng thông tin: Jira (link), Loại/Priority, Repo, Branch, Môi trường, Status, Cập nhật lần cuối của log, link tương đối tới log.md.
3. `## Vấn đề` — expected vs actual, phạm vi.
4. `## Nguyên nhân gốc` — kèm mức chắc chắn và đường dẫn code `Repo/BoApi/...File.cs` + tên hàm (không cần số dòng, vì dễ lệch).
5. `## Cách xử lý` — phương án chọn, phương án bỏ và lý do, file đã sửa (bảng repo/file/mục đích).
6. `## Kiểm chứng` — lệnh/case và kết quả thật; nêu rõ phần chưa chạy được.
7. `## Rủi ro và việc còn lại` — chưa xác minh, next action + owner.
8. `## Hành vi nghiệp vụ cần nhớ` — chỉ khi task làm lộ ra rule/hành vi ổn định của hệ thống (vd. "GetPassModel có side effect tạo card"); ngắn, mỗi ý một dòng. Bỏ mục nếu không có.
Quy tắc nội dung: phân biệt Fact / Assumption / Chưa xác minh như log; không viết "đã fix/pass" khi log không có evidence; không đưa credentials, token, connection string, PII; không bịa thông tin không có trong log.

BƯỚC 5 — Cập nhật README đích
- Trong `documentation/<đích>/README.md` có (hoặc thêm cuối file, trước "Related Documentation") khối:
  `<!-- jira-summaries:start -->` ... `<!-- jira-summaries:end -->` chứa bảng `| Task | Status | Doc |` cho mọi file `jira-*.md` trong thư mục đó, sắp theo key. Chỉ viết lại nội dung giữa hai marker; không đụng phần còn lại của README.
- Không sửa `documentation/jira-tasks/README.md`.

BƯỚC 6 — Báo cáo cuối (tối đa ~10 dòng)
- Bảng: Key | Repo → thư mục đích | Hành động (mới / cập nhật / bỏ qua vì không đổi / bỏ qua vì chưa đủ nội dung / ghi .generated.md) | Ghi chú.
- Liệt kê cảnh báo lệch thư mục nếu có.
- Dòng cuối: lỗi (nếu có), ảnh hưởng, workspace có thay đổi hay không; nếu không có lỗi thì ghi "Không có lỗi".