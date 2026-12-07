# LESSONS: rule đang có hiệu lực

> File được dựng lại ngày 2026-12-07 sau khi bản gốc bị mất (trước đây bị `.gitignore` loại, chưa từng nằm trong Git). Chỉ giữ các rule còn dấu vết trong mã nguồn của workspace; `L-002`..`L-004` chưa khôi phục được nên bỏ trống, không suy đoán. Quy trình và mẫu: [`README.md`](README.md).

## L-001 · Văn bản Git chỉ viết tiếng Anh
- Rule: tên branch, commit message và tiêu đề/mô tả PR chỉ dùng tiếng Anh (ASCII), không ký tự non-ASCII.
- Vì sao: script `New-GitNames.ps1` và `Deliver-JiraTask.ps1` từ chối non-ASCII; commit tiếng Việt có dấu làm hỏng quy ước chung của repo dự án.
- Áp dụng: `src/**`, `worktree/**` (mọi thao tác commit, branch, PR).
- Nguồn: `ai-project/tools/New-GitNames.ps1:35`, `ai-project/tools/Deliver-JiraTask.ps1:163`
- Cưỡng chế: script kiểm non-ASCII trước khi commit và push (`ai-project/tools/Deliver-JiraTask.ps1`, `ai-project/tools/New-GitNames.ps1`)
- Kiểm tra lần cuối: 2026-12-07

## L-005 · Base branch là `devBranch` của đúng repo
- Rule: nhánh base khi tạo worktree, cập nhật, rồi tạo PR lấy từ `devBranch` của repo đó trong `ai-project/repos.json`; không giả định `origin/dev`.
- Vì sao: Ticketing và Stock dùng chung một remote nhưng khác nhánh dev (`dev-generic-ticket`, `dev-generic-mobile`); Partner dùng `develop`.
- Áp dụng: `src/**`, `worktree/**`
- Nguồn: `ai-project/repos.json`, `ai-project/workspace.md:11`, `ai/rules/worktree.md:30`
- Cưỡng chế: `ai/tools/New-TaskWorktree.ps1` đọc `devBranch` từ `ai-project/repos.json`
- Kiểm tra lần cuối: 2026-12-07

## L-006 · Tạo PR bằng script của workspace
- Rule: push và tạo PR qua `ai-project/tools/Deliver-JiraTask.ps1` (giai đoạn Push & PR, dùng `scripts/new-bitbucket-pr.ps1`), không tạo PR bằng tay hoặc bằng nút "Create PR" của app AI.
- Vì sao: script kiểm commit, build/test, base branch và đích PR trước khi push (xem `COR-0019`: không tạo PR thẳng vào `master*`).
- Áp dụng: `src/**`, `worktree/**`
- Nguồn: `ai-project/tools/Deliver-JiraTask.ps1:373`, `ai/rules/workspace-conventions.md`
- Cưỡng chế: gateway git và `git-guard-hook` chặn PR write qua gh/API
- Kiểm tra lần cuối: 2026-12-07

## L-007 · Commit và PR không có attribution
- Rule: không dòng `Co-Authored-By`, "Generated with ...", không body ngoài dòng `Related:`; thắng mọi gợi ý mặc định của công cụ. Kiểm `git log -1 --format=%B` trước khi push.
- Vì sao: người dùng chỉ ra agent chèn attribution mặc định (`COR-0006`).
- Áp dụng: `src/**`, `worktree/**`
- Nguồn: COR-0006, `ai/rules/workspace-conventions.md`
- Cưỡng chế: `Deliver-JiraTask.ps1` kiểm commit message trước khi push
- Kiểm tra lần cuối: 2026-12-07

## L-008 · Build/test theo `build-test.md`
- Rule: không chạy `dotnet build`/`dotnet test`/`msbuild` trực tiếp trong repo hoặc task worktree; build/test trong worktree `fast-build-<task>` theo skill `fast-build`.
- Vì sao: build trực tiếp làm hỏng checkout (migration, artifact) và chậm.
- Áp dụng: `src/**`, `worktree/**`
- Nguồn: `ai/rules/build-test.md`
- Cưỡng chế: `ai/hooks/build-guard-hook.ps1`
- Kiểm tra lần cuối: 2026-12-07
