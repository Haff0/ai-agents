# LESSONS: rule đang có hiệu lực

> Mỗi rule một dòng, chỉ áp dụng đúng phạm vi ở đầu dòng. Quy trình: [`README.md`](README.md).

- **L-001** `src/**`, `worktree/**`: tên branch, commit message, tiêu đề và mô tả PR chỉ dùng tiếng Anh ASCII.
- **L-005** `src/**`, `worktree/**`: base branch của worktree và PR là `devBranch` của đúng repo trong `ai-project/repos.json`, không giả định `origin/dev`.
- **L-006** `src/**`, `worktree/**`: push và tạo PR chỉ qua `ai-project/tools/Deliver-JiraTask.ps1`, không tạo PR tay hay qua nút của app (COR-0019).
- **L-007** `src/**`, `worktree/**`: commit và PR không có `Co-Authored-By`, "Generated with ..." hay body ngoài dòng `Related:` (COR-0006).
- **L-008** `src/**`, `worktree/**`: không chạy `dotnet build`/`dotnet test`/`msbuild` trực tiếp trong repo hay task worktree; dùng skill `fast-build`.
- **L-009** `**`: giao việc đã có trong cuộc trò chuyện cho agent hoặc AI được nêu tên: chỉ viết brief rồi chạy đúng một lệnh gửi đi (COR-20261208-001).
- **L-010** `**`: chỉ thay đổi đúng dữ liệu, cột, bảng người dùng yêu cầu (kể cả trong script SQL); mọi thay đổi thêm phải nêu đề xuất và hỏi trước (COR-20261203-002, COR-20261207-001).
- **L-011** `**`: đọc Bitbucket bằng script/skill có sẵn (`scripts/*bitbucket*`, `pr-review`, `pr-comments`) sau khi kiểm tra biến môi trường xác thực; thiếu credentials hoặc script lỗi thì báo người dùng, không mở trình duyệt (COR-0029, COR-20261217-001).
- **L-012** `src/**`, `worktree/**`: làm đúng phạm vi yêu cầu của task, dùng chung logic đã có thay vì chép; phần ngoài yêu cầu phải đề xuất và hỏi trước (COR-20261228-001, COR-20261228-002).
- **L-013** `src/Haff-Window/**`, `worktree/wt-Haff-Window/**`: trước khi sửa code, đọc `ai-project/rules/haff-window.md`; mọi thay đổi code đều ghi task log, lỗi có thể lặp lại thì thêm vào "Lỗi đã gặp" của file đó.
