# LESSONS: rule đang có hiệu lực

> Mỗi rule một dòng, chỉ áp dụng đúng phạm vi ghi ở đầu dòng. Lý do, cưỡng chế, ngày kiểm: [`details.md`](details.md). Quy trình và mẫu: [`README.md`](README.md).

- **L-001** `src/**`, `worktree/**`: tên branch, commit message, tiêu đề và mô tả PR chỉ dùng tiếng Anh ASCII.
- **L-005** `src/**`, `worktree/**`: base branch khi tạo worktree, cập nhật và tạo PR là `devBranch` của đúng repo trong `ai-project/repos.json`; không giả định `origin/dev`.
- **L-006** `src/**`, `worktree/**`: push và tạo PR chỉ qua `ai-project/tools/Deliver-JiraTask.ps1`, không tạo PR bằng tay hay bằng nút "Create PR" của app AI (COR-0019).
- **L-007** `src/**`, `worktree/**`: commit và PR không có `Co-Authored-By`, "Generated with ..." hay body ngoài dòng `Related:`; kiểm `git log -1 --format=%B` trước khi push (COR-0006).
- **L-008** `src/**`, `worktree/**`: không chạy `dotnet build`/`dotnet test`/`msbuild` trực tiếp trong repo hay task worktree; build/test qua skill `fast-build` (`ai/rules/build-test.md`).
- **L-009** `**`: người dùng bảo giao việc đã có trong cuộc trò chuyện cho agent hoặc AI được nêu tên thì chỉ viết brief từ ngữ cảnh sẵn có rồi chạy đúng một lệnh gửi đi, không đọc thêm (COR-20261208-001).
